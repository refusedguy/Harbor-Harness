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
        if (limit <= 0)
        {
            return Result.Failure<SessionTailReadResult>("Page limit must be greater than zero.");
        }

        ct.ThrowIfCancellationRequested();

        await using var stream = new FileStream(
            sessionFile, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 64 * 1024, useAsync: true);

        long length = stream.Length;
        if (length == 0)
        {
            return Result.Success(new SessionTailReadResult(
                Array.Empty<AgentMessage>(), HasEarlier: false, NextCursor: null,
                BytesScanned: 0, UnreadableRecordCount: 0, IsTailTruncated: false));
        }

        using var reader = new ReverseLineReader(stream, length);
        var records = new List<ScannedRecord>();
        var scannedMessageIds = new HashSet<string>(StringComparer.Ordinal);
        int unreadable = 0;
        bool tailTruncated = false;
        bool firstLine = true;
        int limitValue = Math.Max(1, limit);

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            TailLine? next = await reader.ReadPreviousLineAsync(ct).ConfigureAwait(false);
            if (next is null)
            {
                break;
            }

            TailLine line = next.Value;
            bool isFirst = firstLine;
            firstLine = false;

            if (line.Oversized)
            {
                unreadable++;
                if (isFirst && line.Unterminated)
                {
                    tailTruncated = true;
                }

                continue;
            }

            if (!FoldScannedLine(
                    line.Bytes,
                    sessionId,
                    isFirst,
                    line.Unterminated,
                    records,
                    scannedMessageIds,
                    ref unreadable,
                    ref tailTruncated))
            {
                continue;
            }

            if (HasUnresolvedRewindAnchor(records, scannedMessageIds) && !reader.AtStart)
            {
                continue;
            }

            IReadOnlyList<AgentMessage> surface = FoldSuffix(records);
            if (TryBuildPage(
                    surface,
                    sessionId,
                    limitValue,
                    beforeMessageId,
                    reader.AtStart,
                    out int startIndex,
                    out int count,
                    out bool hasEarlier,
                    out string? error,
                    out bool needMore))
            {
                var page = new AgentMessage[count];
                for (int i = 0; i < count; i++)
                {
                    page[i] = surface[startIndex + i];
                }

                string? cursor = count > 0 ? page[0].Id : null;
                return Result.Success(new SessionTailReadResult(
                    page,
                    hasEarlier,
                    cursor,
                    reader.BytesRead,
                    unreadable,
                    tailTruncated));
            }

            if (error is not null)
            {
                return Result.Failure<SessionTailReadResult>(error);
            }

            if (!needMore)
            {
                break;
            }
        }

        // File start reached: fold whatever suffix we collected and answer the
        // final page (or the missing-cursor error).
        IReadOnlyList<AgentMessage> finalSurface = FoldSuffix(records);
        if (TryBuildPage(
                finalSurface,
                sessionId,
                limitValue,
                beforeMessageId,
                atStart: true,
                out int finalStart,
                out int finalCount,
                out bool finalHasEarlier,
                out string? finalError,
                out _))
        {
            var page = new AgentMessage[finalCount];
            for (int i = 0; i < finalCount; i++)
            {
                page[i] = finalSurface[finalStart + i];
            }

            return Result.Success(new SessionTailReadResult(
                page,
                finalHasEarlier,
                finalCount > 0 ? page[0].Id : null,
                reader.BytesRead,
                unreadable,
                tailTruncated));
        }

        return Result.Failure<SessionTailReadResult>(
            finalError ?? SessionStoreErrors.MessageNotFound(sessionId, beforeMessageId ?? string.Empty));
    }

    private static bool FoldScannedLine(
        byte[] bytes,
        string sessionId,
        bool isFirst,
        bool unterminated,
        List<ScannedRecord> records,
        HashSet<string> scannedMessageIds,
        ref int unreadable,
        ref bool tailTruncated)
    {
        ReadOnlySpan<byte> record = bytes;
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
                records.Add(ScannedRecord.ForRewind(rewind!));
            }
            else
            {
                unreadable++;
                if (isFirst && unterminated)
                {
                    tailTruncated = true;
                }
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
            if (isFirst && unterminated)
            {
                tailTruncated = true;
            }

            return false;
        }

        AgentMessage message = parsed.Value;
        records.Add(ScannedRecord.ForMessage(message));
        if (!string.IsNullOrEmpty(message.Id))
        {
            scannedMessageIds.Add(message.Id);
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

    private static bool HasUnresolvedRewindAnchor(
        List<ScannedRecord> records,
        HashSet<string> scannedMessageIds)
    {
        for (int i = 0; i < records.Count; i++)
        {
            ScannedRecord record = records[i];
            if (record.IsRewind
                && !string.IsNullOrEmpty(record.AnchorId)
                && !scannedMessageIds.Contains(record.AnchorId!))
            {
                return true;
            }
        }

        return false;
    }

    private static IReadOnlyList<AgentMessage> FoldSuffix(List<ScannedRecord> newestFirst)
    {
        var log = new List<SessionLogEntry>(newestFirst.Count);
        int position = 0;
        for (int i = newestFirst.Count - 1; i >= 0; i--, position++)
        {
            ScannedRecord record = newestFirst[i];
            if (record.IsRewind)
            {
                log.Add(new SessionLogEntry
                {
                    Kind = SessionLogEntryKind.Rewind,
                    Id = record.Id,
                    Position = position,
                    AnchorId = record.AnchorId,
                    OccurredAt = record.OccurredAt,
                    RemovedCount = record.RemovedCount,
                });
            }
            else
            {
                log.Add(new SessionLogEntry
                {
                    Kind = SessionLogEntryKind.Message,
                    Id = record.Id,
                    Position = position,
                    Message = record.Message,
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

    private readonly record struct ScannedRecord(
        bool IsRewind,
        string Id,
        AgentMessage? Message,
        string? AnchorId,
        DateTimeOffset? OccurredAt,
        int RemovedCount)
    {
        internal static ScannedRecord ForMessage(AgentMessage message) =>
            new(false, message.Id, message, null, null, 0);

        internal static ScannedRecord ForRewind(SessionRewindEntry entry) =>
            new(true, entry.Id, null, entry.AnchorId, entry.At, entry.Removed);
    }

    private readonly record struct TailLine(byte[] Bytes, bool Unterminated, bool Oversized);

    /// <summary>
    ///     Walks a file backwards in chunks, yielding each record from the last
    ///     byte toward the start without reading the whole file up front.
    /// </summary>
    private sealed class ReverseLineReader : IDisposable
    {
        private readonly FileStream _stream;
        private byte[] _buffer;
        private int _cursor;
        private long _windowStart;
        private bool _finished;
        private bool _fileEndsWithNewline;
        private bool _firstYielded;
        private bool _discardOversized;
        private long _bytesRead;

        internal ReverseLineReader(FileStream stream, long fileLength)
        {
            _stream = stream;
            int initial = (int)Math.Min(InitialChunkBytes, fileLength);
            _buffer = ArrayPool<byte>.Shared.Rent(Math.Max(1024, initial));
            _windowStart = fileLength - initial;
            _cursor = initial;
            ReadExactly(stream, fileLength - initial, _buffer.AsSpan(0, initial));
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
                    if (lineStart == _cursor && _windowStart + lineStart == _stream.Length)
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

            if (_discardOversized)
            {
                _discardOversized = false;
                return new TailLine(Array.Empty<byte>(), unterminated, Oversized: true);
            }

            if (lineLength > MaxLineBytes)
            {
                return new TailLine(Array.Empty<byte>(), unterminated, Oversized: true);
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

            return new TailLine(bytes, unterminated, Oversized: false);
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
