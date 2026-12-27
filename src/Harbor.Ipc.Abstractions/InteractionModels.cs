using MessagePack;

namespace Harbor.Ipc;

/// <summary>The kind of human interaction carried by <see cref="HarborEvent.InteractionRequested" />.</summary>
public enum InteractionRequestKind
{
    /// <summary>A permission approval prompt.</summary>
    Approval = 0,

    /// <summary>A user-question batch.</summary>
    Question = 1,
}

/// <summary>One answerable option of an interaction question.</summary>
public sealed record InteractionQuestionOption(string Label, string? Description = null);

/// <summary>One question in an interaction question batch.</summary>
public sealed record InteractionQuestion(
    string Id,
    string Question,
    string? Header = null,
    IReadOnlyList<InteractionQuestionOption>? Options = null,
    bool MultiSelect = false);

/// <summary>
///     Interaction request payload delivered in
///     <see cref="HarborEvent.InteractionRequested" />. Approval prompts carry
///     the permission/pattern/<c>ArgsJson</c> and 4-tuple identity fields;
///     question prompts carry the typed question list and optional timeout.
/// </summary>
public sealed record InteractionRequest(
    string SessionId,
    string RequestId,
    InteractionRequestKind Kind,
    string? Permission = null,
    string? Pattern = null,
    string? ArgsJson = null,
    IReadOnlyList<string>? AlwaysOptions = null,
    string? InvocationId = null,
    int Generation = 1,
    IReadOnlyList<InteractionQuestion>? Questions = null,
    long? TimeoutMs = null)
{
    /// <summary>Create an approval request payload.</summary>
    public static InteractionRequest ForApproval(
        string sessionId,
        string approvalId,
        string permission,
        string pattern,
        string argsJson,
        IReadOnlyList<string> alwaysOptions,
        string? invocationId = null,
        int generation = 1) =>
        new(
            sessionId,
            approvalId,
            InteractionRequestKind.Approval,
            permission,
            pattern,
            argsJson,
            alwaysOptions,
            invocationId,
            generation);

    /// <summary>Create a user-question request payload.</summary>
    public static InteractionRequest ForQuestion(
        string sessionId,
        string requestId,
        IReadOnlyList<InteractionQuestion> questions,
        TimeSpan? timeout = null)
    {
        long? timeoutMs = timeout is null
            ? null
            : timeout.Value.Ticks / TimeSpan.TicksPerMillisecond;
        return new(
            sessionId,
            requestId,
            InteractionRequestKind.Question,
            Questions: questions,
            TimeoutMs: timeoutMs);
    }
}

/// <summary>Client reply to a pending approval request (4-tuple identity plus decision).</summary>
public sealed record ApprovalReply(
    string SessionId,
    string ApprovalId,
    string InvocationId,
    int Generation,
    bool Approved,
    bool PersistDecision);

/// <summary>One answer in a <see cref="QuestionReply" />.</summary>
public sealed record QuestionReplyAnswer(
    string Id,
    IReadOnlyList<string> Selected,
    string? Custom = null);

/// <summary>Client reply to a pending user-question request.</summary>
public sealed record QuestionReply(
    string SessionId,
    string RequestId,
    IReadOnlyList<QuestionReplyAnswer> Answers,
    bool Aborted = false);

/// <summary>Outcome codes returned by <see cref="IHarborInteractionClient" /> replies.</summary>
public static class InteractionReplyOutcomes
{
    /// <summary>The reply matched a live interaction and was committed.</summary>
    public const string Accepted = "accepted";

    /// <summary>The interaction was already decided.</summary>
    public const string AlreadyDecided = "already_decided";

    /// <summary>The interaction was already cancelled/aborted.</summary>
    public const string AlreadyCancelled = "already_cancelled";

    /// <summary>The identity did not match a live interaction (stale/stale view/cross-client).</summary>
    public const string Stale = "stale";

    /// <summary>No interaction channel is wired.</summary>
    public const string Unavailable = "unavailable";
}

/// <summary>Result of an approval/question reply.</summary>
[MessagePackObject]
public sealed record InteractionReplyResult(
    [property: Key(0)] string Outcome,
    [property: Key(1)] string? Message = null)
{
    /// <summary>Parameterless ctor for MessagePack deserialization.</summary>
    public InteractionReplyResult() : this(string.Empty, null) { }
}
