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
            _messageCache.TryRemove(sessionId, out _);
            return Result.Failure<SessionMessagePage>(SessionStoreErrors.SessionNotFound(sessionId));
        }

        Result<SessionTailReadResult> tail = await SessionFileReader
            .ReadFormatGeneration(sessionFile, sessionId)
            .Bind(_ => SessionFileTailReader.ReadTailAsync(
                sessionFile, sessionId, limit, beforeMessageId, ct))
            .ConfigureAwait(false);

        return tail.Map(result =>
        {
            if (result.IsTailTruncated)
            {
                SessionFileReaderLog.TruncatedTailSkipped(_logger, sessionId);
            }

            return new SessionMessagePage(result.Messages, result.HasEarlier, result.NextCursor);
        });
    }
}
