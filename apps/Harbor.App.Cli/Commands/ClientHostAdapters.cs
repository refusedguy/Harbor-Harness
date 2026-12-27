using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;
using Harbor.Ui.App.Client;

namespace Harbor.App.Cli.Commands;

/// <summary>
///     Temporary renderer adapter from the legacy <see cref="IAgent" /> host
///     surface onto <see cref="HarborClientHost.Run" />. All binding, prompt,
///     abort and steering behavior lives in the app-layer run controller; the
///     adapter disappears when the TUI adapter host lands (ADR-088 H1-H2).
/// </summary>
internal sealed class HarborClientHostAgent(HarborClientHost clientHost) : IAgent
{
    private readonly HarborClientHost _clientHost = clientHost ?? throw new ArgumentNullException(nameof(clientHost));

    public Maybe<AgentState> State => _clientHost.Run.State;

    public CancellationToken AbortToken => _clientHost.Run.AbortToken;

    public void Initialize(Session session, AgentDefinition agent)
    {
        _clientHost.Run.SetActiveSession(session, agent);
        _clientHost.Sessions.SetActiveSession(session);
    }

    public IDisposable Subscribe(Func<AgentEvent, CancellationToken, ValueTask> listener) =>
        _clientHost.Subscribe(listener);

    public Task<Result> PromptAsync(UserMessage message, CancellationToken ct = default) =>
        _clientHost.Run.PromptAsync(message, ct);

    public Task<Result> PromptAsync(string text, CancellationToken ct = default) =>
        _clientHost.Run.PromptAsync(text, ct);

    public void RequestAbort() => _clientHost.Run.RequestAbort();

    public Task WaitForIdleAsync(CancellationToken ct = default) =>
        _clientHost.Run.WaitForIdleAsync(ct);

    public void ResetAbortSource() => _clientHost.Run.ResetAbortSource();

    public void Steer(AgentMessage message) => _clientHost.Run.Steer(message);

    public void Dispose()
    {
    }
}

/// <summary>
///     Temporary renderer adapter from the legacy <see cref="ISessionStore" />
///     and paging surface onto <see cref="HarborClientHost.Sessions" />. The
///     app-layer session controller owns readiness, paging and transcript
///     semantics; the adapter disappears with the TUI adapter host follow-up.
/// </summary>
internal sealed class HarborClientHostSessionStore(HarborClientHost clientHost) : ISessionStore, IPagedSessionStore
{
    private readonly HarborClientHost _clientHost = clientHost ?? throw new ArgumentNullException(nameof(clientHost));

    public Task<Result<Session>> CreateAsync(
        string directory, string agentName, string providerId, string modelId, CancellationToken ct = default) =>
        _clientHost.Sessions.CreateAsync(directory, agentName, providerId, modelId, ct);

    public Task<Result<Session>> GetAsync(string sessionId, CancellationToken ct = default) =>
        _clientHost.Sessions.GetAsync(sessionId, ct);

    public Task<Result<IReadOnlyList<Session>>> ListAsync(
        string? projectId = null, CancellationToken ct = default) =>
        _clientHost.Sessions.ListAsync(projectId, ct);

    public Task<Result> AppendMessageAsync(
        string sessionId, AgentMessage message, CancellationToken ct = default) =>
        _clientHost.Sessions.AppendMessageAsync(sessionId, message, ct);

    public Task<Result> UpdateMessageAsync(
        string sessionId, AgentMessage message, CancellationToken ct = default) =>
        _clientHost.Sessions.UpdateMessageAsync(sessionId, message, ct);

    public Task<Result<IReadOnlyList<AgentMessage>>> GetMessagesAsync(
        string sessionId, CancellationToken ct = default) =>
        _clientHost.Sessions.GetMessagesAsync(sessionId, ct);

    public Task<Result<SessionTranscript>> GetTranscriptAsync(
        string sessionId, CancellationToken ct = default) =>
        _clientHost.Sessions.GetTranscriptAsync(sessionId, ct);

    public Task<Result> DeleteAsync(string sessionId, CancellationToken ct = default) =>
        _clientHost.Sessions.DeleteAsync(sessionId, ct);

    public Task<Result> UpdateAsync(Session session, CancellationToken ct = default) =>
        _clientHost.Sessions.UpdateAsync(session, ct);

    public Task<Result<SessionMetadata>> GetStatsAsync(
        string sessionId, CancellationToken ct = default) =>
        _clientHost.Sessions.GetStatsAsync(sessionId, ct);

    public Task<Result> UpdateStatsAsync(
        string sessionId, SessionMetadata metadata, CancellationToken ct = default) =>
        _clientHost.Sessions.UpdateStatsAsync(sessionId, metadata, ct);

    public Task<Result<SessionMessagePage>> GetMessagesPageAsync(
        string sessionId,
        int limit,
        string? beforeMessageId = null,
        CancellationToken ct = default) =>
        _clientHost.Sessions.GetMessagesPageAsync(sessionId, limit, beforeMessageId, ct);
}
