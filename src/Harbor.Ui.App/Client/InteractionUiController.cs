using Harbor.Ipc;
using Harbor.Ui.App.State;

namespace Harbor.Ui.App.Client;

/// <summary>
///     Wires the client-host <see cref="InteractionController" /> to the shared
///     UI store: incoming requests project into
///     <see cref="HarborUiState.Interaction" /> (masked, session-keyed), and UI
///     submit messages emit reply effects that run through the interaction role.
/// </summary>
public sealed class InteractionUiController : IDisposable
{
    private readonly HarborUiStore _store;
    private readonly InteractionController _interactions;
    private bool _disposed;

    public InteractionUiController(HarborUiStore store, InteractionController interactions)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _interactions = interactions ?? throw new ArgumentNullException(nameof(interactions));
        _interactions.Requested += OnRequested;
        _interactions.Cleared += OnCleared;
    }

    /// <summary>Current interaction slice from the shared UI store.</summary>
    public InteractionUiState State => _store.State.Interaction;

    /// <summary>Project one request into UI state (also driven by the controller event).</summary>
    public void Receive(InteractionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        _ = _store.Dispatch(new HarborAppMsg.Interaction(new InteractionMsg.Receive(request)));
    }

    /// <summary>Submit one approval reply; emits an effect only for an actionable matching request.</summary>
    public HarborEffect SubmitApproval(ApprovalReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        return _store.Dispatch(new HarborAppMsg.Interaction(new InteractionMsg.SubmitApproval(reply)));
    }

    /// <summary>Submit one question reply; emits an effect only for an actionable matching request.</summary>
    public HarborEffect SubmitQuestion(QuestionReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        return _store.Dispatch(new HarborAppMsg.Interaction(new InteractionMsg.SubmitQuestion(reply)));
    }

    /// <summary>Forget projected interactions for a closed session.</summary>
    public void ClearSession(string sessionId)
    {
        if (string.IsNullOrEmpty(sessionId))
        {
            return;
        }

        _ = _store.Dispatch(new HarborAppMsg.Interaction(new InteractionMsg.ClearSession(sessionId)));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _interactions.Requested -= OnRequested;
        _interactions.Cleared -= OnCleared;
    }

    private void OnRequested(InteractionRequest request) => Receive(request);

    private void OnCleared(string sessionId) => ClearSession(sessionId);
}
