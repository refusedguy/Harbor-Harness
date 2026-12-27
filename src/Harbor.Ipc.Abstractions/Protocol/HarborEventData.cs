using MessagePack;
namespace Harbor.Ipc.Protocol;
/// <summary>
///     MessagePack <c>[UnionTag]</c> for <see cref="Harbor.HarborEvent" />. Declared
///     separately so non-.NET clients can mirror just this small tag table
///     instead of the full <c>AgentEvent</c> hierarchy.
/// </summary>
/// <remarks>
///     <para>
///         The integer tags here MUST match the
///         <see cref="Harbor.HarborEventKind" /> enum values exactly.
///     </para>
/// </remarks>
[MessagePackObject]
[UnionTag(typeof(HarborEventAgentStarted), 0)]
[UnionTag(typeof(HarborEventMessageUpdate), 1)]
[UnionTag(typeof(HarborEventMessageEnd), 2)]
[UnionTag(typeof(HarborEventToolStart), 3)]
[UnionTag(typeof(HarborEventToolEnd), 4)]
[UnionTag(typeof(HarborEventTurnStart), 5)]
[UnionTag(typeof(HarborEventTurnEnd), 6)]
[UnionTag(typeof(HarborEventAgentEnded), 7)]
[UnionTag(typeof(HarborEventAgentError), 8)]
[UnionTag(typeof(HarborEventCompactionStarted), 9)]
[UnionTag(typeof(HarborEventCompactionCompleted), 10)]
[UnionTag(typeof(HarborEventSessionStats), 11)]
[UnionTag(typeof(HarborEventToolUpdate), 12)]
[UnionTag(typeof(HarborEventCompactionFailed), 13)]
[UnionTag(typeof(HarborEventInteractionRequested), 14)]
public abstract record HarborEventData;

/// <summary>Wire DTO for <see cref="Harbor.HarborEvent.AgentStarted" />.</summary>
[MessagePackObject]
public sealed record HarborEventAgentStarted(
    [property: Key(0)] string SessionId,
    [property: Key(1)] byte[]? ModelBytes = null,
    [property: Key(2)] int Kind = 0) : HarborEventData;

/// <summary>Wire DTO for <see cref="Harbor.HarborEvent.MessageUpdate" />.</summary>
[MessagePackObject]
public sealed record HarborEventMessageUpdate(
    [property: Key(0)] byte[]? PartialBytes,
    [property: Key(1)] string Delta,
    [property: Key(2)] byte[]? LlmEventBytes = null) : HarborEventData;

/// <summary>Wire DTO for <see cref="Harbor.HarborEvent.MessageEnd" />.</summary>
[MessagePackObject]
public sealed record HarborEventMessageEnd(
    [property: Key(0)] byte[]? FinalBytes) : HarborEventData;

/// <summary>Wire DTO for <see cref="Harbor.HarborEvent.ToolStart" />.</summary>
[MessagePackObject]
public sealed record HarborEventToolStart(
    [property: Key(0)] string ToolCallId,
    [property: Key(1)] string ToolName) : HarborEventData;

/// <summary>Wire DTO for <see cref="Harbor.HarborEvent.ToolEnd" />.</summary>
[MessagePackObject]
public sealed record HarborEventToolEnd(
    [property: Key(0)] string ToolCallId,
    [property: Key(1)] byte[]? ResultBytes) : HarborEventData;

/// <summary>Wire DTO for <see cref="Harbor.HarborEvent.TurnStart" />.</summary>
[MessagePackObject]
public sealed record HarborEventTurnStart(
    [property: Key(0)] int Turn) : HarborEventData;

/// <summary>Wire DTO for <see cref="Harbor.HarborEvent.TurnEnd" />.</summary>
[MessagePackObject]
public sealed record HarborEventTurnEnd(
    [property: Key(0)] int Turn,
    [property: Key(1)] byte[]? AssistantBytes = null,
    [property: Key(2)] byte[]? ToolResultsBytes = null,
    [property: Key(3)] long? DurationTicks = null,
    [property: Key(4)] string? SessionId = null) : HarborEventData;

/// <summary>Wire DTO for <see cref="Harbor.HarborEvent.AgentEnded" />.</summary>
[MessagePackObject]
public sealed record HarborEventAgentEnded(
    [property: Key(0)] string SessionId,
    [property: Key(1)] bool Cancelled = false,
    [property: Key(2)] int? Limit = null) : HarborEventData;

/// <summary>Wire DTO for <see cref="Harbor.HarborEvent.AgentError" />.</summary>
[MessagePackObject]
public sealed record HarborEventAgentError(
    [property: Key(0)] string Message,
    [property: Key(1)] string? Exception = null) : HarborEventData;

/// <summary>Wire DTO for <see cref="Harbor.HarborEvent.CompactionStarted" />.</summary>
[MessagePackObject]
public sealed record HarborEventCompactionStarted(
    [property: Key(0)] string SessionId) : HarborEventData;

/// <summary>Wire DTO for <see cref="Harbor.HarborEvent.CompactionCompleted" />.</summary>
[MessagePackObject]
public sealed record HarborEventCompactionCompleted(
    [property: Key(0)] string SessionId,
    [property: Key(1)] int Pruned,
    [property: Key(2)] int Saved,
    [property: Key(3)] string? Summary = null,
    [property: Key(4)] long? DurationTicks = null) : HarborEventData;

/// <summary>Wire DTO for <see cref="Harbor.HarborEvent.SessionStats" />.</summary>
[MessagePackObject]
public sealed record HarborEventSessionStats(
    [property: Key(0)] string SessionId,
    [property: Key(1)] byte[]? MetadataBytes) : HarborEventData;

/// <summary>Wire DTO for <see cref="Harbor.HarborEvent.ToolUpdate" />.</summary>
[MessagePackObject]
public sealed record HarborEventToolUpdate(
    [property: Key(0)] string ToolCallId,
    [property: Key(1)] string PartialResult,
    [property: Key(2)] int? RetryAttempt = null,
    [property: Key(3)] int? RetryMaxAttempts = null,
    [property: Key(4)] double? RetryBackoffSeconds = null) : HarborEventData;

/// <summary>Wire DTO for <see cref="Harbor.HarborEvent.CompactionFailed" />.</summary>
[MessagePackObject]
public sealed record HarborEventCompactionFailed(
    [property: Key(0)] string SessionId,
    [property: Key(1)] string Error) : HarborEventData;

/// <summary>Wire DTO for <see cref="Harbor.HarborEvent.InteractionRequested" />.</summary>
[MessagePackObject]
public sealed record HarborEventInteractionRequested(
    [property: Key(0)] string SessionId,
    [property: Key(1)] string RequestId,
    [property: Key(2)] int Kind,
    [property: Key(3)] string? Permission = null,
    [property: Key(4)] string? Pattern = null,
    [property: Key(5)] string? ArgsJson = null,
    [property: Key(6)] string[]? AlwaysOptions = null,
    [property: Key(7)] string? InvocationId = null,
    [property: Key(8)] int Generation = 1,
    [property: Key(9)] byte[]? QuestionsBytes = null,
    [property: Key(10)] long? TimeoutMs = null) : HarborEventData;
