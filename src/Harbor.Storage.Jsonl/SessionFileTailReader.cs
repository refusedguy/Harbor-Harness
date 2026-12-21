using System.Buffers;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;
using Harbor.Storage.Shared;

namespace Harbor.Storage.Jsonl;

/// <summary>
///     Result of a tail-anchored history read. <see cref="BytesScanned" /> is the
///     number of file bytes pulled from disk, so a test can prove a tail page did
///     not parse the whole file.
/// </summary>
/// <param name="Messages">The page's messages in chronological order.</param>
/// <param name="HasEarlier">True when the surface holds messages before this page.</param>
/// <param name="NextCursor">Id of the page's oldest message, or null for an empty page.</param>
/// <param name="BytesScanned">File bytes read from the tail.</param>
/// <param name="UnreadableRecordCount">Records skipped while scanning the tail.</param>
/// <param name="IsTailTruncated">True when the unterminated trailing record did not decode.</param>
internal sealed record SessionTailReadResult(
    IReadOnlyList<AgentMessage> Messages,
    bool HasEarlier,
    string? NextCursor,
    long BytesScanned,
    int UnreadableRecordCount,
    bool IsTailTruncated);

/// <summary>One record in the bounded tail window, with its byte offset/index metadata.</summary>
internal sealed record TailScannedRecord(
    long StartOffset,
    int ByteLength,
    AgentMessage? Message,
    SessionRewindEntry? Rewind)
{
    internal bool IsRewind => Rewind is not null;
}

/// <summary>
///     Bounded view of the file suffix a paged read has scanned: parsed tail
///     records in newest-first order plus the offset of the oldest scanned line.
/// </summary>
internal sealed record SessionTailScanWindow(
    TailScannedRecord[] RecordsNewestFirst,
    long WindowStartOffset,
    bool ReachedStart,
    int UnreadableRecordCount,
    bool IsTailTruncated,
    long EstimatedBytes)
{
    internal static SessionTailScanWindow Empty { get; } =
        new(Array.Empty<TailScannedRecord>(), 0, true, 0, false, 0);
}

/// <summary>One tail page plus the bounded window it was read from.</summary>
internal sealed record SessionTailPageResult(
    SessionTailReadResult Page,
    SessionTailScanWindow Window);

/// <summary>
///     Reads the newest page of a JSONL session file by scanning records from the
///     end instead of parsing the whole file. Rewinds inside the scanned suffix
///     are folded with <see cref="SessionLogFold" />; an unresolved rewind anchor
///     pulls the scan further back until the anchor is found or the file start is
///     reached, so fail-open behaviour matches the full read.
/// </summary>
internal static class SessionFileTailReader
{
    private const int InitialChunkBytes = 64 * 1024;
    private const int MaxLineBytes = (int)ChunkedLineReader.MaxRecordBytes;

    /// <summary>
    ///     Read one page of the session surface, newest-first on disk and
    ///     returned oldest-first. A null <paramref name="beforeMessageId" /> asks
    ///     for the tail page.
    /// </summary>
    internal static async Task<Result<SessionTailReadResult>> ReadTailAsync(
        string sessionFile,
        string sessionId,
        int limit,
        string? beforeMessageId,
        CancellationToken ct)
    {
        Result<SessionTailPageResult> result = await ReadTailWindowAsync(
            sessionFile, sessionId, limit, beforeMessageId, cached: null, ct).ConfigureAwait(false);
        return result.Map(r => r.Page);
    }

    /// <summary>
    ///     Read one page while reusing (and, when a page needs older records,
    ///     extending) a bounded tail window. The returned window never contains
    ///     the whole session log unless the session is small enough to fit the
    ///     caller's byte cap.
    /// </summary>
    internal static async Task<Result<SessionTailPageResult>> ReadTailWindowAsync(
        string sessionFile,
        string sessionId,
        int limit,
        string? beforeMessageId,
        SessionTailScanWindow? cached,
        CancellationToken ct)
    {
        if (limit <= 0)
        {
            return Result.Failure<SessionTailPageResult>("Page limit must be greater than zero.");
        }

        ct.ThrowIfCancellationRequested();

        var records = new List<TailScannedRecord>(
            cached?.RecordsNewestFirst ?? Array.Empty<TailScannedRecord>());
        var scannedMessageIds = new HashSet<string>(StringComparer.Ordinal);
        var unresolvedAnchors = new HashSet<string>(StringComparer.Ordinal);
        foreach (TailScannedRecord record in records)
        {
            if (record.IsRewind)
            {
                string? anchor = record.Rewind!.AnchorId;
                if (!string.IsNullOrEmpty(anchor) && !scannedMessageIds.Contains(anchor))
                {
                    unresolvedAnchors.Add(anchor);
                }
            }
            else if (record.Message is { Id.Length: > 0 } message)
            {
                scannedMessageIds.Add(message.Id);
                unresolvedAnchors.Remove(message.Id);
            }
        }

        int unreadable = cached?.UnreadableRecordCount ?? 0;
        bool tailTruncated = cached?.IsTailTruncated ?? false;
        long windowStartOffset = cached?.WindowStartOffset ?? 0;
        bool atStart = cached?.ReachedStart ?? false;
        int limitValue = Math.Max(1, limit);
        int foldBatch = string.IsNullOrEmpty(beforeMessageId)
            ? (limitValue == int.MaxValue ? limitValue : limitValue + 1)
            : limitValue;
        int messagesSinceFold = 0;

        if (cached is not null)
        {
            SessionTailReadResult? cachedPage;
            string? cachedError;
            if (unresolvedAnchors.Count == 0 || atStart)
            {
                if (TryEvaluate(
                        records, sessionId, limitValue, beforeMessageId, atStart, 0, unreadable, tailTruncated,
                        out cachedPage, out cachedError, out _))
                {
                    return Result.Success(new SessionTailPageResult(
                        cachedPage!,
                        BuildWindow(records, windowStartOffset, atStart, unreadable, tailTruncated)));
                }

                if (cachedError is not null)
                {
                    return Result.Failure<SessionTailPageResult>(cachedError);
                }

                if (atStart)
                {
                    return Result.Failure<SessionTailPageResult>(
                        SessionStoreErrors.MessageNotFound(sessionId, beforeMessageId ?? string.Empty));
                }
            }

            if (windowStartOffset <= 0)
            {
                atStart = true;
                if (TryEvaluate(
                        records, sessionId, limitValue, beforeMessageId, atStart: true, 0, unreadable, tailTruncated,
                        out cachedPage, out cachedError, out _))
                {
                    return Result.Success(new SessionTailPageResult(
                        cachedPage!,
                        BuildWindow(records, 0, atStart: true, unreadable, tailTruncated)));
                }

                return Result.Failure<SessionTailPageResult>(
                    cachedError ?? SessionStoreErrors.MessageNotFound(sessionId, beforeMessageId ?? string.Empty));
            }
        }

        await using var stream = new FileStream(
            sessionFile, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 64 * 1024, useAsync: true);

        long length = stream.Length;
        if (cached is null && length == 0)
        {
            return Result.Success(new SessionTailPageResult(
                new SessionTailReadResult(
                    Array.Empty<AgentMessage>(), HasEarlier: false, NextCursor: null,
                    BytesScanned: 0, UnreadableRecordCount: 0, IsTailTruncated: false),
                SessionTailScanWindow.Empty));
        }

        long endOffset = cached is not null ? Math.Min(cached.WindowStartOffset, length) : length;
        using var reader = new ReverseLineReader(stream, endOffset);
        bool firstLine = cached is null;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            TailLine? next = await reader.ReadPreviousLineAsync(ct).ConfigureAwait(false);
            if (next is null)
            {
                atStart = true;
                break;
            }

            TailLine line = next.Value;
            bool isFirst = firstLine;
            firstLine = false;
            windowStartOffset = line.StartOffset;

            if (line.Oversized)
            {
                unreadable++;
                if (isFirst && line.Unterminated)
                {
                    tailTruncated = true;
                }

                if (reader.AtStart)
                {
                    atStart = true;
                    break;
                }

                continue;
            }

            bool added = FoldScannedLine(
                line,
                sessionId,
                isFirst,
                records,
                scannedMessageIds,
                unresolvedAnchors,
                ref unreadable,
                ref tailTruncated);

            if (reader.AtStart)
            {
                atStart = true;
            }

            if (!added)
            {
                if (atStart)
                {
                    break;
                }

                continue;
            }

            if (!records[^1].IsRewind)
            {
                messagesSinceFold++;
            }

            if (unresolvedAnchors.Count == 0 && (messagesSinceFold >= foldBatch || atStart))
            {
                if (TryEvaluate(
                        records, sessionId, limitValue, beforeMessageId, atStart, reader.BytesRead,
                        unreadable, tailTruncated,
                        out SessionTailReadResult? page, out string? error, out _))
                {
                    return Result.Success(new SessionTailPageResult(
                        page!,
                        BuildWindow(records, windowStartOffset, atStart, unreadable, tailTruncated)));
                }

                if (error is not null)
                {
                    return Result.Failure<SessionTailPageResult>(error);
                }

                messagesSinceFold = 0;
            }
        }

        if (TryEvaluate(
                records, sessionId, limitValue, beforeMessageId, atStart: true, reader.BytesRead,
                unreadable, tailTruncated,
                out SessionTailReadResult? finalPage, out string? finalError, out _))
        {
            return Result.Success(new SessionTailPageResult(
                finalPage!,
                BuildWindow(records, 0, atStart: true, unreadable, tailTruncated)));
        }

        return Result.Failure<SessionTailPageResult>(
            finalError ?? SessionStoreErrors.MessageNotFound(sessionId, beforeMessageId ?? string.Empty));
    }

    private static SessionTailScanWindow BuildWindow(
        List<TailScannedRecord> records,
        long windowStartOffset,
        bool atStart,
        int unreadable,
        bool tailTruncated)
    {
        TailScannedRecord[] array = records.ToArray();
        long estimated = 0;
        for (int i = 0; i < array.Length; i++)
        {
            TailScannedRecord record = array[i];
            estimated += record.ByteLength + 64L + (record.IsRewind ? 32L : 0L);
        }

        return new SessionTailScanWindow(
            array,
            atStart ? 0 : windowStartOffset,
            atStart,
            unreadable,
            tailTruncated,
            estimated);
    }

    private static bool TryEvaluate(
        List<TailScannedRecord> records,
        string sessionId,
        int limit,
        string? beforeMessageId,
        bool atStart,
        long bytesScanned,
        int unreadable,
        bool tailTruncated,
        out SessionTailReadResult? page,
        out string? error,
        out bool needMore)
    {
        page = null;
        error = null;
        needMore = false;

        IReadOnlyList<AgentMessage> surface = FoldSuffix(records);
        if (!TryBuildPage(
                surface,
                sessionId,
                limit,
                beforeMessageId,
                atStart,
                out int startIndex,
                out int count,
                out bool hasEarlier,
                out error,
                out needMore))
        {
            return false;
        }

        var result = new AgentMessage[count];
        for (int i = 0; i < count; i++)
        {
            result[i] = surface[startIndex + i];
        }

        string? cursor = count > 0 ? result[0].Id : null;
        page = new SessionTailReadResult(
            result,
            hasEarlier,
            cursor,
            bytesScanned,
            unreadable,
            tailTruncated);
        return true;
    }

    private static bool FoldScannedLine(
        TailLine line,
        string sessionId,
        bool isFirst,
        List<TailScannedRecord> records,
        HashSet<string> scannedMessageIds,
        HashSet<string> unresolvedAnchors,
        ref int unreadable,
        ref bool tailTruncated)
    {
        ReadOnlySpan<byte> record = line.Bytes;
        if (record.IsEmpty || record.IndexOfAnyExcept((byte)' ', (byte)'\t') < 0)
        {
            return false;
        }

        if (SessionFileReader.IsSessionHeaderLine(record) || SessionFileReader.IsCheckpointLine(record))
        {
            return false;
        }

        if (SessionFileReader.IsRewindLine(record))
        {
            if (TryParseRewind(record, out SessionRewindEntry? rewind))
            {
                records.Add(new TailScannedRecord(
                    line.StartOffset, line.ByteLength, null, rewind!));
                string? anchor = rewind!.AnchorId;
                if (!string.IsNullOrEmpty(anchor) && !scannedMessageIds.Contains(anchor))
                {
                    unresolvedAnchors.Add(anchor);
                }

                return true;
            }

            unreadable++;
            if (isFirst && line.Unterminated)
            {
                tailTruncated = true;
            }

            return false;
        }

        if (SessionFileReader.IsGoalLine(record)
            || SessionFileReader.IsFeedbackLine(record)
            || SessionFileReader.IsCompactionLine(record)
            || SessionFileReader.IsOperationLine(record))
        {
            return false;
        }

        Result<AgentMessage> parsed = JsonlLineParser.Parse(record, sessionId);
        if (parsed.IsFailure)
        {
            unreadable++;
            if (isFirst && line.Unterminated)
            {
                tailTruncated = true;
            }

            return false;
        }

        AgentMessage message = parsed.Value;
        records.Add(new TailScannedRecord(line.StartOffset, line.ByteLength, message, null));
        if (!string.IsNullOrEmpty(message.Id))
        {
            scannedMessageIds.Add(message.Id);
            unresolvedAnchors.Remove(message.Id);
        }

        return true;
    }

    private static bool TryParseRewind(ReadOnlySpan<byte> record, out SessionRewindEntry? entry)
    {
        try
        {
            entry = JsonSerializer.Deserialize(record, JsonlCodecContext.Default.SessionRewindEntry);
        }
        catch (JsonException)
        {
            entry = null;
            return false;
        }

        return entry is { Type: "rewind", Id: { Length: > 0 } };
    }

    private static IReadOnlyList<AgentMessage> FoldSuffix(List<TailScannedRecord> newestFirst)
    {
        var log = new List<SessionLogEntry>(newestFirst.Count);
        int position = 0;
        for (int i = newestFirst.Count - 1; i >= 0; i--)
        {
            TailScannedRecord record = newestFirst[i];
            if (record.IsRewind)
            {
                SessionRewindEntry rewind = record.Rewind!;
                log.Add(new SessionLogEntry
                {
                    Kind = SessionLogEntryKind.Rewind,
                    Id = rewind.Id,
                    Position = position++,
                    AnchorId = rewind.AnchorId,
                    OccurredAt = rewind.At,
                    RemovedCount = rewind.Removed,
                });
            }
            else if (record.Message is { } message)
            {
                log.Add(new SessionLogEntry
                {
                    Kind = SessionLogEntryKind.Message,
                    Id = message.Id,
                    Position = position++,
                    Message = message,
                });
            }
        }

        return SessionLogFold.Fold(log).Current;
    }

    private static bool TryBuildPage(
        IReadOnlyList<AgentMessage> surface,
        string sessionId,
        int limit,
        string? beforeMessageId,
        bool atStart,
        out int startIndex,
        out int count,
        out bool hasEarlier,
        out string? error,
        out bool needMore)
    {
        startIndex = 0;
        count = 0;
        hasEarlier = false;
        error = null;
        needMore = false;

        if (string.IsNullOrEmpty(beforeMessageId))
        {
            if (surface.Count > limit || atStart)
            {
                int take = Math.Min(limit, surface.Count);
                startIndex = surface.Count - take;
                count = take;
                hasEarlier = startIndex > 0;
                return true;
            }

            needMore = true;
            return false;
        }

        int index = -1;
        for (int i = 0; i < surface.Count; i++)
        {
            if (string.Equals(surface[i].Id, beforeMessageId, StringComparison.Ordinal))
            {
                index = i;
                break;
            }
        }

        if (index >= 0)
        {
            if (index > limit || atStart)
            {
                startIndex = Math.Max(0, index - limit);
                count = index - startIndex;
                hasEarlier = startIndex > 0;
                return true;
            }

            needMore = true;
            return false;
        }

        if (atStart)
        {
            error = SessionStoreErrors.MessageNotFound(sessionId, beforeMessageId ?? string.Empty);
            return false;
        }

        needMore = true;
        return false;
    }

    private readonly record struct TailLine(
        byte[] Bytes,
        bool Unterminated,
        bool Oversized,
        long StartOffset,
        int ByteLength);

    /// <summary>
    ///     Walks a file backwards in chunks, yielding each record from the last
    ///     byte toward the start without reading the whole file up front.
    /// </summary>
    private sealed class ReverseLineReader : IDisposable
    {
        private readonly FileStream _stream;
        private readonly long _endOffset;
        private byte[] _buffer;
        private int _cursor;
        private long _windowStart;
        private bool _finished;
        private bool _fileEndsWithNewline;
        private bool _firstYielded;
        private bool _discardOversized;
        private long _bytesRead;

        internal ReverseLineReader(FileStream stream, long endOffset)
        {
            _stream = stream;
            _endOffset = endOffset;
            int initial = (int)Math.Min(InitialChunkBytes, endOffset);
            _buffer = ArrayPool<byte>.Shared.Rent(Math.Max(1024, initial));
            _windowStart = endOffset - initial;
            _cursor = initial;
            ReadExactly(stream, endOffset - initial, _buffer.AsSpan(0, initial));
            _bytesRead = initial;
            _fileEndsWithNewline = initial > 0 && _buffer[initial - 1] == (byte)'\n';
        }

        internal bool AtStart => _finished;

        internal long BytesRead => _bytesRead;

        internal async ValueTask<TailLine?> ReadPreviousLineAsync(CancellationToken ct)
        {
            while (true)
            {
                if (_finished)
                {
                    return null;
                }

                int newline = LastNewlineInUnread();

                if (newline >= 0)
                {
                    int lineStart = newline + 1;
                    int lineLength = _cursor - lineStart;
                    if (lineStart == _cursor && _windowStart + lineStart == _endOffset)
                    {
                        // The file ended with LF: the empty slice after it is not a record.
                        _cursor = newline;
                        continue;
                    }

                    return ConsumeLine(lineStart, lineLength, newline);
                }

                if (_windowStart == 0)
                {
                    _finished = true;
                    if (_cursor == 0)
                    {
                        return null;
                    }

                    TailLine line = ConsumeLine(0, _cursor, nextCursor: 0);
                    _finished = true;
                    return line;
                }

                await PrependChunkAsync(ct).ConfigureAwait(false);
            }
        }

        private int LastNewlineInUnread() =>
            _cursor > 0 ? _buffer.AsSpan(0, _cursor).LastIndexOf((byte)'\n') : -1;

        private TailLine ConsumeLine(int lineStart, int lineLength, int nextCursor)
        {
            bool unterminated = !_firstYielded && !_fileEndsWithNewline;
            _firstYielded = true;
            _cursor = nextCursor;
            long startOffset = _windowStart + lineStart;

            if (_discardOversized)
            {
                _discardOversized = false;
                return new TailLine(Array.Empty<byte>(), unterminated, Oversized: true, startOffset, lineLength);
            }

            if (lineLength > MaxLineBytes)
            {
                return new TailLine(Array.Empty<byte>(), unterminated, Oversized: true, startOffset, lineLength);
            }

            byte[] bytes = new byte[lineLength];
            if (lineLength > 0)
            {
                _buffer.AsSpan(lineStart, lineLength).CopyTo(bytes);
                if (bytes[^1] == (byte)'\r')
                {
                    bytes = bytes[..^1];
                }
            }

            if (_windowStart == 0 && lineStart == 0
                && bytes.Length >= 3
                && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                bytes = bytes[3..];
            }

            if (_cursor == 0 && _windowStart == 0)
            {
                _finished = true;
            }

            return new TailLine(bytes, unterminated, Oversized: false, startOffset, lineLength);
        }

        private async Task PrependChunkAsync(CancellationToken ct)
        {
            // _cursor is the count of unread bytes still at the FRONT of the
            // buffer. Everything after it was already yielded and can be dropped.
            if (_discardOversized)
            {
                _cursor = 0;
            }

            if (_cursor >= MaxLineBytes && !_discardOversized)
            {
                _discardOversized = true;
                _cursor = 0;
            }

            int unread = _cursor;
            int prefix = (int)Math.Min(InitialChunkBytes, _windowStart);
            long newStart = _windowStart - prefix;
            int needed = prefix + unread;

            if (needed > _buffer.Length)
            {
                int capacity = Math.Max(_buffer.Length * 2, needed);
                byte[] bigger = ArrayPool<byte>.Shared.Rent(capacity);
                Array.Copy(_buffer, 0, bigger, prefix, unread);
                ArrayPool<byte>.Shared.Return(_buffer);
                _buffer = bigger;
            }
            else if (unread > 0)
            {
                Array.Copy(_buffer, 0, _buffer, prefix, unread);
            }

            _stream.Seek(newStart, SeekOrigin.Begin);
            int read = 0;
            while (read < prefix)
            {
                int n = await _stream.ReadAsync(
                    _buffer.AsMemory(read, prefix - read), ct).ConfigureAwait(false);
                if (n <= 0)
                {
                    break;
                }

                read += n;
            }

            if (read < prefix)
            {
                // File shrank under us: compact the short prefix.
                if (unread > 0)
                {
                    Array.Copy(_buffer, prefix, _buffer, read, unread);
                }

                prefix = read;
            }

            _windowStart = newStart;
            _cursor = prefix + unread;
            _bytesRead += prefix;
        }

        private static void ReadExactly(FileStream stream, long offset, Span<byte> destination)
        {
            stream.Seek(offset, SeekOrigin.Begin);
            int read = 0;
            while (read < destination.Length)
            {
                int n = stream.Read(destination[read..]);
                if (n <= 0)
                {
                    break;
                }

                read += n;
            }
        }

        public void Dispose()
        {
            ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = [];
        }
    }
}
