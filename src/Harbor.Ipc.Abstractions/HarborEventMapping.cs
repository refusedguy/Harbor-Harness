using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Ipc.Protocol;
namespace Harbor.Ipc;
/// <summary>
///     Helpers for converting between the rich domain <see cref="HarborEvent" />
///     hierarchy and the MessagePack <c>[UnionTag]</c> <see cref="HarborEventData" />
///     wire DTOs.
/// </summary>
/// <remarks>
///     This is the single mapping point. The in-process client builds
///     <see cref="HarborEvent" /> from <c>AgentEvent</c> directly (no wire
///     DTO involved). The IPC server uses <see cref="ToData" /> to project
///     the in-process <see cref="HarborEvent" /> into a wire DTO before
///     serializing; the IPC client uses <see cref="FromData" /> to invert
///     the projection after deserializing.
/// </remarks>
public static class HarborEventMapping
{
    /// <summary>
    ///     Project a domain <see cref="HarborEvent" /> to its wire DTO form.
    /// </summary>
    public static HarborEventData ToData(HarborEvent evt) => evt switch
    {
        HarborEvent.AgentStarted e => new HarborEventAgentStarted(
            e.SessionId,
            e.Model is null ? null : WireCodec.SerializeDomain<ModelInfo>(e.Model!),
            (int)e.KindValue),
        HarborEvent.MessageUpdate e => new HarborEventMessageUpdate(
            WireCodec.SerializeDomain(e.Partial),
            e.Delta ?? string.Empty,
            e.LlmEvent is null ? null : WireCodec.SerializeDomain<LlmEvent>(e.LlmEvent!)),
        HarborEvent.MessageEnd e => new HarborEventMessageEnd(
            WireCodec.SerializeDomain(e.Final)),
        HarborEvent.ToolStart e => new HarborEventToolStart(e.ToolCallId, e.ToolName),
        HarborEvent.ToolEnd e => new HarborEventToolEnd(
            e.ToolCallId,
            WireCodec.SerializeDomain(e.Result)),
        HarborEvent.TurnStart e => new HarborEventTurnStart(e.Turn),
        HarborEvent.TurnEnd e => new HarborEventTurnEnd(
            e.Turn,
            e.Assistant is null ? null : WireCodec.SerializeDomain<AssistantMessage>(e.Assistant!),
            e.ToolResults is null
                ? null
                : WireCodec.SerializeDomain<IReadOnlyList<ToolResultMessage>>(e.ToolResults!),
            e.Duration?.Ticks,
            e.SessionId),
        HarborEvent.AgentEnded e => new HarborEventAgentEnded(
            e.SessionId,
            e.Cancelled,
            e.Limit is null ? null : (int)e.Limit.Value),
        HarborEvent.AgentError e => new HarborEventAgentError(e.Message, e.Exception),
        HarborEvent.CompactionStarted e => new HarborEventCompactionStarted(e.SessionId),
        HarborEvent.CompactionCompleted e => new HarborEventCompactionCompleted(
            e.SessionId,
            e.Pruned,
            e.Saved,
            e.Summary,
            e.Duration?.Ticks),
        HarborEvent.SessionStats e => new HarborEventSessionStats(
            e.SessionId,
            WireCodec.SerializeDomain<SessionMetadata>(e.Metadata)),
        HarborEvent.ToolUpdate e => new HarborEventToolUpdate(
            e.ToolCallId,
            e.PartialResult,
            e.RetryAttempt,
            e.RetryMaxAttempts,
            e.RetryBackoffSeconds),
        HarborEvent.CompactionFailed e => new HarborEventCompactionFailed(e.SessionId, e.Error),
        HarborEvent.InteractionRequested e => new HarborEventInteractionRequested(
            e.Request.SessionId,
            e.Request.RequestId,
            (int)e.Request.Kind,
            e.Request.Permission,
            e.Request.Pattern,
            e.Request.ArgsJson,
            e.Request.AlwaysOptions is null ? null : System.Linq.Enumerable.ToArray(e.Request.AlwaysOptions),
            e.Request.InvocationId,
            e.Request.Generation,
            e.Request.Questions is null
                ? null
                : InteractionQuestionCodec.Serialize(e.Request.Questions),
            e.Request.TimeoutMs),
        _ => throw new ArgumentOutOfRangeException(nameof(evt), $"Unknown HarborEvent kind: {evt.Kind}")
    };

    /// <summary>
    ///     Invert the projection — convert a wire DTO back to a domain
    ///     <see cref="HarborEvent" />.
    /// </summary>
    public static HarborEvent FromData(HarborEventData data) => data switch
    {
        HarborEventAgentStarted e => new HarborEvent.AgentStarted(
            e.SessionId,
            WireCodec.DeserializeDomain<ModelInfo>(e.ModelBytes),
            (SessionKind)e.Kind),
        HarborEventMessageUpdate e => new HarborEvent.MessageUpdate(
            WireCodec.DeserializeDomain<AssistantMessage>(e.PartialBytes)!,
            e.Delta,
            WireCodec.DeserializeDomain<LlmEvent>(e.LlmEventBytes)),
        HarborEventMessageEnd e => new HarborEvent.MessageEnd(
            WireCodec.DeserializeDomain<AssistantMessage>(e.FinalBytes)!),
        HarborEventToolStart e => new HarborEvent.ToolStart(e.ToolCallId, e.ToolName),
        HarborEventToolEnd e => new HarborEvent.ToolEnd(
            e.ToolCallId,
            WireCodec.DeserializeDomain<ToolResult>(e.ResultBytes)!),
        HarborEventTurnStart e => new HarborEvent.TurnStart(e.Turn),
        HarborEventTurnEnd e => new HarborEvent.TurnEnd(
            e.Turn,
            WireCodec.DeserializeDomain<AssistantMessage>(e.AssistantBytes),
            WireCodec.DeserializeDomain<IReadOnlyList<ToolResultMessage>>(e.ToolResultsBytes),
            e.DurationTicks.HasValue ? TimeSpan.FromTicks(e.DurationTicks.Value) : null,
            e.SessionId),
        HarborEventAgentEnded e => new HarborEvent.AgentEnded(
            e.SessionId,
            e.Cancelled,
            e.Limit.HasValue ? (RunLimitKind)e.Limit.Value : null),
        HarborEventAgentError e => new HarborEvent.AgentError(e.Message, e.Exception),
        HarborEventCompactionStarted e => new HarborEvent.CompactionStarted(e.SessionId),
        HarborEventCompactionCompleted e => new HarborEvent.CompactionCompleted(
            e.SessionId,
            e.Pruned,
            e.Saved,
            e.Summary,
            e.DurationTicks.HasValue ? TimeSpan.FromTicks(e.DurationTicks.Value) : null),
        HarborEventSessionStats e => new HarborEvent.SessionStats(
            e.SessionId,
            WireCodec.DeserializeDomain<SessionMetadata>(e.MetadataBytes) ?? SessionMetadata.Empty),
        HarborEventToolUpdate e => new HarborEvent.ToolUpdate(
            e.ToolCallId,
            e.PartialResult,
            e.RetryAttempt,
            e.RetryMaxAttempts,
            e.RetryBackoffSeconds),
        HarborEventCompactionFailed e => new HarborEvent.CompactionFailed(e.SessionId, e.Error),
        HarborEventInteractionRequested e => new HarborEvent.InteractionRequested(new InteractionRequest(
            e.SessionId,
            e.RequestId,
            (InteractionRequestKind)e.Kind,
            e.Permission,
            e.Pattern,
            e.ArgsJson,
            e.AlwaysOptions,
            e.InvocationId,
            e.Generation,
            e.QuestionsBytes is null ? null : InteractionQuestionCodec.Deserialize(e.QuestionsBytes),
            e.TimeoutMs)),
        _ => throw new ArgumentOutOfRangeException(nameof(data), $"Unknown HarborEventData type: {data.GetType().Name}")
    };
}
