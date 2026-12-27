using System.Collections.Immutable;
using Harbor.Ipc;

namespace Harbor.Ui.App.State;

/// <summary>Client-side lifecycle phase of one remote interaction request.</summary>
public enum InteractionUiPhase : byte
{
    Pending = 0,
    Submitting,
    Responded,
    Failed,
    Stale,
}

/// <summary>
///     Masked presentation state of one remote approval request. Raw tool args
///     (<c>ArgsJson</c>) never enter UI state; only rule/permission identity and
///     the 4-tuple needed to answer are kept.
/// </summary>
public sealed record InteractionApprovalEntry
{
    public string SessionId { get; init; } = string.Empty;

    public string RequestId { get; init; } = string.Empty;

    public string Permission { get; init; } = string.Empty;

    public string Pattern { get; init; } = string.Empty;

    public string InvocationId { get; init; } = string.Empty;

    public int Generation { get; init; } = 1;

    public ImmutableArray<string> AlwaysOptions { get; init; } = ImmutableArray<string>.Empty;

    public InteractionUiPhase Phase { get; init; } = InteractionUiPhase.Pending;

    public string Outcome { get; init; } = string.Empty;

    public string Error { get; init; } = string.Empty;

    public bool IsActionable => Phase is InteractionUiPhase.Pending or InteractionUiPhase.Submitting or InteractionUiPhase.Failed;
}

/// <summary>One option of a remote interaction question.</summary>
public sealed record InteractionQuestionOptionState(string Label, string? Description);

/// <summary>One question in a remote interaction batch.</summary>
public sealed record InteractionQuestionEntry(
    string Id,
    string Question,
    string? Header,
    ImmutableArray<InteractionQuestionOptionState> Options,
    bool MultiSelect);

/// <summary>Presentation state of one remote user-question batch.</summary>
public sealed record InteractionQuestionRequest
{
    public string SessionId { get; init; } = string.Empty;

    public string RequestId { get; init; } = string.Empty;

    public ImmutableArray<InteractionQuestionEntry> Questions { get; init; } = ImmutableArray<InteractionQuestionEntry>.Empty;

    public long? TimeoutMs { get; init; }

    public InteractionUiPhase Phase { get; init; } = InteractionUiPhase.Pending;

    public string Outcome { get; init; } = string.Empty;

    public string Error { get; init; } = string.Empty;

    public bool IsActionable => Phase is InteractionUiPhase.Pending or InteractionUiPhase.Submitting or InteractionUiPhase.Failed;
}

/// <summary>
///     Renderer-neutral UI slice for remote interaction requests delivered by
///     <see cref="Harbor.Ui.App.Client.InteractionController" />. Tracks
///     pending/submitting/responded/failed/stale phases and session owner
///     targeting; submit messages emit reply effects.
/// </summary>
public sealed record InteractionUiState
{
    public static readonly InteractionUiState Empty = new();

    public ImmutableArray<InteractionApprovalEntry> Approvals { get; init; } = ImmutableArray<InteractionApprovalEntry>.Empty;

    public ImmutableArray<InteractionQuestionRequest> Questions { get; init; } = ImmutableArray<InteractionQuestionRequest>.Empty;

    public IEnumerable<InteractionApprovalEntry> PendingApprovalsForSession(string sessionId) =>
        Approvals.Where(entry =>
            string.Equals(entry.SessionId, sessionId, StringComparison.Ordinal)
            && entry.IsActionable);

    public IEnumerable<InteractionQuestionRequest> PendingQuestionsForSession(string sessionId) =>
        Questions.Where(entry =>
            string.Equals(entry.SessionId, sessionId, StringComparison.Ordinal)
            && entry.IsActionable);

    public InteractionUiState Receive(InteractionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrEmpty(request.SessionId) || string.IsNullOrEmpty(request.RequestId))
        {
            return this;
        }

        return request.Kind == InteractionRequestKind.Approval
            ? ReceiveApproval(request)
            : ReceiveQuestion(request);
    }

    private InteractionUiState ReceiveApproval(InteractionRequest request)
    {
        var builder = Approvals.ToBuilder();
        InteractionApprovalEntry entry = new()
        {
            SessionId = request.SessionId,
            RequestId = request.RequestId,
            Permission = request.Permission ?? string.Empty,
            Pattern = request.Pattern ?? string.Empty,
            InvocationId = request.InvocationId ?? string.Empty,
            Generation = request.Generation,
            AlwaysOptions = request.AlwaysOptions is { } options ? ImmutableArray.CreateRange(options) : ImmutableArray<string>.Empty,
            Phase = InteractionUiPhase.Pending,
        };

        for (int i = 0; i < builder.Count; i++)
        {
            InteractionApprovalEntry existing = builder[i];
            if (!SameIdentity(existing.SessionId, existing.RequestId, request.SessionId, request.RequestId))
            {
                continue;
            }

            // A replayed/stale request must not reopen a decided/submitting entry.
            if (existing.Phase != InteractionUiPhase.Pending || existing.Generation != request.Generation
                || !string.Equals(existing.InvocationId, entry.InvocationId, StringComparison.Ordinal))
            {
                return this;
            }

            builder[i] = entry;
            return this with { Approvals = builder.ToImmutable() };
        }

        builder.Add(entry);
        return this with { Approvals = builder.ToImmutable() };
    }

    private InteractionUiState ReceiveQuestion(InteractionRequest request)
    {
        var builder = Questions.ToBuilder();
        var questions = ImmutableArray.CreateBuilder<InteractionQuestionEntry>(request.Questions?.Count ?? 0);
        if (request.Questions is { } source)
        {
            for (int i = 0; i < source.Count; i++)
            {
                InteractionQuestion q = source[i];
                var options = ImmutableArray.CreateBuilder<InteractionQuestionOptionState>(q.Options?.Count ?? 0);
                if (q.Options is { } rawOptions)
                {
                    for (int j = 0; j < rawOptions.Count; j++)
                    {
                        InteractionQuestionOption opt = rawOptions[j];
                        options.Add(new InteractionQuestionOptionState(opt.Label, opt.Description));
                    }
                }

                questions.Add(new InteractionQuestionEntry(q.Id, q.Question, q.Header, options.ToImmutable(), q.MultiSelect));
            }
        }

        InteractionQuestionRequest entry = new()
        {
            SessionId = request.SessionId,
            RequestId = request.RequestId,
            Questions = questions.ToImmutable(),
            TimeoutMs = request.TimeoutMs,
            Phase = InteractionUiPhase.Pending,
        };

        for (int i = 0; i < builder.Count; i++)
        {
            InteractionQuestionRequest existing = builder[i];
            if (!SameIdentity(existing.SessionId, existing.RequestId, request.SessionId, request.RequestId))
            {
                continue;
            }

            if (existing.Phase != InteractionUiPhase.Pending)
            {
                return this;
            }

            builder[i] = entry;
            return this with { Questions = builder.ToImmutable() };
        }

        builder.Add(entry);
        return this with { Questions = builder.ToImmutable() };
    }

    public InteractionUiState BeginApprovalReply(ApprovalReply reply, out bool accepted)
    {
        ArgumentNullException.ThrowIfNull(reply);
        accepted = false;
        var builder = Approvals.ToBuilder();
        for (int i = 0; i < builder.Count; i++)
        {
            InteractionApprovalEntry existing = builder[i];
            if (!SameIdentity(existing.SessionId, existing.RequestId, reply.SessionId, reply.ApprovalId))
            {
                continue;
            }

            if (existing.Phase is not (InteractionUiPhase.Pending or InteractionUiPhase.Failed))
            {
                return this;
            }

            if (!string.Equals(existing.InvocationId, reply.InvocationId, StringComparison.Ordinal)
                || existing.Generation != reply.Generation)
            {
                return this;
            }

            builder[i] = existing with { Phase = InteractionUiPhase.Submitting, Error = string.Empty };
            accepted = true;
            return this with { Approvals = builder.ToImmutable() };
        }

        return this;
    }

    public InteractionUiState CompleteApproval(string sessionId, string requestId, bool success, string? outcome, string? error)
    {
        var builder = Approvals.ToBuilder();
        for (int i = 0; i < builder.Count; i++)
        {
            InteractionApprovalEntry existing = builder[i];
            if (!SameIdentity(existing.SessionId, existing.RequestId, sessionId, requestId)
                || existing.Phase != InteractionUiPhase.Submitting)
            {
                continue;
            }

            string result = outcome ?? string.Empty;
            InteractionUiPhase phase = success
                ? (string.Equals(result, InteractionReplyOutcomes.Accepted, StringComparison.Ordinal)
                    ? InteractionUiPhase.Responded
                    : InteractionUiPhase.Stale)
                : InteractionUiPhase.Failed;
            builder[i] = existing with
            {
                Phase = phase,
                Outcome = result,
                Error = success ? string.Empty : (error ?? "interaction reply failed"),
            };
            return this with { Approvals = builder.ToImmutable() };
        }

        return this;
    }

    public InteractionUiState BeginQuestionReply(QuestionReply reply, out bool accepted)
    {
        ArgumentNullException.ThrowIfNull(reply);
        accepted = false;
        var builder = Questions.ToBuilder();
        for (int i = 0; i < builder.Count; i++)
        {
            InteractionQuestionRequest existing = builder[i];
            if (!SameIdentity(existing.SessionId, existing.RequestId, reply.SessionId, reply.RequestId))
            {
                continue;
            }

            if (existing.Phase is not (InteractionUiPhase.Pending or InteractionUiPhase.Failed))
            {
                return this;
            }

            builder[i] = existing with { Phase = InteractionUiPhase.Submitting, Error = string.Empty };
            accepted = true;
            return this with { Questions = builder.ToImmutable() };
        }

        return this;
    }

    public InteractionUiState CompleteQuestion(string sessionId, string requestId, bool success, string? outcome, string? error)
    {
        var builder = Questions.ToBuilder();
        for (int i = 0; i < builder.Count; i++)
        {
            InteractionQuestionRequest existing = builder[i];
            if (!SameIdentity(existing.SessionId, existing.RequestId, sessionId, requestId)
                || existing.Phase != InteractionUiPhase.Submitting)
            {
                continue;
            }

            string result = outcome ?? string.Empty;
            InteractionUiPhase phase = success
                ? (string.Equals(result, InteractionReplyOutcomes.Accepted, StringComparison.Ordinal)
                    ? InteractionUiPhase.Responded
                    : InteractionUiPhase.Stale)
                : InteractionUiPhase.Failed;
            builder[i] = existing with
            {
                Phase = phase,
                Outcome = result,
                Error = success ? string.Empty : (error ?? "interaction reply failed"),
            };
            return this with { Questions = builder.ToImmutable() };
        }

        return this;
    }

    public InteractionUiState ClearSession(string sessionId)
    {
        if (string.IsNullOrEmpty(sessionId))
        {
            return this;
        }

        bool changed = false;
        var approvals = ImmutableArray.CreateBuilder<InteractionApprovalEntry>();
        foreach (InteractionApprovalEntry entry in Approvals)
        {
            if (string.Equals(entry.SessionId, sessionId, StringComparison.Ordinal))
            {
                changed = true;
                continue;
            }

            approvals.Add(entry);
        }

        var questions = ImmutableArray.CreateBuilder<InteractionQuestionRequest>();
        foreach (InteractionQuestionRequest entry in Questions)
        {
            if (string.Equals(entry.SessionId, sessionId, StringComparison.Ordinal))
            {
                changed = true;
                continue;
            }

            questions.Add(entry);
        }

        return changed ? this with { Approvals = approvals.ToImmutable(), Questions = questions.ToImmutable() } : this;
    }

    private static bool SameIdentity(string leftSession, string leftRequest, string rightSession, string rightRequest) =>
        string.Equals(leftSession, rightSession, StringComparison.Ordinal)
        && string.Equals(leftRequest, rightRequest, StringComparison.Ordinal);
}

/// <summary>Renderer-neutral message union folded by <see cref="InteractionReducer" />.</summary>
public abstract record InteractionMsg
{
    public sealed record Receive(InteractionRequest Request) : InteractionMsg;

    public sealed record SubmitApproval(ApprovalReply Reply) : InteractionMsg;

    public sealed record CompleteApproval(string SessionId, string RequestId, bool Success, string? Outcome, string? Error) : InteractionMsg;

    public sealed record SubmitQuestion(QuestionReply Reply) : InteractionMsg;

    public sealed record CompleteQuestion(string SessionId, string RequestId, bool Success, string? Outcome, string? Error) : InteractionMsg;

    public sealed record ClearSession(string SessionId) : InteractionMsg;
}

/// <summary>Pure fold for <see cref="InteractionUiState" /> plus reply effects.</summary>
public static class InteractionReducer
{
    public static InteractionUiState Reduce(InteractionUiState state, InteractionMsg msg, out HarborEffect effect)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(msg);
        effect = HarborEffect.NoneInstance;

        switch (msg)
        {
            case InteractionMsg.Receive receive:
                return state.Receive(receive.Request);
            case InteractionMsg.SubmitApproval submit:
                InteractionUiState next = state.BeginApprovalReply(submit.Reply, out bool accepted);
                if (accepted)
                {
                    effect = new HarborEffect.RespondApproval(submit.Reply);
                }

                return next;
            case InteractionMsg.CompleteApproval complete:
                return state.CompleteApproval(
                    complete.SessionId, complete.RequestId, complete.Success, complete.Outcome, complete.Error);
            case InteractionMsg.SubmitQuestion submitQuestion:
                InteractionUiState nextQuestion = state.BeginQuestionReply(submitQuestion.Reply, out bool acceptedQuestion);
                if (acceptedQuestion)
                {
                    effect = new HarborEffect.RespondQuestion(submitQuestion.Reply);
                }

                return nextQuestion;
            case InteractionMsg.CompleteQuestion complete:
                return state.CompleteQuestion(
                    complete.SessionId, complete.RequestId, complete.Success, complete.Outcome, complete.Error);
            case InteractionMsg.ClearSession clear:
                return state.ClearSession(clear.SessionId);
            default:
                return state;
        }
    }
}
