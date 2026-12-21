using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;
using Harbor.Ipc;
using Harbor.Ipc.Protocol;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary>
///     Startup gate for the attach client's remote session store. Before the
///     daemon handshake resolves a session, reads return empty so the first
///     frame never waits on IPC; after <see cref="MarkReady" /> the same reads
///     go to the daemon-backed store.
/// </summary>
internal sealed class AttachSessionStore(ISessionStore inner, IHarborClient? pagedClient = null)
    : ISessionStore, IPagedSessionStore
{
    private readonly ISessionStore _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    private readonly IHarborClient? _pagedClient = pagedClient;
    private volatile bool _ready;

    internal void MarkReady() => _ready = true;

    public async Task<Result<SessionMessagePage>> GetMessagesPageAsync(
        string sessionId,
        int limit,
        string? beforeMessageId = null,
        CancellationToken ct = default)
    {
        if (!_ready)
        {
            return Result.Success(new SessionMessagePage(Array.Empty<AgentMessage>(), false, null));
        }

        if (_pagedClient is not null)
        {
            return await _pagedClient
                .GetMessagesPageAsync(sessionId, limit, beforeMessageId, ct)
                .ConfigureAwait(false);
        }

        if (_inner is IPagedSessionStore paged)
        {
            return await paged
                .GetMessagesPageAsync(sessionId, limit, beforeMessageId, ct)
                .ConfigureAwait(false);
        }

        Result<IReadOnlyList<AgentMessage>> all = await _inner
            .GetMessagesAsync(sessionId, ct)
            .ConfigureAwait(false);
        if (all.IsFailure)
        {
            return all.ConvertFailure<SessionMessagePage>();
        }

        return MessagePageSlicer.Slice(all.Value, limit, beforeMessageId);
    }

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
        if (!_ready)
        {
            return Result.Success(new SessionTranscript(
                Array.Empty<AgentMessage>(),
                new TranscriptIntegrity(0, false, Array.Empty<ToolCallPart>())));
        }

        Result<SessionMessagePage> page = await GetMessagesPageAsync(
            sessionId, SessionSwitchManager.HistoryPageSize, null, ct).ConfigureAwait(false);
        if (page.IsFailure)
        {
            return page.ConvertFailure<SessionTranscript>();
        }

        IReadOnlyList<AgentMessage> messages = page.Value.Messages;
        IReadOnlyList<ToolCallPart> unclosed = TranscriptInspector.FindUnclosedToolCalls(messages);
        IReadOnlyList<AgentMessage> closed = TranscriptInspector.CloseUnclosedToolCalls(messages);
        return Result.Success(new SessionTranscript(
            closed,
            new TranscriptIntegrity(0, false, unclosed)));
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
