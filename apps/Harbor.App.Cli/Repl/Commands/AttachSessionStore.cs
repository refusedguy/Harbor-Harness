using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary>
///     Startup gate for the attach client's remote session store. Before the
///     daemon handshake resolves a session, reads return empty so the first
///     frame never waits on IPC; after <see cref="MarkReady" /> the same reads
///     go to the daemon-backed store.
/// </summary>
internal sealed class AttachSessionStore(ISessionStore inner) : ISessionStore
{
    private readonly ISessionStore _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    private volatile bool _ready;

    internal void MarkReady() => _ready = true;

    public Task<Result<Session>> CreateAsync(
        string directory, string agentName, string providerId, string modelId, CancellationToken ct = default) =>
        _inner.CreateAsync(directory, agentName, providerId, modelId, ct);

    public Task<Result<Session>> GetAsync(string sessionId, CancellationToken ct = default) =>
        _inner.GetAsync(sessionId, ct);

    public Task<Result<IReadOnlyList<Session>>> ListAsync(string? projectId = null, CancellationToken ct = default) =>
        _ready
            ? _inner.ListAsync(projectId, ct)
            : Task.FromResult(Result.Success<IReadOnlyList<Session>>([]));

    public Task<Result> AppendMessageAsync(string sessionId, AgentMessage message, CancellationToken ct = default) =>
        _inner.AppendMessageAsync(sessionId, message, ct);

    public Task<Result> UpdateMessageAsync(string sessionId, AgentMessage message, CancellationToken ct = default) =>
        _inner.UpdateMessageAsync(sessionId, message, ct);

    public Task<Result<IReadOnlyList<AgentMessage>>> GetMessagesAsync(
        string sessionId, CancellationToken ct = default) =>
        _ready
            ? _inner.GetMessagesAsync(sessionId, ct)
            : Task.FromResult(Result.Success<IReadOnlyList<AgentMessage>>([]));

    public async Task<Result<SessionTranscript>> GetTranscriptAsync(
        string sessionId, CancellationToken ct = default)
    {
        Result<IReadOnlyList<AgentMessage>> messages = await GetMessagesAsync(sessionId, ct).ConfigureAwait(false);
        if (messages.IsFailure)
        {
            return messages.ConvertFailure<SessionTranscript>();
        }

        return Result.Success(new SessionTranscript(
            messages.Value,
            new TranscriptIntegrity(0, false, Array.Empty<ToolCallPart>())));
    }

    public Task<Result> DeleteAsync(string sessionId, CancellationToken ct = default) =>
        _inner.DeleteAsync(sessionId, ct);

    public Task<Result> UpdateAsync(Session session, CancellationToken ct = default) =>
        _inner.UpdateAsync(session, ct);

    public Task<Result<SessionMetadata>> GetStatsAsync(string sessionId, CancellationToken ct = default) =>
        _inner.GetStatsAsync(sessionId, ct);

    public Task<Result> UpdateStatsAsync(
        string sessionId, SessionMetadata metadata, CancellationToken ct = default) =>
        _inner.UpdateStatsAsync(sessionId, metadata, ct);
}
