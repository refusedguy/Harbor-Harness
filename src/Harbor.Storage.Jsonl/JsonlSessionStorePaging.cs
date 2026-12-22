using Harbor.Abstractions.Sessions;
using Harbor.Storage.Shared;

namespace Harbor.Storage.Jsonl;

public sealed partial class JsonlSessionStore : IPagedSessionStore
{
    /// <inheritdoc />
    public async Task<Result<SessionMessagePage>> GetMessagesPageAsync(
        string sessionId,
        int limit,
        string? beforeMessageId = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (limit <= 0)
        {
            return Result.Failure<SessionMessagePage>("Page limit must be greater than zero.");
        }

        return await SessionFilePaths.TryResolveSessionFile(_rootDirectory, sessionId)
            .Bind(sessionFile => ReadMessagesPageAsync(sessionFile, sessionId, limit, beforeMessageId, ct))
            .ConfigureAwait(false);
    }

    private async Task<Result<SessionMessagePage>> ReadMessagesPageAsync(
        string sessionFile,
        string sessionId,
        int limit,
        string? beforeMessageId,
        CancellationToken ct)
    {
        if (!File.Exists(sessionFile))
        {
            RemoveMessageCacheEntry(sessionId);
            return Result.Failure<SessionMessagePage>(SessionStoreErrors.SessionNotFound(sessionId));
        }

        var stat = SessionFileStat.Read(sessionFile);
        SessionTailScanWindow? cachedWindow = null;
        if (_tailCache.TryGetValue(sessionId, out SessionTailCacheEntry? cached) && cached.IsFreshFor(stat))
        {
            cachedWindow = cached.Window;
        }
        else if (cached is not null)
        {
            RemoveTailCacheEntry(sessionId);
        }

        Result<int> generation = cachedWindow is null
            ? SessionFileReader.ReadFormatGeneration(sessionFile, sessionId)
            : Result.Success(0);

        Result<SessionTailPageResult> tail = await generation
            .Bind(_ => SessionFileTailReader.ReadTailWindowAsync(
                sessionFile, sessionId, limit, beforeMessageId, cachedWindow, ct))
            .ConfigureAwait(false);

        return await tail.Bind(async result =>
        {
            if (result.Page.IsTailTruncated)
            {
                SessionFileReaderLog.TruncatedTailSkipped(_logger, sessionId);
            }

            var after = SessionFileStat.Read(sessionFile);
            if (after.Matches(stat))
            {
                StoreTailCacheEntry(sessionId, new SessionTailCacheEntry(
                    stat.LastWriteUtc,
                    stat.Length,
                    result.Window));
            }
            else
            {
                RemoveTailCacheEntry(sessionId);
            }

            IReadOnlyList<AgentMessage> pageMessages = result.Page.Messages;
            if (_spillStore is not null)
            {
                pageMessages = await SessionFileReader.HydrateMessagesAsync(
                    pageMessages, sessionId, _spillStore, _logger, ct).ConfigureAwait(false);
            }

            return Result.Success(new SessionMessagePage(
                pageMessages,
                result.Page.HasEarlier,
                result.Page.NextCursor));
        }).ConfigureAwait(false);
    }
}
