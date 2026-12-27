// JsonlSessionStoreMessages.cs — message records and reads of the JSONL store.
//
// Append, batch append, edit, rewind, prune and the reader's one cold read
// plus the surface/log/transcript projections. Session lifecycle lives in
// JsonlSessionStoreSessions.cs; the collaborators own the lock strip, the
// caches and the write policy.

using System.Collections.Immutable;
using Harbor.Storage.Shared;

namespace Harbor.Storage.Jsonl;

public sealed partial class JsonlSessionStore
{
    /// <summary>
    ///     Append a message to the session JSONL file. The cache for this
    ///     session is invalidated so the next <see cref="GetMessagesAsync" />
    ///     re-parses from disk (the file has changed).
    /// </summary>
    /// <remarks>
    ///     <b>ROP-C Z1:</b> the write rides <see cref="Result.Try" /> with
    ///     <see cref="ResultErrors.Message" /> — cancellation propagates
    ///     instead of being masked as a store failure. The expected
    ///     "not found" outcome is decided before the try boundary.
    /// </remarks>
    public async Task<Result> AppendMessageAsync(string sessionId, AgentMessage message, CancellationToken ct = default)
    {
        // §3.4: observe cancellation BEFORE the existence policy — an Esc must
        // never surface as "session not found".
        ct.ThrowIfCancellationRequested();
        var resolved = SessionFilePaths.TryResolveSessionFile(_rootDirectory, sessionId);
        if (resolved.IsFailure)
            return resolved.ConvertFailure();
        string sessionFile = resolved.Value;
        if (!File.Exists(sessionFile))
        {
            _cache.InvalidateSession(sessionId);
            return Result.Failure(SessionStoreErrors.SessionNotFound(sessionId));
        }

        return await Result.Try(async () =>
        {
            var semaphore = await _sessionLocks.AcquireAsync(sessionId, ct).ConfigureAwait(false);
            await semaphore.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ct.ThrowIfCancellationRequested();

                _cache.TryGetMessage(sessionId, out var cached);
                SessionFileStat preStat = default;
                if (cached is not null)
                    preStat = SessionFileStat.Read(sessionFile);

                AgentMessage stored = _writes.PrepareForStorage(sessionId, _writes.ForWrite(message));
                var entry = new MessageEntry(
                    "message",
                    message.Id,
                    message.ParentId,
                    message.Role,
                    message.CreatedAt,
                    JsonlMessageCodec.SerializeMessagePayload(stored));

                // #177: source-gen straight to UTF-8 bytes + newline byte, async
                // append — no intermediate string, no Serialize + concat.
                byte[] line = SessionFileIO.EncodeLine(entry, JsonlCodecContext.Default.MessageEntry);
                await File.AppendAllBytesAsync(sessionFile, line, ct).ConfigureAwait(false);

                if (cached is not null
                    && _cache.TryUpdateAfterAppend(
                        sessionId, sessionFile, cached, preStat, message, line.Length))
                {
                    return;
                }

                _cache.InvalidateSession(sessionId);
            }
            finally
            {
                semaphore.Release();
            }
        }, ResultErrors.Message)
            .TapError(e => JsonlSessionStoreLog.AppendMessageFailed(_logger, sessionId, e));
    }

    /// <summary>
    ///     Append a whole batch in ONE atomic rewrite (#2226).
    /// </summary>
    /// <remarks>
    ///     Every message is encoded first, then the batch is appended to a temp
    ///     sibling of the session file and renamed over it. A crash leaves the
    ///     old file or the full batch, never a prefix — which is what makes a
    ///     forked child's history all-or-nothing.
    /// </remarks>
    public Task<Result> AppendMessagesBatchAsync(
        string sessionId,
        IReadOnlyList<AgentMessage> messages,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return SessionFilePaths.TryResolveSessionFile(_rootDirectory, sessionId)
            .Bind(sessionFile => AppendBatchToFileAsync(sessionId, sessionFile, messages, ct));
    }

    private async Task<Result> AppendBatchToFileAsync(
        string sessionId,
        string sessionFile,
        IReadOnlyList<AgentMessage> messages,
        CancellationToken ct)
    {
        if (!File.Exists(sessionFile))
        {
            _cache.InvalidateSession(sessionId);
            return Result.Failure(SessionStoreErrors.SessionNotFound(sessionId));
        }

        return await Result.Try(async () =>
        {
            var semaphore = await _sessionLocks.AcquireAsync(sessionId, ct).ConfigureAwait(false);
            await semaphore.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ct.ThrowIfCancellationRequested();
                var lines = new byte[messages.Count][];
                for (int i = 0; i < messages.Count; i++)
                {
                    AgentMessage stored = _writes.PrepareForStorage(sessionId, _writes.ForWrite(messages[i]));
                    var entry = new MessageEntry(
                        "message",
                        messages[i].Id,
                        messages[i].ParentId,
                        messages[i].Role,
                        messages[i].CreatedAt,
                        JsonlMessageCodec.SerializeMessagePayload(stored));
                    lines[i] = SessionFileIO.EncodeLine(entry, JsonlCodecContext.Default.MessageEntry);
                }

                SessionFileIO.AppendBatchAtomic(sessionFile, lines);
            }
            finally
            {
                semaphore.Release();
            }

            _cache.InvalidateSession(sessionId);
        }, ResultErrors.Message)
            .TapError(e => JsonlSessionStoreLog.AppendMessageFailed(_logger, sessionId, e));
    }

    /// <summary>
    ///     Append a NEW VERSION of a message (#1752).
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <b>The record is immutable.</b> This used to rewrite the file:
    ///         the stale record was dropped and the fresh one written in its
    ///         place, so the text the agent produced before the edit was gone
    ///         for good. An append-only log cannot do that — the new version
    ///         is APPENDED, the earlier one stays in the file, and the surface
    ///         shows the new one while the log keeps the old one as a shadowed
    ///         record.
    ///     </para>
    ///     <para>
    ///         The message keeps its place in the conversation: the surface
    ///         orders a message by where it was written FIRST, so an edit
    ///         changes what was said, not when it was said.
    ///     </para>
    ///     <para>
    ///         The message has to exist: an update of a message the log never
    ///         held is a mistake, and it fails the way it always did.
    ///     </para>
    /// </remarks>
    public async Task<Result> UpdateMessageAsync(string sessionId, AgentMessage message, CancellationToken ct = default)
    {
        // §3.4: observe cancellation BEFORE the existence policy — an Esc must
        // never surface as "session not found".
        ct.ThrowIfCancellationRequested();
        var resolved = SessionFilePaths.TryResolveSessionFile(_rootDirectory, sessionId);
        if (resolved.IsFailure)
            return resolved.ConvertFailure();
        string sessionFile = resolved.Value;
        if (!File.Exists(sessionFile))
        {
            _cache.InvalidateSession(sessionId);
            return Result.Failure(SessionStoreErrors.SessionNotFound(sessionId));
        }

        return await Result.Try(async () =>
        {
            var semaphore = await _sessionLocks.AcquireAsync(sessionId, ct).ConfigureAwait(false);
            await semaphore.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ct.ThrowIfCancellationRequested();

                var read = await ReadSessionAsync(sessionId, ct).ConfigureAwait(false);
                if (read is not { IsSuccess: true, Value: var snapshot })
                {
                    return (Written: false, Failure: (string?)read.Error);
                }

                if (!LogHoldsMessage(snapshot.Log, message.Id))
                {
                    return (
                        Written: false,
                        Failure: (string?)SessionStoreErrors.MessageNotFound(sessionId, message.Id));
                }

                _cache.TryGetMessage(sessionId, out SessionCacheEntry? cached);
                SessionFileStat preStat = default;
                if (cached is not null)
                    preStat = SessionFileStat.Read(sessionFile);

                AgentMessage stored = _writes.PrepareForStorage(sessionId, _writes.ForWrite(message));
                var entry = new MessageEntry(
                    "message",
                    message.Id,
                    message.ParentId,
                    message.Role,
                    message.CreatedAt,
                    JsonlMessageCodec.SerializeMessagePayload(stored));

                // #177: source-gen straight to UTF-8 bytes + newline byte, async
                // append — no intermediate string, no Serialize + concat.
                byte[] line = SessionFileIO.EncodeLine(entry, JsonlCodecContext.Default.MessageEntry);
                await File.AppendAllBytesAsync(sessionFile, line, ct).ConfigureAwait(false);

                if (cached is null
                    || !_cache.TryUpdateAfterAppend(sessionId, sessionFile, cached, preStat, message, line.Length))
                {
                    _cache.InvalidateSession(sessionId);
                }

                return (Written: true, Failure: (string?)null);
            }
            finally
            {
                semaphore.Release();
            }
        }, ResultErrors.Message)
            .Bind(outcome => outcome.Failure is { } failure
                ? Result.Failure(failure)
                : Result.Success())
            .TapError(e => JsonlSessionStoreLog.UpdateMessageFailed(_logger, sessionId, e));
    }

    /// <summary>
    ///     Whether the log holds a message with this id — the check the
    ///     append-only verbs make before they act on a message.
    /// </summary>
    /// <param name="log">The session's log.</param>
    /// <param name="messageId">The message id to look for.</param>
    /// <returns>True when the log holds such a message.</returns>
    private static bool LogHoldsMessage(IReadOnlyList<SessionLogEntry> log, string messageId)
    {
        for (int i = 0; i < log.Count; i++)
        {
            SessionLogEntry entry = log[i];

            if (entry.Kind == SessionLogEntryKind.Message
                && string.Equals(entry.Id, messageId, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    ///     Read all messages for a session in chronological order. Returns the
    ///     cached parse result when the file's <c>(mtime, length)</c> is
    ///     unchanged since the prior call (§3.3 cache).
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         <b>Architecture audit v2 §3.3 (RESOLVED):</b> previously every
    ///         call re-parsed every line of the JSONL file. <see cref="GetStatsAsync" />
    ///         also called this method, so a single <c>/stats</c> command on a
    ///         10k-message session paid ~50k allocations. Now both callers hit
    ///         the cache for free on the second and subsequent calls.
    ///     </para>
    ///     <para>
    ///         <b>#459:</b> freshness is keyed on <c>(mtime, length)</c>, not on
    ///         mtime alone, and only a snapshot the reader marked
    ///         <see cref="MessageReadSnapshot.IsStable" /> is published. A read
    ///         that raced a concurrent append used to hand back a list missing
    ///         the record that was being written, and it was cached under the
    ///         pre-append timestamp — so the message stayed invisible until the
    ///         next write or a restart. The short list is still returned (it is
    ///         a consistent prefix, never a record cut in half), it is just not
    ///         remembered.
    ///     </para>
    ///     <para>
    ///         <b>#1744:</b> this returns the SURFACE's messages — what the
    ///         log still shows. The reader's view of the same read (the
    ///         transcript with the interrupted turns closed in memory, and what
    ///         the read could not deliver) is <see cref="GetTranscriptAsync" />.
    ///         The two are kept apart on purpose: a fork copies these messages
    ///         and the stats fold over them, so nothing may be added to them
    ///         behind the store's back.
    ///     </para>
    ///     <para>
    ///         <b>#1752:</b> the surface is the FOLD of the log: the current
    ///         version of every message, minus the ones a rewind took out of
    ///         it. The records behind them are not gone — they are in the log,
    ///         which <see cref="GetSessionLogAsync" /> hands back whole.
    ///     </para>
    /// </remarks>
    public async Task<Result<IReadOnlyList<AgentMessage>>> GetMessagesAsync(string sessionId, CancellationToken ct = default)
    {
        var read = await ReadSessionAsync(sessionId, ct).ConfigureAwait(false);
        if (read.IsFailure)
            return read.ConvertFailure<IReadOnlyList<AgentMessage>>();

        // (read.Value is guarded by the failure check above.)
        var messages = read.Value.Surface;
        return Result.Success(messages);
    }

    /// <summary>
    ///     The session's whole LOG: every record the file holds, in write
    ///     order — the current messages, the versions they replaced, and the
    ///     rewind events that moved messages out of the surface (#1752).
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         This is the read side of the append-only model. The log is the
    ///         truth; <see cref="GetMessagesAsync" /> returns the SURFACE, the
    ///         fold of that log. A caller that needs to know what the agent
    ///         said BEFORE a rewind, or what a message said before it was
    ///         edited, reads the log.
    ///     </para>
    ///     <para>
    ///         The records are returned unclassified: "current" and "shadowed"
    ///         are properties of the log as a whole, so
    ///         <see cref="SessionLogFold" /> decides them. A caller that wants
    ///         the classification folds the log it gets.
    ///     </para>
    /// </remarks>
    public async Task<Result<IReadOnlyList<SessionLogEntry>>> GetSessionLogAsync(string sessionId, CancellationToken ct = default)
    {
        var read = await ReadSessionAsync(sessionId, ct).ConfigureAwait(false);
        if (read.IsFailure)
            return read.ConvertFailure<IReadOnlyList<SessionLogEntry>>();

        // (read.Value is guarded by the failure check above.)
        var log = read.Value.Log;
        return Result.Success(log);
    }

    /// <summary>
    ///     Read the session's transcript: the messages a reader gets — with the
    ///     turns the log never closed closed in memory — together with what the
    ///     read could not deliver (#1744).
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The read never fails on a broken record and never drops one
    ///         silently: a record whose bytes are not a complete document is
    ///         skipped (its content is unknowable) and COUNTED, and the turns
    ///         the log never closed are closed here, in memory, so the
    ///         transcript a reader gets is balanced and says what it could not
    ///         deliver. Nothing is written back.
    ///     </para>
    ///     <para>
    ///         The transcript and the integrity come from ONE pass over the
    ///         file — a second read would be a second generation, and the two
    ///         halves could describe different moments.
    ///     </para>
    /// </remarks>
    public async Task<Result<SessionTranscript>> GetTranscriptAsync(string sessionId, CancellationToken ct = default)
    {
        var read = await ReadSessionAsync(sessionId, ct).ConfigureAwait(false);
        if (read.IsFailure)
            return read.ConvertFailure<SessionTranscript>();

        // (read.Value is guarded by the failure check above.)
        var transcript = read.Value.Transcript;
        return Result.Success(transcript);
    }

    /// <summary>
    ///     ONE cold read of a session: the surface's messages, the whole log
    ///     and the reader's view of the same read, from the same pass over the
    ///     file (#1744, #1752).
    /// </summary>
    private async Task<Result<SessionReadResult>> ReadSessionAsync(string sessionId, CancellationToken ct)
    {
        // §3.4: observe cancellation BEFORE the existence policy.
        ct.ThrowIfCancellationRequested();
        var resolved = SessionFilePaths.TryResolveSessionFile(_rootDirectory, sessionId);
        if (resolved.IsFailure)
            return resolved.ConvertFailure<SessionReadResult>();
        string sessionFile = resolved.Value;
        if (!File.Exists(sessionFile))
        {
            _cache.InvalidateSession(sessionId);
            return Result.Failure<SessionReadResult>(SessionStoreErrors.SessionNotFound(sessionId));
        }

        return await Result.Try(async () =>
        {
            // §3.3 cache: freshness check against the file's identity. One
            // FileInfo yields mtime AND length from a single stat, so widening
            // the key past mtime costs nothing.
            var stat = SessionFileStat.Read(sessionFile);
            if (_cache.TryGetMessage(sessionId, out SessionCacheEntry? cached) && cached is not null && cached.IsFreshFor(stat))
            {
                // Cache hit — return the cached surface directly. Zero allocations.
                return Result.Success(new SessionReadResult(cached.Surface, cached.Transcript, cached.Log));
            }

            // Cache miss (or stale) — parse from disk.
            // #199: the parse outcome is itself a Result; a failure (e.g. an
            // unbounded file) travels the rail via the Bind below instead of
            // crashing on an unguarded .Value.
            var parseResult = await SessionFileReader.ParseMessagesFromDiskAsync(sessionFile, sessionId, _logger, ct).ConfigureAwait(false);
            if (parseResult.IsFailure)
                return parseResult.ConvertFailure<SessionReadResult>();

            // (parseResult.Value is guarded by the failure check above.)
            var snapshot = parseResult.Value;
            if (_writes.SpillStore is not null)
            {
                snapshot = await SessionFileReader.HydrateSnapshotAsync(
                    snapshot, sessionId, _writes.SpillStore, _logger, ct).ConfigureAwait(false);
            }
            IReadOnlyList<SessionLogEntry> log = snapshot.Log ?? Array.Empty<SessionLogEntry>();
            var surface = SessionLogFold.Fold(log).Current;
            var transcript = BuildTranscript(surface, snapshot);
            if (snapshot.IsStable)
            {
                // The ConcurrentDictionary slot is updated atomically and the
                // cache value is an immutable record, so concurrent readers see
                // either the old entry or the new entry but never a half-built
                // one.
                bool hasRewinds = false;
                for (int i = 0; i < log.Count; i++)
                {
                    if (log[i].Kind == SessionLogEntryKind.Rewind)
                    {
                        hasRewinds = true;
                        break;
                    }
                }

                _cache.StoreMessageEntry(sessionId, new SessionCacheEntry(
                    snapshot.Stat.LastWriteUtc,
                    snapshot.Stat.Length,
                    ImmutableList.CreateRange(surface),
                    transcript,
                    ImmutableList.CreateRange(log),
                    hasRewinds));
            }
            else
            {
                // #459: the file moved under the read, so these messages are a
                // prefix of an unknown generation. Evicting any older entry
                // forces the next caller to re-read instead of inheriting a
                // list we cannot vouch for.
                _cache.InvalidateSession(sessionId);
            }

            return Result.Success(new SessionReadResult(surface, transcript, log));
        }, ResultErrors.Message)
            .Bind(x => x)
            .TapError(e => JsonlSessionStoreLog.ReadMessagesFailed(_logger, sessionId, e));
    }

    /// <summary>
    ///     The reader's view of one read: the surface's messages with the turns
    ///     the log never closed closed IN MEMORY, plus the honest statement of
    ///     what the read could not deliver (#1744).
    /// </summary>
    /// <param name="surface">The surface's messages.</param>
    /// <param name="snapshot">The read's provenance and its integrity counters.</param>
    private static SessionTranscript BuildTranscript(
        IReadOnlyList<AgentMessage> surface,
        MessageReadSnapshot snapshot)
    {
        var unclosed = TranscriptInspector.FindUnclosedToolCalls(surface);
        var integrity = new TranscriptIntegrity(
            snapshot.UnreadableRecordCount,
            snapshot.IsTailTruncated,
            unclosed);
        var balanced = TranscriptInspector.CloseUnclosedToolCalls(surface);
        return new SessionTranscript(balanced, integrity);
    }

    /// <summary>
    ///     Rewind to a message: every message after the anchor LEAVES THE
    ///     SURFACE, and the records stay in the file (#1752).
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The rewind is a RECORD, appended to the file like any other:
    ///         the tail is not removed, the rewind says which messages left
    ///         the surface. That is the whole difference between "shadowed"
    ///         and "gone" — the text the agent produced after the anchor is
    ///         still in the log, so "what did it actually say?" still has an
    ///         answer.
    ///     </para>
    ///     <para>
    ///         The number reported is how many messages left the surface. It
    ///         is the same number the destructive verb used to report, and it
    ///         does NOT mean that many records were destroyed.
    ///     </para>
    /// </remarks>
    public async Task<Result<int>> RewindMessagesAfterAsync(string sessionId, string messageId, CancellationToken ct = default)
    {
        // §3.4: observe cancellation BEFORE the existence policy.
        ct.ThrowIfCancellationRequested();
        var resolved = SessionFilePaths.TryResolveSessionFile(_rootDirectory, sessionId);
        if (resolved.IsFailure)
            return resolved.ConvertFailure<int>();
        string sessionFile = resolved.Value; // guarded: returned above on failure.
        // #199: the expected "not found" outcome is decided before the try
        // boundary so it stays a plain failure (no throw, no error log).
        if (!File.Exists(sessionFile))
        {
            _cache.InvalidateSession(sessionId);
            return Result.Failure<int>(SessionStoreErrors.SessionNotFound(sessionId));
        }

        // The read and the append happen under the session lock, so the count
        // the rewind reports is decided against the log the event is appended
        // to — a message appended in between is a message the rewind cuts,
        // and the number says so.
        var written = await Result.Try(async () =>
        {
            var semaphore = await _sessionLocks.AcquireAsync(sessionId, ct).ConfigureAwait(false);
            await semaphore.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ct.ThrowIfCancellationRequested();

                var read = await ReadSessionAsync(sessionId, ct).ConfigureAwait(false);
                if (read is not { IsSuccess: true, Value: var snapshot })
                {
                    return (AnchorFound: false, Removed: 0, Failure: (string?)read.Error);
                }

                if (!LogHoldsMessage(snapshot.Log, messageId))
                {
                    return (
                        AnchorFound: false,
                        Removed: 0,
                        Failure: SessionStoreErrors.MessageNotFound(sessionId, messageId));
                }

                var plan = PlanRewind(snapshot, messageId);

                var record = new SessionRewindEntry(
                    "rewind",
                    plan.EventId,
                    messageId,
                    plan.At,
                    plan.Removed);

                byte[] line = SessionFileIO.EncodeLine(record, JsonlCodecContext.Default.SessionRewindEntry);
                await File.AppendAllBytesAsync(sessionFile, line, ct).ConfigureAwait(false);

                return (AnchorFound: true, Removed: plan.Removed, Failure: (string?)null);
            }
            finally
            {
                semaphore.Release();
            }
        }, ResultErrors.Message).ConfigureAwait(false);

        if (written is not { IsSuccess: true, Value: var outcome })
            return written.ConvertFailure<int>();

        if (outcome.Failure is { } failure)
            return Result.Failure<int>(failure);

        // Always drop the parse cache on success — cheap and immune to mtime quirks.
        _cache.InvalidateSession(sessionId);
        return Result.Success(outcome.Removed);
    }

    /// <summary>
    ///     Plan the rewind against the log as it is right now: the event that
    ///     will be appended, and how many messages leave the surface when it
    ///     is.
    /// </summary>
    /// <remarks>
    ///     The count is the surface before the event against the surface the
    ///     event produces. Deciding it any other way would let the number
    ///     disagree with what the log actually says.
    /// </remarks>
    /// <param name="snapshot">The session's log and surface, as read.</param>
    /// <param name="messageId">The anchor message id.</param>
    /// <returns>The event id, the moment it happens, and the count it carries.</returns>
    private static (string EventId, DateTimeOffset At, int Removed) PlanRewind(
        SessionReadResult snapshot,
        string messageId)
    {
        string eventId = Guid.NewGuid().ToString("N");
        DateTimeOffset at = DateTimeOffset.UtcNow;

        var projected = new List<SessionLogEntry>(snapshot.Log.Count + 1);
        projected.AddRange(snapshot.Log);
        projected.Add(new SessionLogEntry
        {
            Kind = SessionLogEntryKind.Rewind,
            Id = eventId,
            Position = snapshot.Log.Count,
            AnchorId = messageId,
            OccurredAt = at,
        });

        int after = SessionLogFold.Fold(projected).Current.Count;
        int removed = snapshot.Surface.Count - after;

        return (eventId, at, removed < 0 ? 0 : removed);
    }

    /// <summary>
    ///     The soft-deprecated name for the rewind (#1752): the same
    ///     append-only rewind, under the name the contract used before the
    ///     log had a rewind record of its own.
    /// </summary>
    /// <remarks>
    ///     A forwarder, not a second behaviour: the rewind writes an event and
    ///     the tail stays in the file. A store that still OVERRIDES this
    ///     member with the destructive behaviour keeps it — which is how the
    ///     SQLite backend says "not migrated yet" without failing loudly on
    ///     every call.
    /// </remarks>
    /// <param name="sessionId">The session id.</param>
    /// <param name="messageId">Id of the message to keep as the new tail.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The number of messages that left the surface.</returns>
    public Task<Result<int>> DeleteMessagesAfterAsync(string sessionId, string messageId, CancellationToken ct = default)
        => RewindMessagesAfterAsync(sessionId, messageId, ct);

    /// <summary>
    ///     Prune: physically remove the messages after the anchor from the
    ///     file (#1752).
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         This is the ONE operation that destroys records, and it is
    ///         never automatic: a caller has to ask for it by name. Everything
    ///         else that takes messages out of the surface — a rewind, an
    ///         edit, a compaction — leaves the records in the log.
    ///     </para>
    ///     <para>
    ///         The rewrite drops every <c>"message"</c> record after the
    ///         anchor and the checkpoint markers pointing into the dropped
    ///         future — a checkpoint over a message that no longer exists
    ///         would be a dangling reference. The marker over the anchor
    ///         itself survives.
    ///     </para>
    /// </remarks>
    public Task<Result<int>> PurgeMessagesAfterAsync(string sessionId, string messageId, CancellationToken ct = default)
    {
        // §3.4: observe cancellation BEFORE the existence policy.
        ct.ThrowIfCancellationRequested();
        var resolved = SessionFilePaths.TryResolveSessionFile(_rootDirectory, sessionId);
        if (resolved.IsFailure)
            return Task.FromResult(resolved.ConvertFailure<int>());
        string sessionFile = resolved.Value; // guarded: returned above on failure.
        // #199: the expected "not found" outcome is decided before the try
        // boundary so it stays a plain failure (no throw, no error log).
        if (!File.Exists(sessionFile))
        {
            _cache.InvalidateSession(sessionId);
            return Task.FromResult(Result.Failure<int>(SessionStoreErrors.SessionNotFound(sessionId)));
        }
        return Result.Try(async () =>
        {
            ct.ThrowIfCancellationRequested();

            var semaphore = await _sessionLocks.AcquireAsync(sessionId, ct).ConfigureAwait(false);
            await semaphore.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ct.ThrowIfCancellationRequested();

                // #460: streamed. The plan walks the file, keeping every record
                // up to the anchor and dropping every message record after it,
                // so nothing but the current record is ever in memory.
                //
                // The rewrite hands back the plan that carried the counts, so
                // these are read off the object the decision was made on:
                // reaching the last message still reports a successful prune of
                // zero messages and leaves the file (and its mtime) alone.
                var plan = SessionFileIO.RewriteRecords(
                    sessionFile, new DeleteAfterAnchorPlan(messageId));
                return (Found: plan.Found, Removed: plan.Removed);
            }
            finally
            {
                semaphore.Release();
            }
        }, ResultErrors.Message)
            .Bind(t => t.Found
                ? Result.Success(t.Removed)
                : Result.Failure<int>(SessionStoreErrors.MessageNotFound(sessionId, messageId)))
            // Always drop the parse cache on success — cheap and immune to mtime quirks.
            .Tap(() => _cache.InvalidateSession(sessionId))
            .TapError(e => JsonlSessionStoreLog.TruncateMessagesFailed(_logger, messageId, sessionId, e));
    }
}
