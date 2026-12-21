using Harbor.Abstractions.Sessions;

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

        var resolved = SessionFilePaths.TryResolveSessionFile(_rootDirectory, sessionId);
        if (resolved.IsFailure)
        {
            return resolved.ConvertFailure<SessionMessagePage>();
        }

        string sessionFile = resolved.Value; // guarded: returned above on failure.
        if (!File.Exists(sessionFile))
        {
            _messageCache.TryRemove(sessionId, out _);
            return Result.Failure<SessionMessagePage>(SessionStoreErrors.SessionNotFound(sessionId));
        }

        var generation = SessionFileReader.ReadFormatGeneration(sessionFile, sessionId);
        if (generation.IsFailure)
        {
            return generation.ConvertFailure<SessionMessagePage>();
        }

        var tail = await SessionFileTailReader
            .ReadTailAsync(sessionFile, sessionId, limit, beforeMessageId, ct)
            .ConfigureAwait(false);
        if (tail.IsFailure)
        {
            return tail.ConvertFailure<SessionMessagePage>();
        }

        SessionTailReadResult result = tail.Value;
        if (result.IsTailTruncated)
        {
            SessionFileReaderLog.TruncatedTailSkipped(_logger, sessionId);
        }

        return Result.Success(new SessionMessagePage(
            result.Messages,
            result.HasEarlier,
            result.NextCursor));
    }
}
