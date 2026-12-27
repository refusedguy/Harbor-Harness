using System.Collections.Immutable;
using Harbor.Abstractions.Models;
using Harbor.Ui.App.State;

namespace Harbor.Ui.App.Streaming;

/// <summary>Immutable snapshot of one live tool/task card in <see cref="StreamingUiState" />.</summary>
/// <param name="Id">Tool call id.</param>
/// <param name="ToolName">Stable tool name.</param>
/// <param name="ArgsSummary">Short header args summary.</param>
/// <param name="ArgsFull">Expanded args payload, when known.</param>
/// <param name="Status">Lifecycle phase.</param>
/// <param name="IsExpanded">Card expansion flag.</param>
/// <param name="IsTask">True for the <c>task</c> card.</param>
/// <param name="LiveSuffix">Task-card header suffix, when visible.</param>
/// <param name="LiveSuffixIsError">True when the suffix is a retry marker.</param>
/// <param name="Output">Completed result output, empty while running.</param>
/// <param name="IsError">Completed result error flag.</param>
/// <param name="Duration">Completed result duration.</param>
/// <param name="DiffText">Result diff body, when present.</param>
/// <param name="DiffHeader">Non-diff summary lines above the diff.</param>
/// <param name="Task">Task child/tally snapshot for a task card.</param>
public sealed record StreamingToolCardSnapshot(
    string Id,
    string ToolName,
    string ArgsSummary,
    string? ArgsFull,
    ToolCallState Status,
    bool IsExpanded,
    bool IsTask,
    string? LiveSuffix,
    bool LiveSuffixIsError,
    string Output,
    bool IsError,
    TimeSpan Duration,
    string? DiffText,
    string? DiffHeader,
    StreamingTaskSnapshot? Task);

/// <summary>Immutable snapshot of a task card's child-run transcript and tally.</summary>
/// <param name="Transcript">Flushed child transcript lines.</param>
/// <param name="TranscriptLines">Number of transcript lines.</param>
/// <param name="CompletedChildCalls">Child tool calls that finished.</param>
/// <param name="RunningChildCalls">Child tool calls still running.</param>
/// <param name="LastChildTool">Most recent child tool name.</param>
/// <param name="RetryAttempt">Current retry attempt, if retrying.</param>
/// <param name="RetryMax">Current retry budget, if retrying.</param>
/// <param name="TranscriptTruncated">True once the transcript hit its cap.</param>
public sealed record StreamingTaskSnapshot(
    string Transcript,
    int TranscriptLines,
    int CompletedChildCalls,
    int RunningChildCalls,
    string LastChildTool,
    int? RetryAttempt,
    int? RetryMax,
    bool TranscriptTruncated);

/// <summary>Immutable snapshot of one read-only context group.</summary>
/// <param name="Id">Stable group id.</param>
/// <param name="Members">Members in arrival order.</param>
/// <param name="IsExpanded">Group expansion flag.</param>
/// <param name="HeaderText">Painted header text including counts.</param>
public sealed record StreamingReadGroupSnapshot(
    string Id,
    ImmutableArray<ReadGroupMember> Members,
    bool IsExpanded,
    string HeaderText);

/// <summary>Immutable snapshot of one child tool activity on a sub-agent card.</summary>
/// <param name="CallId">Tool call id.</param>
/// <param name="Name">Tool name.</param>
/// <param name="Summary">Short args summary.</param>
/// <param name="IsDone">True once the tool ended.</param>
/// <param name="IsError">True when the tool ended in error.</param>
/// <param name="Duration">Measured duration, when reported.</param>
public sealed record StreamingSubAgentToolSnapshot(
    string CallId,
    string Name,
    string? Summary,
    bool IsDone,
    bool IsError,
    TimeSpan? Duration);

/// <summary>Immutable snapshot of one sub-agent child run.</summary>
/// <param name="SessionId">Child session id.</param>
/// <param name="Role">Agent/role name.</param>
/// <param name="Model">Model id.</param>
/// <param name="StartedAt">Start timestamp from the event stream.</param>
/// <param name="EndedAt">Terminal timestamp, when finished.</param>
/// <param name="Status">Child session status.</param>
/// <param name="InputTokens">Known input tokens.</param>
/// <param name="OutputTokens">Known output tokens.</param>
/// <param name="Cost">Known cost in USD.</param>
/// <param name="CostKnown">False when the core could not price the run.</param>
/// <param name="Tools">Last three child tool activities.</param>
/// <param name="Transcript">Bounded transcript lines.</param>
public sealed record StreamingSubAgentSnapshot(
    string SessionId,
    string Role,
    string Model,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    SessionStatus Status,
    int InputTokens,
    int OutputTokens,
    decimal Cost,
    bool CostKnown,
    ImmutableArray<StreamingSubAgentToolSnapshot> Tools,
    ImmutableArray<string> Transcript);

/// <summary>
///     Renderer-neutral streaming slice (ADR-088 S14): live tool/task cards,
///     read-group coalescing, sub-agent child entries and agent-event adaptation
///     state. Produced by <see cref="StreamingController" /> and folded into
///     <see cref="HarborUiState.Streaming" /> through
///     <see cref="HarborAppMsg.Streaming" />.
/// </summary>
public sealed record StreamingUiState
{
    /// <summary>Empty streaming state (fresh session).</summary>
    public static readonly StreamingUiState Empty = new();

    /// <summary>Known parent session id from the last AgentStart/SessionChanged.</summary>
    public string? ParentSessionId { get; init; }

    /// <summary>True when the current run reported an agent-level error.</summary>
    public bool RunHadError { get; init; }

    /// <summary>True while the tool-retry footer line is showing.</summary>
    public bool ToolRetryShown { get; init; }

    /// <summary>Error-card id sequence counter.</summary>
    public int ErrorCardSeq { get; init; }

    /// <summary>Live tool/task cards in creation order.</summary>
    public ImmutableArray<StreamingToolCardSnapshot> ToolCards { get; init; } = [];

    /// <summary>Read groups in creation order.</summary>
    public ImmutableArray<StreamingReadGroupSnapshot> ReadGroups { get; init; } = [];

    /// <summary>Child sub-agent runs in arrival order.</summary>
    public ImmutableArray<StreamingSubAgentSnapshot> SubAgents { get; init; } = [];

    /// <summary>Find a live tool card snapshot by id, or null.</summary>
    public StreamingToolCardSnapshot? FindToolCard(string id)
    {
        for (int i = 0; i < ToolCards.Length; i++)
        {
            if (string.Equals(ToolCards[i].Id, id, StringComparison.Ordinal))
            {
                return ToolCards[i];
            }
        }

        return null;
    }

    /// <summary>Find a read group snapshot by id, or null.</summary>
    public StreamingReadGroupSnapshot? FindReadGroup(string id)
    {
        for (int i = 0; i < ReadGroups.Length; i++)
        {
            if (string.Equals(ReadGroups[i].Id, id, StringComparison.Ordinal))
            {
                return ReadGroups[i];
            }
        }

        return null;
    }

    /// <summary>Find a sub-agent snapshot by session id, or null.</summary>
    public StreamingSubAgentSnapshot? FindSubAgent(string sessionId)
    {
        for (int i = 0; i < SubAgents.Length; i++)
        {
            if (string.Equals(SubAgents[i].SessionId, sessionId, StringComparison.Ordinal))
            {
                return SubAgents[i];
            }
        }

        return null;
    }
}
