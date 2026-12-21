namespace Harbor.Storage.Jsonl;

/// <summary>
///     Derives a session's <see cref="SessionMetadata" /> from the JSONL file
///     without materializing its message log. The fold matches
///     <see cref="SessionStatsAggregator" /> over the surface: latest version
///     per message id, rewind events applied in log order, assistant usage
///     only.
/// </summary>
internal static class SessionFileStatsReader
{
    private const int StatsChunkBytes = 64 * 1024;

    internal static async Task<Result<SessionMetadata>> ReadAsync(
        string sessionFile,
        string sessionId,
        CancellationToken ct)
    {
        Result<StatsAttempt> attempt = await SessionSnapshotRetryPolicy.ExecuteAsync(
            attempt: innerCt => ReadOnceAsync(sessionFile, sessionId, innerCt),
            isComplete: result => result.Match(won => won.Stable, _ => true),
            ct).ConfigureAwait(false);

        return attempt.IsFailure
            ? attempt.ConvertFailure<SessionMetadata>()
            : attempt.Map(won => won.Metadata);
    }

    private static async Task<Result<StatsAttempt>> ReadOnceAsync(
        string sessionFile,
        string sessionId,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var stat = SessionFileStat.Read(sessionFile);
        if (stat.Length > int.MaxValue)
        {
            return Result.Failure<StatsAttempt>(
                $"Session file too large ({stat.Length} bytes); refusing unbounded read.");
        }

        var accumulator = new StatsAccumulator();
        long lastRead;
        long budget;
        using (var fs = new FileStream(
                   sessionFile, FileMode.Open, FileAccess.Read, FileShare.Read,
                   bufferSize: 64 * 1024, useAsync: true))
        {
            budget = fs.Length;
            if (budget > int.MaxValue)
            {
                return Result.Failure<StatsAttempt>(
                    $"Session file too large ({budget} bytes); refusing unbounded read.");
            }

            using var reader = new ChunkedLineReader(fs, StatsChunkBytes) { ByteCeiling = budget };
            while (await reader.FillAsync(ct).ConfigureAwait(false))
            {
                while (reader.TryGetRecord(out var record))
                {
                    accumulator.AddRecord(
                        record, sessionId, stat.LastWriteUtc, sessionFile);
                }

                if (accumulator.FormatError is not null)
                {
                    break;
                }
            }

            if (accumulator.FormatError is null && reader.TryGetTrailingRecord(out var trailing))
            {
                accumulator.AddRecord(
                    trailing, sessionId, stat.LastWriteUtc, sessionFile);
            }

            lastRead = reader.BytesRead;
        }

        if (accumulator.FormatError is { } formatError)
        {
            return Result.Failure<StatsAttempt>(formatError);
        }

        var after = SessionFileStat.Read(sessionFile);
        bool stable = lastRead == budget && after.Matches(stat) && after.Length == budget;
        return Result.Success(new StatsAttempt(accumulator.BuildMetadata(), stable));
    }

    private sealed record StatsAttempt(SessionMetadata Metadata, bool Stable);

    private struct Entry
    {
        internal int FirstPosition;
        internal bool IsAssistant;
        internal int InputTokens;
        internal int OutputTokens;
        internal int ReasoningTokens;
        internal int CacheReadTokens;
        internal int CacheWriteTokens;
    }

    private readonly record struct RewindRecord(int Position, string? AnchorId);

    private sealed class StatsAccumulator
    {
        private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
        private readonly List<RewindRecord> _rewinds = [];
        private bool _headerSeen;
        private int _logCount;

        internal string? FormatError { get; private set; }

        internal void AddRecord(
            ReadOnlySpan<byte> record,
            string sessionId,
            DateTimeOffset fileLastWriteUtc,
            string sessionFile)
        {
            if (record.IsEmpty || record.IndexOfAnyExcept((byte)' ', (byte)'\t') < 0)
            {
                return;
            }

            if (SessionFileReader.IsSessionHeaderLine(record))
            {
                CaptureHeader(record, sessionId, fileLastWriteUtc, sessionFile);
                return;
            }

            if (SessionFileReader.IsCheckpointLine(record))
            {
                return;
            }

            if (SessionFileReader.IsRewindLine(record))
            {
                if (TryParseRewind(record, out SessionRewindEntry? rewind))
                {
                    _rewinds.Add(new RewindRecord(_logCount++, rewind!.AnchorId));
                }

                return;
            }

            if (SessionFileReader.IsGoalLine(record)
                || SessionFileReader.IsFeedbackLine(record)
                || SessionFileReader.IsCompactionLine(record)
                || SessionFileReader.IsOperationLine(record))
            {
                return;
            }

            if (!JsonlLineParser.TryReadStats(record, out string? id, out bool isAssistant, out Usage usage)
                || id is null)
            {
                return;
            }

            int position = _logCount++;
            if (_entries.TryGetValue(id, out Entry entry))
            {
                entry.IsAssistant = isAssistant;
                entry.InputTokens = isAssistant ? usage.InputTokens : 0;
                entry.OutputTokens = isAssistant ? usage.OutputTokens : 0;
                entry.ReasoningTokens = isAssistant ? usage.ReasoningTokens ?? 0 : 0;
                entry.CacheReadTokens = isAssistant ? usage.CacheReadTokens ?? 0 : 0;
                entry.CacheWriteTokens = isAssistant ? usage.CacheWriteTokens ?? 0 : 0;
                _entries[id] = entry;
                return;
            }

            _entries.Add(id, new Entry
            {
                FirstPosition = position,
                IsAssistant = isAssistant,
                InputTokens = isAssistant ? usage.InputTokens : 0,
                OutputTokens = isAssistant ? usage.OutputTokens : 0,
                ReasoningTokens = isAssistant ? usage.ReasoningTokens ?? 0 : 0,
                CacheReadTokens = isAssistant ? usage.CacheReadTokens ?? 0 : 0,
                CacheWriteTokens = isAssistant ? usage.CacheWriteTokens ?? 0 : 0,
            });
        }

        private void CaptureHeader(
            ReadOnlySpan<byte> record,
            string sessionId,
            DateTimeOffset fileLastWriteUtc,
            string sessionFile)
        {
            if (_headerSeen)
            {
                return;
            }

            _headerSeen = true;
            try
            {
                var header = JsonSerializer.Deserialize(
                    record, JsonlCodecContext.Default.SessionHeaderEntry);
                if (header is null)
                {
                    return;
                }

                var migrated = SessionFormatMigrator.MigrateToCurrent(
                    header, fileLastWriteUtc, sessionId, sessionFile);
                if (migrated.IsFailure)
                {
                    FormatError = migrated.Error;
                }
            }
            catch (JsonException)
            {
            }
        }

        private static bool TryParseRewind(ReadOnlySpan<byte> record, out SessionRewindEntry? entry)
        {
            try
            {
                entry = JsonSerializer.Deserialize(
                    record, JsonlCodecContext.Default.SessionRewindEntry);
            }
            catch (JsonException)
            {
                entry = null;
                return false;
            }

            return entry is { Type: "rewind", Id: { Length: > 0 } };
        }

        internal SessionMetadata BuildMetadata()
        {
            var firstPositions = new List<int>(_entries.Count);
            foreach (Entry entry in _entries.Values)
            {
                firstPositions.Add(entry.FirstPosition);
            }

            firstPositions.Sort();

            var hidden = new HashSet<int>();
            foreach (RewindRecord rewind in _rewinds)
            {
                if (string.IsNullOrEmpty(rewind.AnchorId)
                    || !_entries.TryGetValue(rewind.AnchorId, out Entry anchor))
                {
                    continue;
                }

                if (hidden.Contains(anchor.FirstPosition))
                {
                    continue;
                }

                int start = UpperBound(firstPositions, anchor.FirstPosition);
                for (int i = start; i < firstPositions.Count && firstPositions[i] < rewind.Position; i++)
                {
                    hidden.Add(firstPositions[i]);
                }
            }

            int input = 0;
            int output = 0;
            int reasoning = 0;
            int cacheRead = 0;
            int cacheWrite = 0;
            int count = 0;

            foreach (Entry entry in _entries.Values)
            {
                if (!entry.IsAssistant || hidden.Contains(entry.FirstPosition))
                {
                    continue;
                }

                input += entry.InputTokens;
                output += entry.OutputTokens;
                reasoning += entry.ReasoningTokens;
                cacheRead += entry.CacheReadTokens;
                cacheWrite += entry.CacheWriteTokens;
                count++;
            }

            bool hasUsage = input != 0
                || output != 0
                || reasoning != 0
                || cacheRead != 0
                || cacheWrite != 0;

            return new SessionMetadata(
                0m,
                input,
                output,
                reasoning,
                cacheRead,
                cacheWrite,
                count,
                null,
                IsCostKnown: !hasUsage);
        }

        private static int UpperBound(List<int> sorted, int value)
        {
            int low = 0;
            int high = sorted.Count;
            while (low < high)
            {
                int middle = low + ((high - low) / 2);
                if (sorted[middle] <= value)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle;
                }
            }

            return low;
        }
    }
}
