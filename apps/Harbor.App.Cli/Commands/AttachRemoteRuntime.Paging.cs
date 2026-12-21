using CSharpFunctionalExtensions;
using Harbor.Abstractions.Sessions;

namespace Harbor.App.Cli.Commands;

internal sealed partial class ReconnectingHarborClient
{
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
