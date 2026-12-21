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

        if (cachedWindow is null)
        {
            Result<int> generation = SessionFileReader.ReadFormatGeneration(sessionFile, sessionId);
            if (generation.IsFailure)
            {
                return generation.ConvertFailure<SessionMessagePage>();
            }
        }

        Result<SessionTailPageResult> tail = await SessionFileTailReader.ReadTailWindowAsync(
            sessionFile, sessionId, limit, beforeMessageId, cachedWindow, ct).ConfigureAwait(false);
        if (tail.IsFailure)
        {
            return tail.ConvertFailure<SessionMessagePage>();
        }

        SessionTailPageResult result = tail.Value;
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

        return Result.Success(new SessionMessagePage(
            result.Page.Messages,
            result.Page.HasEarlier,
            result.Page.NextCursor));
    }
}
