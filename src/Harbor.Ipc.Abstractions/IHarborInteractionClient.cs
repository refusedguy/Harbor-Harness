using CSharpFunctionalExtensions;

namespace Harbor.Ipc;

/// <summary>
///     Interaction role: reply to approval and user-question prompts delivered
///     through <see cref="HarborEvent.InteractionRequested" />.
/// </summary>
public interface IHarborInteractionClient
{
    /// <summary>Answer a pending approval request with its 4-tuple identity.</summary>
    Task<Result<InteractionReplyResult>> RespondApprovalAsync(
        ApprovalReply reply,
        CancellationToken ct = default) =>
        HarborClientErrors.UnsupportedAsync<InteractionReplyResult>(nameof(RespondApprovalAsync));

    /// <summary>Answer a pending user-question batch.</summary>
    Task<Result<InteractionReplyResult>> RespondQuestionAsync(
        QuestionReply reply,
        CancellationToken ct = default) =>
        HarborClientErrors.UnsupportedAsync<InteractionReplyResult>(nameof(RespondQuestionAsync));
}
