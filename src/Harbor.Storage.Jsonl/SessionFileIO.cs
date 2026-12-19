// SessionFileIO.cs — crash-safe rewrite + timestamp helpers for the JSONL store.
//
// Extracted verbatim from JsonlSessionStore.cs (#184 god-object
// decomposition). Pure file mechanics; no session semantics.

using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Harbor.Storage.Jsonl;

/// <summary>
///     Low-level JSONL file mechanics: atomic rewrites and the legacy fallback
///     for the last-activity timestamp.
/// </summary>
internal static class SessionFileIO
{
    /// <summary>
    ///     Crash-safe streaming rewrite (#460). The source is copied to a temp
    ///     sibling one record at a time — each record's verdict coming from
    ///     <paramref name="plan" /> — and the temp is renamed over the target, so
    ///     a crash leaves either the old file or the new one, never a
    ///     half-written one, exactly as before.
    /// </summary>
    /// <remarks>
    /// <para>
    ///     The point of the rewrite: peak memory is one pooled block plus the
    ///     longest record (see <see cref="ChunkedLineReader" />), where
    ///     <c>File.ReadAllLines(...).ToList()</c> was two full copies of the
    ///     session for a change that touches a handful of records. Records are
    ///     copied as raw UTF-8 and terminated with an explicit LF, so no record
    ///     is decoded to a <see cref="string" /> and re-encoded, and a rewrite
    ///     no longer follows <see cref="Environment.NewLine" /> the way
    ///     <c>WriteAllLines</c> did — on Windows a rewrite used to emit CRLF
    ///     where every append emitted LF. The reader strips CR, so both
    ///     decode, but the file is now uniformly LF.
    /// </para>
    /// <para>
    ///     <b>Why two passes.</b> "Nothing to do" has to be decided BEFORE the
    ///     temp file is created, because creating and deleting it moves the
    ///     containing directory's mtime — and an unknown-id update is
    ///     contractually a no-op on disk. Deciding needs the records, so a plan
    ///     that cannot answer from the file's length alone
    ///     (<see cref="SessionRewritePlan.DecideFromLength" />) gets a dry scan
    ///     first; only if that says "go" is a temp created and a second pass
    ///     writes it. The header rename can answer from the length, so it skips
    ///     the scan and stays a single pass. The cost when the scan does run is
    ///     one extra sequential read of a file that is about to be rewritten
    ///     anyway — in exchange for never materializing it.
    /// </para>
    /// <para>
    ///     Returns false when nothing changed; the original file and its
    ///     directory are then untouched and no temp is left behind.
    /// </para>
    /// <para>
    ///     <b>#1798:</b> there is no "append a record at the end" mode here any
    ///     more. It was the tail-append that moved an updated message to the
    ///     end of the history: file order IS insertion order here, and the
    ///     rewind anchors on a record's position in the file. A record that
    ///     changes its content changes IN PLACE — the plan says so with
    ///     <see cref="LineAction.Replace" />.
    /// </para>
    /// </remarks>
    internal static bool RewriteRecordsAtomic(
        string targetPath,
        SessionRewritePlan plan) =>
        RewriteRecords(targetPath, plan).Found;

    /// <summary>
    ///     <see cref="RewriteRecordsAtomic" /> returning the plan that carried
    ///     the counts, so a caller whose <c>Result</c> reports a number (how many
    ///     messages a rewind removed) reads it off the same object the decision
    ///     was made on rather than re-deriving it.
    /// </summary>
    internal static T RewriteRecords<T>(string targetPath, T plan)
        where T : SessionRewritePlan
    {
        if (!MayRewrite(targetPath, plan))
        {
            return plan;
        }

        // The dry pass left counts on the plan; the writing pass must not add
        // to them, so start it from clean. Both passes see the same records, so
        // the counts come out the same — and they are the caller's to report.
        plan.Reset();

        string directory = Path.GetDirectoryName(targetPath)!;
        string tempPath = Path.Combine(directory, $".{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.tmp");
        bool committed = false;
        try
        {
            using (var source = new FileStream(
                       targetPath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 64 * 1024))
            using (var sink = new FileStream(
                       tempPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 64 * 1024))
            {
                StreamRecords(source, sink, plan);
            }

            File.Move(tempPath, targetPath, overwrite: true);
            committed = true;
            return plan;
        }
        finally
        {
            if (!committed)
            {
                TryDeleteTemp(tempPath);
            }
        }
    }

    /// <summary>
    ///     Append a batch of pre-encoded records to a JSONL file as ONE atomic
    ///     write (#2226). The original is copied to a temp sibling, every line
    ///     is appended there, and the temp is renamed over the target. A crash
    ///     therefore leaves either the old file or the full batch, never a
    ///     prefix of it — the property a fork's history copy depends on.
    /// </summary>
    /// <remarks>
    ///     Synchronous, like <see cref="RewriteRecordsAtomic" />: the caller
    ///     holds the per-session semaphore, and the whole point is that no
    ///     other writer can observe the intermediate temp file.
    /// </remarks>
    internal static void AppendBatchAtomic(string targetPath, IReadOnlyList<byte[]> lines)
    {
        if (lines.Count == 0)
        {
            return;
        }

        string directory = Path.GetDirectoryName(targetPath)!;
        string tempPath = Path.Combine(directory, $".{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.tmp");
        bool committed = false;
        try
        {
            using (var source = new FileStream(
                       targetPath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 64 * 1024))
            using (var sink = new FileStream(
                       tempPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 64 * 1024))
            {
                source.CopyTo(sink);
                for (int i = 0; i < lines.Count; i++)
                {
                    sink.Write(lines[i]);
                }
            }

            File.Move(tempPath, targetPath, overwrite: true);
            committed = true;
        }
        finally
        {
            if (!committed)
            {
                TryDeleteTemp(tempPath);
            }
        }
    }

    /// <summary>
    ///     Whether <paramref name="plan" /> ends up changing the file, decided
    ///     without writing anything. Uses a dry scan only when the plan cannot
    ///     answer from the file's length alone.
    /// </summary>
    private static bool MayRewrite(string targetPath, SessionRewritePlan plan)
    {
        var info = new FileInfo(targetPath);
        if (!info.Exists)
        {
            return false;
        }

        if (!plan.DecideFromLength(info.Length))
        {
            // Could not decide from the length: ask the records — without
            // writing. Cheap next to what the writing pass costs.
            using var source = new FileStream(
                targetPath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 64 * 1024);
            Scan(source, plan);
        }

        return plan.Found && plan.Changed;
    }

    /// <summary>
    ///     One pass over the file that only asks the plan questions and never
    ///     writes — the dry half of <see cref="RewriteRecordsAtomic" />.
    /// </summary>
    private static void Scan(Stream source, SessionRewritePlan plan) =>
        ScanRecords(source, record => _ = plan.Decide(record));

    /// <summary>
    ///     Visits every record of one session file, including the trailing
    ///     record a final non-newline-terminated line may produce.
    /// </summary>
    internal delegate void RecordVisitor(ReadOnlySpan<byte> record);

    /// <summary>
    ///     Sync byte-level scan of a session file: opens the file, streams its
    ///     records through <paramref name="visit" />, and includes the trailing
    ///     record when present. The caller owns locking, generation refusal,
    ///     prefiltering and per-axis warnings; this helper owns only the
    ///     <see cref="ChunkedLineReader" /> loop shape.
    /// </summary>
    internal static void ScanRecords(string sessionFile, RecordVisitor visit)
    {
        using var source = new FileStream(
            sessionFile, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 64 * 1024);
        ScanRecords(source, visit);
    }

    /// <summary>
    ///     Streams every record from an already-open <paramref name="source" />
    ///     through <paramref name="visit" />. The source is left open for the
    ///     caller; the reader is disposed here.
    /// </summary>
    internal static void ScanRecords(Stream source, RecordVisitor visit)
    {
        using var reader = new ChunkedLineReader(source);
        while (reader.Fill())
        {
            while (reader.TryGetRecord(out var record))
            {
                visit(record);
            }
        }

        if (reader.TryGetTrailingRecord(out var trailing))
        {
            visit(trailing);
        }
    }

    /// <summary>
    ///     Best-effort removal of a leftover temp. Swallows IO and permission
    ///     errors: when this runs, the original exception — or the deliberate
    ///     "nothing to do" return — is the one that matters.
    /// </summary>
    private static void TryDeleteTemp(string tempPath)
    {
        try
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort temp cleanup; swallow.
        }
    }

    /// <summary>
    ///     Copies record by record from <paramref name="source" /> to
    ///     <paramref name="sink" />. Synchronous on purpose: the verdict is
    ///     decided over a <c>ReadOnlySpan&lt;byte&gt;</c>, which cannot be a
    ///     local inside an async method, and a rewrite runs under the
    ///     per-session semaphore where parking a thread on a continuation would
    ///     be the wrong trade anyway.
    /// </summary>
    /// <remarks>
    ///     A plan that says <see cref="SessionRewritePlan.CopiesRemainderVerbatim" />
    ///     only ever has an opinion about the first record, so the rest of the
    ///     file is piped through in fixed-size pieces and never assembled at all
    ///     — which is what makes the header rename cost the same on a 24 MiB
    ///     session as on a 24 KiB one. Every other plan has to look at each
    ///     record to classify it, so its peak is one block plus the largest
    ///     record: bounded by
    ///     <see cref="ChunkedLineReader.MaxRecordBytes" /> rather than by the
    ///     file, but not constant.
    /// </remarks>
    private static void StreamRecords(
        Stream source,
        Stream sink,
        SessionRewritePlan plan)
    {
        using var reader = new ChunkedLineReader(source);

        // The head (first record) always gets a verdict, whatever the plan. A
        // verbatim plan stops right after it: every later record is the same
        // verdict by definition, so the rest of the file is piped rather than
        // assembled. Note the inner drain has to be entered from the SAME Fill
        // that produced the head — the records after it are already sitting in
        // the current block, and a plan that is not verbatim must see them
        // before the next Fill refills.
        bool verbatim = false;
        while (reader.Fill())
        {
            while (reader.TryGetRecord(out var record))
            {
                ApplyVerdict(sink, plan, record);

                if (plan.CopiesRemainderVerbatim)
                {
                    verbatim = true;
                    break;
                }
            }

            if (verbatim)
            {
                break;
            }
        }

        if (verbatim)
        {
            reader.CopyRemainderTo(sink);
        }
        else if (reader.TryGetTrailingRecord(out var trailing))
        {
            ApplyVerdict(sink, plan, trailing);
        }
    }

    /// <summary>Asks the plan about one record and does what it says.</summary>
    private static void ApplyVerdict(Stream sink, SessionRewritePlan plan, ReadOnlySpan<byte> record)
    {
        switch (plan.Decide(record))
        {
            case LineAction.Keep:
                WriteRecord(sink, record);
                break;
            case LineAction.Drop:
                break;
            case LineAction.Replace:
                WriteRecord(sink, plan.Replacement);
                break;
            default:
                throw new System.Diagnostics.UnreachableException(
                    $"{nameof(LineAction)} gained a verdict the rewrite does not implement.");
        }
    }

    /// <summary>
    ///     Writes one record plus an explicit LF separator, straight from the
    ///     source bytes — no decode, no re-encode, no
    ///     <see cref="Environment.NewLine" />.
    /// </summary>
    private static void WriteRecord(Stream sink, ReadOnlySpan<byte> record)
    {
        sink.Write(record);
        sink.WriteByte((byte)'\n');
    }

    /// <summary>
    ///     Encode one JSONL line: source-generated serialization straight to UTF-8
    ///     bytes plus the trailing newline (#177 — no intermediate string, no
    ///     <c>Serialize + newline</c> concat).
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         ONE array, not two. The old path asked the serializer for the
    ///         payload bytes and then copied them into a second array, one
    ///         byte longer, to carry the newline: two allocations and a full
    ///         copy of the payload for every message the log keeps. The
    ///         payload is now written into a POOLED buffer and copied once,
    ///         into the array that goes to disk.
    ///     </para>
    ///     <para>
    ///         The bytes are the same bytes: the same source-generated type
    ///         info, the same encoder, the same writer options — the ones
    ///         the serializer itself uses. The on-disk line is pinned against
    ///         <c>JsonSerializer.SerializeToUtf8Bytes</c> by
    ///         <c>JsonlAppendEncodingTests</c>.
    ///     </para>
    /// </remarks>
    internal static byte[] EncodeLine<T>(T value, JsonTypeInfo<T> typeInfo)
    {
        using var buffer = PooledLineBuffer.Rent();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            JsonSerializer.Serialize(writer, value, typeInfo);
        }

        int payloadLength = buffer.WrittenLength;
        var line = new byte[payloadLength + 1];
        buffer.WrittenSpan.CopyTo(line);
        line[payloadLength] = (byte)'\n';
        return line;
    }

    /// <summary>
    ///     Real last-activity timestamp for a session. Legacy files written
    ///     before the header carried <c>updatedAt</c> fall back to the file's
    ///     last-write time so ordering stays stable across consecutive reads.
    /// </summary>
    internal static DateTimeOffset ResolveUpdatedAt(SessionHeaderEntry header, string sessionFile) =>
        header.UpdatedAt != default ? header.UpdatedAt : File.GetLastWriteTimeUtc(sessionFile);
}
