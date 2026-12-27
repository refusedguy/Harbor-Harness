using System.Collections.Immutable;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;

namespace Harbor.Ui.App.Streaming;

/// <summary>
///     Renderer-neutral streaming controller (ADR-088 S14): owns the canonical
///     tool/task/read-group state (<see cref="ToolCardStream" />), sub-agent
///     entries and child-traffic fold (<see cref="SubAgentCardTracker" /> +
///     <see cref="SubAgentEventFeed" />) and the agent-event adaptation state
///     (<see cref="AgentEventAdaptationState" />). When attached to a shared
///     <see cref="HarborUiStore" /> every published snapshot folds through
///     <see cref="HarborAppMsg.Streaming" /> into
///     <see cref="HarborUiState.Streaming" />; without a store it keeps the same
///     immutable snapshot locally for standalone hosts and tests.
/// </summary>
public sealed class StreamingController
{
    private readonly Lock _gate = new();
    private HarborUiStore? _store;
    private StreamingUiState _localState = StreamingUiState.Empty;

    /// <summary>Create a standalone streaming controller.</summary>
    public StreamingController()
    {
        Feed = new SubAgentEventFeed(SubAgents);
    }

    /// <summary>Create a streaming controller bound to the shared store.</summary>
    public StreamingController(HarborUiStore store)
        : this()
    {
        Store = store ?? throw new ArgumentNullException(nameof(store));
    }

    /// <summary>Canonical tool-card, task-card and read-group state owner.</summary>
    public ToolCardStream Cards { get; } = new();

    /// <summary>Canonical sub-agent entries and activity state owner.</summary>
    public SubAgentCardTracker SubAgents { get; } = new();

    /// <summary>Child-traffic fold feeding <see cref="SubAgents" />.</summary>
    public SubAgentEventFeed Feed { get; }

    /// <summary>Agent-event adaptation state for the dispatcher.</summary>
    public AgentEventAdaptationState Agent { get; } = new();

    /// <summary>Optional shared store; when set the streaming slice is store-backed.</summary>
    public HarborUiStore? Store
    {
        get => _store;
        set
        {
            lock (_gate)
            {
                if (_store is not null)
                {
                    _localState = _store.State.Streaming;
                }

                _store = value;
                if (_store is not null && HasData(_localState))
                {
                    PublishLocked();
                }
            }
        }
    }

    /// <summary>Current streaming slice (store-backed when a store is attached).</summary>
    public StreamingUiState State => _store?.State.Streaming ?? Volatile.Read(ref _localState);

    /// <summary>Rebuild the immutable snapshot from canonical state and publish it.</summary>
    public StreamingUiState Publish()
    {
        lock (_gate)
        {
            StreamingUiState snapshot = SnapshotLocked();
            CommitLocked(snapshot);
            return snapshot;
        }
    }

    private StreamingUiState SnapshotLocked()
    {
        var cards = ImmutableArray.CreateBuilder<StreamingToolCardSnapshot>();
        foreach (KeyValuePair<string, ToolCallCardState> pair in Cards.Entries)
        {
            ToolCallCardState card = pair.Value;
            bool hasBody = card.Body.HasValue;
            ToolResultBody? body = hasBody ? card.Body.Value : null;
            TaskCardState? task = Cards.TryGetTask(pair.Key);
            StreamingTaskSnapshot? taskSnapshot = task is null
                ? null
                : new StreamingTaskSnapshot(
                    task.Transcript.ToString(),
                    task.TranscriptLines,
                    task.CompletedChildCalls,
                    task.Running.Count,
                    task.LastChildTool,
                    task.RetryAttempt,
                    task.RetryMax,
                    task.TranscriptTruncated);
            cards.Add(new StreamingToolCardSnapshot(
                pair.Key,
                card.Info.ToolName,
                card.Info.ArgsSummary,
                card.Info.ArgsFull,
                card.Status,
                card.IsExpanded,
                ToolCardStream.IsTaskTool(card.Info.ToolName),
                card.LiveSuffix,
                card.LiveSuffixIsError,
                body is not null ? body.Output : string.Empty,
                body is not null && body.IsError,
                body is not null ? body.Duration : TimeSpan.Zero,
                body?.DiffText,
                body?.DiffHeader,
                taskSnapshot));
        }

        var groups = ImmutableArray.CreateBuilder<StreamingReadGroupSnapshot>();
        foreach (ReadGroupState group in Cards.Groups)
        {
            var members = ImmutableArray.CreateBuilder<ReadGroupMember>(group.Members.Count);
            for (int i = 0; i < group.Members.Count; i++)
            {
                members.Add(group.Members[i]);
            }

            groups.Add(new StreamingReadGroupSnapshot(
                group.Id,
                members.ToImmutable(),
                group.IsExpanded,
                group.HeaderText()));
        }

        var subAgents = ImmutableArray.CreateBuilder<StreamingSubAgentSnapshot>();
        lock (SubAgents.Gate)
        {
            for (int i = 0; i < SubAgents.Entries.Count; i++)
            {
                SubAgentEntry entry = SubAgents.Entries[i];
                var tools = ImmutableArray.CreateBuilder<StreamingSubAgentToolSnapshot>(entry.Tools.Count);
                for (int t = 0; t < entry.Tools.Count; t++)
                {
                    SubAgentToolActivity tool = entry.Tools[t];
                    tools.Add(new StreamingSubAgentToolSnapshot(
                        tool.CallId,
                        tool.Name,
                        tool.Summary,
                        tool.IsDone,
                        tool.IsError,
                        tool.Duration));
                }

                subAgents.Add(new StreamingSubAgentSnapshot(
                    entry.SessionId,
                    entry.Role,
                    entry.Model,
                    entry.StartedAt,
                    entry.EndedAt,
                    entry.Status,
                    entry.InputTokens,
                    entry.OutputTokens,
                    entry.Cost,
                    entry.CostKnown,
                    tools.ToImmutable(),
                    entry.Transcript.ToImmutableArray()));
            }
        }

        return new StreamingUiState
        {
            ParentSessionId = Agent.ParentSessionId,
            RunHadError = Agent.RunHadError,
            ToolRetryShown = Agent.ToolRetryShown,
            ErrorCardSeq = Agent.ErrorCardSeq,
            ToolCards = cards.ToImmutable(),
            ReadGroups = groups.ToImmutable(),
            SubAgents = subAgents.ToImmutable(),
        };
    }

    private void PublishLocked() => CommitLocked(SnapshotLocked());

    private void CommitLocked(StreamingUiState snapshot)
    {
        HarborUiStore? store = _store;
        if (store is not null)
        {
            _ = store.Dispatch(new HarborAppMsg.Streaming(new StreamingMsg.Replace(snapshot)));
        }
        else
        {
            Volatile.Write(ref _localState, snapshot);
        }
    }

    private static bool HasData(StreamingUiState state) =>
        state.ToolCards.Length > 0
        || state.ReadGroups.Length > 0
        || state.SubAgents.Length > 0
        || state.ParentSessionId is not null
        || state.ErrorCardSeq > 0
        || state.RunHadError
        || state.ToolRetryShown;
}
