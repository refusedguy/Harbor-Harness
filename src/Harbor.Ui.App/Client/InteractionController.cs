using CSharpFunctionalExtensions;
using Harbor.Ipc;
using Microsoft.Extensions.Logging;

namespace Harbor.Ui.App.Client;

/// <summary>
///     Client-side interaction role: owns pending approval/question requests
///     delivered through <see cref="HarborEvent.InteractionRequested" /> and
///     forwards replies through <see cref="IHarborInteractionClient" />. Requests
///     are routed by session id so a renderer shows only the active session's
///     prompts.
/// </summary>
public sealed class InteractionController
{
    private readonly IHarborInteractionClient _client;
    private readonly ILogger? _logger;
    private readonly Lock _gate = new();
    private readonly List<InteractionRequest> _pending = [];

    /// <summary>Construct over the interaction role.</summary>
    public InteractionController(IHarborInteractionClient client, ILogger? logger = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _logger = logger;
    }

    /// <summary>Raised when a new interaction request is accepted for a session.</summary>
    public event Action<InteractionRequest>? Requested;

    /// <summary>Raised after all pending interactions of a closed/deleted session are cleared.</summary>
    public event Action<string>? Cleared;

    /// <summary>Snapshot of all pending interaction requests, newest last.</summary>
    public IReadOnlyList<InteractionRequest> PendingInteractions
    {
        get
        {
            lock (_gate)
            {
                return [.. _pending];
            }
        }
    }

    /// <summary>Pending interaction requests belonging to one session.</summary>
    public IReadOnlyList<InteractionRequest> PendingForSession(string sessionId)
    {
        ArgumentException.ThrowIfNullOrEmpty(sessionId);
        lock (_gate)
        {
            return [.. _pending.Where(request =>
                string.Equals(request.SessionId, sessionId, StringComparison.Ordinal))];
        }
    }

    /// <summary>Accept an incoming interaction request and notify listeners.</summary>
    public void Handle(InteractionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrEmpty(request.SessionId) || string.IsNullOrEmpty(request.RequestId))
        {
            return;
        }

        lock (_gate)
        {
            _pending.RemoveAll(existing =>
                string.Equals(existing.SessionId, request.SessionId, StringComparison.Ordinal)
                && string.Equals(existing.RequestId, request.RequestId, StringComparison.Ordinal));
            _pending.Add(request);
        }

        Action<InteractionRequest>? handler = Requested;
        if (handler is null)
        {
            return;
        }

        try
        {
            handler(request);
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                HarborClientHostLog.InteractionPresenterFailed(_logger, ex);
            }
        }
    }

    /// <summary>Answer one pending approval through the interaction role.</summary>
    public async Task<Result<InteractionReplyResult>> RespondApprovalAsync(
        ApprovalReply reply, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(reply);
        Result<InteractionReplyResult> result;
        try
        {
            result = await _client.RespondApprovalAsync(reply, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (_logger is not null)
            {
                HarborClientHostLog.InteractionReplyFailed(_logger, ex);
            }

            return Result.Failure<InteractionReplyResult>(ex.Message);
        }

        if (result.IsSuccess)
        {
            RemovePending(reply.SessionId, reply.ApprovalId);
        }

        return result;
    }

    /// <summary>Answer one pending question batch through the interaction role.</summary>
    public async Task<Result<InteractionReplyResult>> RespondQuestionAsync(
        QuestionReply reply, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(reply);
        Result<InteractionReplyResult> result;
        try
        {
            result = await _client.RespondQuestionAsync(reply, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (_logger is not null)
            {
                HarborClientHostLog.InteractionReplyFailed(_logger, ex);
            }

            return Result.Failure<InteractionReplyResult>(ex.Message);
        }

        if (result.IsSuccess)
        {
            RemovePending(reply.SessionId, reply.RequestId);
        }

        return result;
    }

    /// <summary>Forget pending interactions for a deleted or closed session.</summary>
    public void ClearForSession(string sessionId)
    {
        lock (_gate)
        {
            _pending.RemoveAll(request =>
                string.Equals(request.SessionId, sessionId, StringComparison.Ordinal));
        }

        Action<string>? handler = Cleared;
        if (handler is null)
        {
            return;
        }

        try
        {
            handler(sessionId);
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                HarborClientHostLog.InteractionPresenterFailed(_logger, ex);
            }
        }
    }

    private void RemovePending(string sessionId, string requestId)
    {
        lock (_gate)
        {
            _pending.RemoveAll(request =>
                string.Equals(request.SessionId, sessionId, StringComparison.Ordinal)
                && string.Equals(request.RequestId, requestId, StringComparison.Ordinal));
        }
    }
}
