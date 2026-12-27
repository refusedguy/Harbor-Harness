using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Interaction;
using Harbor.Abstractions.Permissions;
using Harbor.Application.Interaction;
using Harbor.Application.Permissions;
using Harbor.Ipc.Protocol;
using Microsoft.Extensions.Logging;

namespace Harbor.Ipc.Operations;

/// <summary>
///     Daemon-side broker for human interactions (approvals and user
///     questions). Approvals and questions become pending interactions with a
///     unique request id, the active session id and the owning client id; the
///     owner receives a single <see cref="HarborEvent.InteractionRequested" />
///     and replies through <see cref="RespondApprovalRequest" /> /
///     <see cref="RespondQuestionRequest" />.
/// </summary>
/// <remarks>
///     <para>
///         Every identity check fails closed: a reply must match the exact
///         session, interaction id, invocation id (approvals), generation
///         (approvals) and owning client id. A mismatched or foreign reply is
///         rejected as stale and never mutates the pending interaction.
///     </para>
///     <para>
///         Timeout, cancellation, owner disconnect and broker shutdown resolve
///         every pending interaction exactly once with the fail-closed outcome:
///         approvals deny, questions return <see cref="UserQuestionStatus.Unavailable" />.
///         Disconnect fails closed instead of handing the pending interaction to
///         another client; a reconnecting client can answer future interactions
///         for the sessions it acquires.
///     </para>
/// </remarks>
public sealed class InteractionBroker
{
    /// <summary>The local in-process owner id used when no lease resolver is attached.</summary>
    public const string LocalOwnerId = "local";

    /// <summary>Default wait window for approvals and questions without an explicit window.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(120);

    /// <summary>Longest wait window an interaction may hold a run.</summary>
    public static readonly TimeSpan MaxTimeout = TimeSpan.FromMinutes(10);

    private const int MaxTombstones = 1024;

    /// <summary>Publisher callback for one owner-addressed interaction request.</summary>
    /// <param name="requested">The interaction request event.</param>
    /// <param name="ownerClientId">The client that owns the session.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>True when the event reached the owner.</returns>
    public delegate ValueTask<bool> InteractionPublisher(
        HarborEvent.InteractionRequested requested,
        string ownerClientId,
        CancellationToken ct);

    private readonly IAgent _agent;
    private readonly TimeSpan _defaultTimeout;
    private readonly ILogger<InteractionBroker> _logger;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, PendingInteraction> _pending = new(StringComparer.Ordinal);
    private readonly List<PublisherRegistration> _publishers = [];
    private readonly Dictionary<string, Tombstone> _tombstones = new(StringComparer.Ordinal);
    private readonly Queue<string> _tombstoneOrder = new();
    private Func<string, string?>? _ownerResolver;

    /// <summary>
    ///     Construct the broker over the single-flight agent whose active
    ///     session scopes approval and question requests.
    /// </summary>
    /// <param name="agent">The agent whose active session scopes interactions.</param>
    /// <param name="logger">Logger (payload content is never logged).</param>
    /// <param name="defaultTimeout">Optional default wait window; clamped to the max.</param>
    public InteractionBroker(
        IAgent agent,
        ILogger<InteractionBroker> logger,
        TimeSpan? defaultTimeout = null)
    {
        _agent = agent ?? throw new ArgumentNullException(nameof(agent));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        TimeSpan configured = defaultTimeout is { } value && value > TimeSpan.Zero
            ? value
            : DefaultTimeout;
        _defaultTimeout = configured > MaxTimeout ? MaxTimeout : configured;
    }

    /// <summary>Number of live pending interactions.</summary>
    public int PendingCount
    {
        get
        {
            lock (_lock)
            {
                return _pending.Count;
            }
        }
    }

    /// <summary>
    ///     Register this broker as the fallback asker/presenter on the
    ///     permission and question services. A primary asker/presenter already
    ///     attached by a local interactive UI keeps priority.
    /// </summary>
    public void AttachTo(PermissionService permissions, UserQuestionService questions)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        ArgumentNullException.ThrowIfNull(questions);
        permissions.AttachFallbackAsker(AskApprovalAsync);
        questions.AttachFallbackPresenter(AskQuestionAsync);
    }

    /// <summary>
    ///     Attach the session-owner resolver. While attached, an interaction
    ///     for an unleased session fails closed instead of broadcasting.
    ///     Without one the broker uses <see cref="LocalOwnerId" />.
    /// </summary>
    public IDisposable AttachOwnerResolver(Func<string, string?> resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        Func<string, string?>? previous;
        lock (_lock)
        {
            previous = _ownerResolver;
            _ownerResolver = resolver;
        }

        return new ActionDisposable(() =>
        {
            lock (_lock)
            {
                if (ReferenceEquals(_ownerResolver, resolver))
                {
                    _ownerResolver = previous;
                }
            }
        });
    }

    /// <summary>
    ///     Subscribe a transport to owner-addressed interaction requests. The
    ///     callback returns true only when the event reached the owner.
    /// </summary>
    public IDisposable Subscribe(InteractionPublisher publisher)
    {
        ArgumentNullException.ThrowIfNull(publisher);
        var registration = new PublisherRegistration(publisher);
        lock (_lock)
        {
            _publishers.Add(registration);
        }

        return new ActionDisposable(() =>
        {
            lock (_lock)
            {
                _publishers.Remove(registration);
            }
        });
    }

    /// <summary>Ask the session owner to approve or deny one permission request.</summary>
    public async Task<PermissionResponse> AskApprovalAsync(PermissionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (ct.IsCancellationRequested)
        {
            InteractionBrokerLog.FailedClosed(_logger, nameof(InteractionRequestKind.Approval), "cancelled");
            return Deny();
        }

        string? sessionId = ResolveSessionId();
        if (sessionId is null)
        {
            InteractionBrokerLog.FailedClosed(_logger, nameof(InteractionRequestKind.Approval), "no active session");
            return Deny();
        }

        string? owner = ResolveOwner(sessionId);
        if (owner is null)
        {
            InteractionBrokerLog.FailedClosed(_logger, nameof(InteractionRequestKind.Approval), "no session owner");
            return Deny();
        }

        string requestId = NewRequestId("apr");
        string invocationId = Normalize(request.InvocationId);
        var identity = new InteractionIdentity(
            sessionId,
            requestId,
            invocationId,
            request.Generation,
            owner,
            InteractionRequestKind.Approval);
        var pending = new PendingInteraction(identity);
        InteractionRequest payload = InteractionRequest.ForApproval(
            sessionId,
            requestId,
            request.Permission,
            request.Pattern,
            ArgsJson(request.Args),
            request.AlwaysOptions,
            request.InvocationId,
            request.Generation);
        var requested = new HarborEvent.InteractionRequested(payload);

        PendingResolution resolution = await RequestAsync(pending, requested, _defaultTimeout, ct).ConfigureAwait(false);
        return resolution.Approval ?? Deny();
    }

    /// <summary>Ask the session owner one question batch.</summary>
    public async Task<UserQuestionOutcome> AskQuestionAsync(UserQuestionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (ct.IsCancellationRequested)
        {
            InteractionBrokerLog.FailedClosed(_logger, nameof(InteractionRequestKind.Question), "cancelled");
            return UserQuestionOutcome.Unavailable("The interaction was cancelled before a reply arrived.");
        }

        string? sessionId = ResolveSessionId();
        if (sessionId is null)
        {
            InteractionBrokerLog.FailedClosed(_logger, nameof(InteractionRequestKind.Question), "no active session");
            return UserQuestionOutcome.Unavailable("No active session can ask the user a question.");
        }

        string? owner = ResolveOwner(sessionId);
        if (owner is null)
        {
            InteractionBrokerLog.FailedClosed(_logger, nameof(InteractionRequestKind.Question), "no session owner");
            return UserQuestionOutcome.Unavailable("The session has no owner to answer the question.");
        }

        string requestId = NewRequestId("q");
        var identity = new InteractionIdentity(
            sessionId,
            requestId,
            null,
            1,
            owner,
            InteractionRequestKind.Question);
        var pending = new PendingInteraction(identity);
        InteractionQuestion[] questions = new InteractionQuestion[request.Questions.Count];
        for (int i = 0; i < request.Questions.Count; i++)
        {
            UserQuestion question = request.Questions[i];
            IReadOnlyList<InteractionQuestionOption>? options = question.Options is null
                ? null
                : question.Options.Select(static option => new InteractionQuestionOption(option.Label, option.Description)).ToArray();
            questions[i] = new InteractionQuestion(
                question.Id,
                question.Question,
                question.Header,
                options,
                question.MultiSelect);
        }

        InteractionRequest payload = InteractionRequest.ForQuestion(sessionId, requestId, questions, request.Timeout);
        var requested = new HarborEvent.InteractionRequested(payload);
        TimeSpan timeout = EffectiveTimeout(request.Timeout);

        PendingResolution resolution = await RequestAsync(pending, requested, timeout, ct).ConfigureAwait(false);
        return resolution.Question ?? UserQuestionOutcome.Unavailable(
            resolution.FailureReason ?? "The question was not answered.");
    }

    /// <summary>Validate and commit an approval reply from one client.</summary>
    public Task<Result<InteractionReplyResult>> ReplyApprovalAsync(
        ApprovalReply reply,
        string? clientId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(reply);
        ct.ThrowIfCancellationRequested();
        string owner = clientId ?? string.Empty;

        TaskCompletionSource<PendingResolution>? completion = null;
        PendingResolution? resolution = null;
        InteractionReplyResult outcome;
        lock (_lock)
        {
            if (_pending.TryGetValue(reply.ApprovalId, out PendingInteraction? pending))
            {
                if (!pending.Identity.MatchesApproval(reply, owner))
                {
                    return Task.FromResult(Result.Success(Stale("Reply identity does not match the live interaction.")));
                }

                _pending.Remove(reply.ApprovalId);
                AddTombstoneUnsafe(
                    pending.Identity,
                    InteractionReplyOutcomes.AlreadyDecided,
                    "The interaction was already decided.");
                resolution = new PendingResolution(
                    new PermissionResponse(
                        reply.Approved ? PermissionAction.Allow : PermissionAction.Deny,
                        reply.Approved && reply.PersistDecision),
                    null,
                    null);
                completion = pending.Completion;
                outcome = new InteractionReplyResult(InteractionReplyOutcomes.Accepted);
            }
            else if (_tombstones.TryGetValue(reply.ApprovalId, out Tombstone? tombstone))
            {
                if (!tombstone.Identity.MatchesApproval(reply, owner))
                {
                    return Task.FromResult(Result.Success(Stale("Reply identity does not match the interaction.")));
                }

                outcome = new InteractionReplyResult(tombstone.Outcome, tombstone.Message);
            }
            else
            {
                return Task.FromResult(Result.Success(Stale("The interaction is unknown or no longer live.")));
            }
        }

        completion?.TrySetResult(resolution!);
        return Task.FromResult(Result.Success(outcome));
    }

    /// <summary>Validate and commit a question reply from one client.</summary>
    public Task<Result<InteractionReplyResult>> ReplyQuestionAsync(
        QuestionReply reply,
        string? clientId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(reply);
        ct.ThrowIfCancellationRequested();
        string owner = clientId ?? string.Empty;

        TaskCompletionSource<PendingResolution>? completion = null;
        PendingResolution? resolution = null;
        InteractionReplyResult outcome;
        lock (_lock)
        {
            if (_pending.TryGetValue(reply.RequestId, out PendingInteraction? pending))
            {
                if (!pending.Identity.MatchesQuestion(reply, owner))
                {
                    return Task.FromResult(Result.Success(Stale("Reply identity does not match the live interaction.")));
                }

                _pending.Remove(reply.RequestId);
                AddTombstoneUnsafe(
                    pending.Identity,
                    InteractionReplyOutcomes.AlreadyDecided,
                    "The interaction was already decided.");
                resolution = new PendingResolution(null, ToQuestionOutcome(reply), null);
                completion = pending.Completion;
                outcome = new InteractionReplyResult(InteractionReplyOutcomes.Accepted);
            }
            else if (_tombstones.TryGetValue(reply.RequestId, out Tombstone? tombstone))
            {
                if (!tombstone.Identity.MatchesQuestion(reply, owner))
                {
                    return Task.FromResult(Result.Success(Stale("Reply identity does not match the interaction.")));
                }

                outcome = new InteractionReplyResult(tombstone.Outcome, tombstone.Message);
            }
            else
            {
                return Task.FromResult(Result.Success(Stale("The interaction is unknown or no longer live.")));
            }
        }

        completion?.TrySetResult(resolution!);
        return Task.FromResult(Result.Success(outcome));
    }

    /// <summary>
    ///     Fail closed every pending interaction owned by a disconnected client.
    ///     Called by the server connection teardown and by the in-process
    ///     client when it is disposed.
    /// </summary>
    public void FailInteractionsForOwner(string? clientId)
    {
        if (string.IsNullOrWhiteSpace(clientId))
        {
            return;
        }

        List<PendingInteraction> doomed;
        lock (_lock)
        {
            doomed = _pending.Values
                .Where(pending => string.Equals(pending.Identity.OwnerClientId, clientId, StringComparison.Ordinal))
                .ToList();
        }

        foreach (PendingInteraction pending in doomed)
        {
            FailPending(pending.RequestId, clientId, "The session owner disconnected.");
        }
    }

    /// <summary>Fail closed every pending interaction (broker/server shutdown).</summary>
    public void FailAllInteractions()
    {
        List<PendingInteraction> doomed;
        lock (_lock)
        {
            doomed = _pending.Values.ToList();
        }

        foreach (PendingInteraction pending in doomed)
        {
            FailPending(pending.RequestId, pending.Identity.OwnerClientId, "The interaction channel shut down.");
        }
    }

    private async Task<PendingResolution> RequestAsync(
        PendingInteraction pending,
        HarborEvent.InteractionRequested requested,
        TimeSpan timeout,
        CancellationToken ct)
    {
        lock (_lock)
        {
            _pending[pending.RequestId] = pending;
        }

        bool delivered = await PublishAsync(requested, pending.Identity.OwnerClientId, ct).ConfigureAwait(false);
        if (!delivered)
        {
            FailPending(pending.RequestId, pending.Identity.OwnerClientId, "No interaction channel is connected for the session owner.");
            return await pending.Completion.Task.ConfigureAwait(false);
        }

        CancellationToken agentAbort = _agent.AbortToken;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, agentAbort);
        Task delay = Task.Delay(timeout, linked.Token);
        Task first = await Task.WhenAny(pending.Completion.Task, delay).ConfigureAwait(false);
        if (ReferenceEquals(first, pending.Completion.Task))
        {
            return await pending.Completion.Task.ConfigureAwait(false);
        }

        string reason = ct.IsCancellationRequested || agentAbort.IsCancellationRequested
            ? "The interaction was cancelled before a reply arrived."
            : "The interaction timed out with no reply.";
        FailPending(pending.RequestId, pending.Identity.OwnerClientId, reason);
        return await pending.Completion.Task.ConfigureAwait(false);
    }

    private async ValueTask<bool> PublishAsync(
        HarborEvent.InteractionRequested requested,
        string ownerClientId,
        CancellationToken ct)
    {
        PublisherRegistration[] snapshot;
        lock (_lock)
        {
            snapshot = [.. _publishers];
        }

        bool delivered = false;
        for (int i = 0; i < snapshot.Length; i++)
        {
            try
            {
                if (await snapshot[i].Publisher(requested, ownerClientId, ct).ConfigureAwait(false))
                {
                    delivered = true;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception ex)
            {
                InteractionBrokerLog.PublishFailed(_logger, requested.Request.Kind.ToString(), ex.GetType().Name);
            }
        }

        return delivered;
    }

    private void FailPending(string requestId, string? ownerClientId, string reason)
    {
        TaskCompletionSource<PendingResolution>? completion;
        lock (_lock)
        {
            if (!_pending.TryGetValue(requestId, out PendingInteraction? pending))
            {
                return;
            }

            if (ownerClientId is not null
                && !string.Equals(pending.Identity.OwnerClientId, ownerClientId, StringComparison.Ordinal))
            {
                return;
            }

            _pending.Remove(requestId);
            AddTombstoneUnsafe(pending.Identity, InteractionReplyOutcomes.AlreadyCancelled, reason);
            completion = pending.Completion;
        }

        completion.TrySetResult(new PendingResolution(null, null, reason));
    }

    private void AddTombstoneUnsafe(InteractionIdentity identity, string outcome, string? message)
    {
        _tombstones[identity.RequestId] = new Tombstone(identity, outcome, message);
        _tombstoneOrder.Enqueue(identity.RequestId);
        while (_tombstoneOrder.Count > MaxTombstones)
        {
            string doomed = _tombstoneOrder.Dequeue();
            if (!_tombstoneOrder.Contains(doomed))
            {
                _tombstones.Remove(doomed);
            }
        }
    }

    private string? ResolveSessionId()
    {
        Maybe<AgentState> state = _agent.State;
        if (!state.HasValue || string.IsNullOrWhiteSpace(state.Value.SessionId))
        {
            return null;
        }

        return state.Value.SessionId;
    }

    private string? ResolveOwner(string sessionId)
    {
        Func<string, string?>? resolver;
        lock (_lock)
        {
            resolver = _ownerResolver;
        }

        if (resolver is null)
        {
            return LocalOwnerId;
        }

        string? owner = resolver(sessionId);
        return string.IsNullOrWhiteSpace(owner) ? null : owner;
    }

    private static TimeSpan EffectiveTimeout(TimeSpan? requested)
    {
        if (requested is not { } value || value <= TimeSpan.Zero)
        {
            return DefaultTimeout;
        }

        return value > MaxTimeout ? MaxTimeout : value;
    }

    private static string NewRequestId(string prefix) => $"{prefix}-{Guid.NewGuid():N}";

    private static string Normalize(string? value) => value ?? string.Empty;

    private static string ArgsJson(System.Text.Json.JsonElement args) =>
        args.ValueKind is System.Text.Json.JsonValueKind.Undefined or System.Text.Json.JsonValueKind.Null
            ? "{}"
            : args.GetRawText();

    private static PermissionResponse Deny() => new(PermissionAction.Deny, false);

    private static InteractionReplyResult Stale(string message) =>
        new(InteractionReplyOutcomes.Stale, message);

    private static UserQuestionOutcome ToQuestionOutcome(QuestionReply reply)
    {
        if (reply.Aborted)
        {
            return UserQuestionOutcome.Aborted("The user dismissed the question without answering it.");
        }

        var answers = new List<UserQuestionAnswer>(reply.Answers.Count);
        for (int i = 0; i < reply.Answers.Count; i++)
        {
            QuestionReplyAnswer answer = reply.Answers[i];
            answers.Add(new UserQuestionAnswer(answer.Id, answer.Selected, answer.Custom));
        }

        return UserQuestionOutcome.Answered(answers);
    }

    private sealed record InteractionIdentity(
        string SessionId,
        string RequestId,
        string? InvocationId,
        int Generation,
        string OwnerClientId,
        InteractionRequestKind Kind)
    {
        public bool MatchesApproval(ApprovalReply reply, string clientId) =>
            Kind == InteractionRequestKind.Approval
            && string.Equals(SessionId, reply.SessionId, StringComparison.Ordinal)
            && string.Equals(RequestId, reply.ApprovalId, StringComparison.Ordinal)
            && string.Equals(InvocationId, Normalize(reply.InvocationId), StringComparison.Ordinal)
            && Generation == reply.Generation
            && string.Equals(OwnerClientId, clientId, StringComparison.Ordinal);

        public bool MatchesQuestion(QuestionReply reply, string clientId) =>
            Kind == InteractionRequestKind.Question
            && string.Equals(SessionId, reply.SessionId, StringComparison.Ordinal)
            && string.Equals(RequestId, reply.RequestId, StringComparison.Ordinal)
            && string.Equals(OwnerClientId, clientId, StringComparison.Ordinal);
    }

    private sealed class PendingInteraction(InteractionIdentity identity)
    {
        public InteractionIdentity Identity { get; } = identity;

        public string RequestId => Identity.RequestId;

        public TaskCompletionSource<PendingResolution> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed record PendingResolution(
        PermissionResponse? Approval,
        UserQuestionOutcome? Question,
        string? FailureReason);

    private sealed record Tombstone(InteractionIdentity Identity, string Outcome, string? Message);

    private sealed record PublisherRegistration(InteractionPublisher Publisher);

    private sealed class ActionDisposable(Action dispose) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                dispose();
            }
        }
    }
}

/// <summary>Safe logger delegates for <see cref="InteractionBroker" /> (no payload content).</summary>
internal static partial class InteractionBrokerLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Interaction {Kind} failed closed: {Reason}")]
    public static partial void FailedClosed(ILogger logger, string kind, string reason);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Interaction {Kind} request publisher failed with {ExceptionType}; treating as undelivered")]
    public static partial void PublishFailed(ILogger logger, string kind, string exceptionType);
}
