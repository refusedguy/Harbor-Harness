using Harbor.Abstractions.Sessions;

namespace Harbor.Ipc;

public sealed partial class ReconnectingHarborClient
{
    /// <inheritdoc />
    public Task<Result<SessionMessagePage>> GetMessagesPageAsync(
        string sessionId,
        int limit,
        string? beforeMessageId = null,
        CancellationToken ct = default) =>
        ExecuteAsync(
            token => _inner.GetMessagesPageAsync(sessionId, limit, beforeMessageId, token),
            retry: true,
            ct);
}
