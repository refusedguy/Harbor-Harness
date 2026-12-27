using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;
using Harbor.Ipc;

namespace Harbor.App.Cli.Commands;

/// <summary>
///     <see cref="ISessionStore" /> over <see cref="IHarborClient" />. Read and
///     create/delete calls go to the daemon; local-only mutation members fail
///     loudly instead of pretending to persist.
/// </summary>
internal sealed class RemoteSessionStore : ISessionStore
{
    private readonly IHarborClient _client;

    public RemoteSessionStore(IHarborClient client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public Task<Result<Session>> CreateAsync(
        string directory, string agentName, string providerId, string modelId, CancellationToken ct = default) =>
        _client.CreateSessionAsync(directory, agentName, providerId, modelId, ct);

    public Task<Result<Session>> GetAsync(string sessionId, CancellationToken ct = default) =>
        _client.GetSessionAsync(sessionId, ct);

    public async Task<Result<IReadOnlyList<Session>>> ListAsync(string? projectId = null, CancellationToken ct = default)
    {
        Result<IReadOnlyList<Session>> listed = await _client.ListSessionsAsync(ct).ConfigureAwait(false);
        if (listed.IsFailure || string.IsNullOrEmpty(projectId))
            return listed;
        return Result.Success<IReadOnlyList<Session>>(
            listed.Value.Where(session => string.Equals(session.ProjectId, projectId, StringComparison.Ordinal)).ToArray());
    }

    public Task<Result> AppendMessageAsync(string sessionId, AgentMessage message, CancellationToken ct = default) =>
        Task.FromResult(Result.Failure("Appending messages is not supported over IPC attach."));

    public Task<Result> UpdateMessageAsync(string sessionId, AgentMessage message, CancellationToken ct = default) =>
        Task.FromResult(Result.Failure("Updating messages is not supported over IPC attach."));

    public Task<Result<IReadOnlyList<AgentMessage>>> GetMessagesAsync(string sessionId, CancellationToken ct = default) =>
        _client.GetMessagesAsync(sessionId, ct);

    public Task<Result> DeleteAsync(string sessionId, CancellationToken ct = default) =>
        _client.DeleteSessionAsync(sessionId, ct);

    public Task<Result> UpdateAsync(Session session, CancellationToken ct = default) =>
        _client.UpdateSessionAsync(session, ct);

    public async Task<Result<SessionMetadata>> GetStatsAsync(string sessionId, CancellationToken ct = default)
    {
        Result<Session> session = await _client.GetSessionAsync(sessionId, ct).ConfigureAwait(false);
        return session.Map(bound => bound.Metadata);
    }

    public Task<Result> UpdateStatsAsync(string sessionId, SessionMetadata metadata, CancellationToken ct = default) =>
        Task.FromResult(Result.Failure("Updating session stats is not supported over IPC attach."));
}
