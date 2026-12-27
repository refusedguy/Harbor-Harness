using System.Text.Json;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Ipc;
using Microsoft.Extensions.Logging;

namespace Harbor.Ui.App.Client;

/// <summary>Result of projecting one wire event into the client domain.</summary>
public readonly record struct HarborEventProjection(AgentEvent? AgentEvent, InteractionRequest? Interaction)
{
    /// <summary>Projected renderer/domain event.</summary>
    public static HarborEventProjection ForAgent(AgentEvent evt) => new(evt, null);

    /// <summary>Projected interaction request (approval or question batch).</summary>
    public static HarborEventProjection ForInteraction(InteractionRequest request) => new(null, request);

    /// <summary>No client-visible projection.</summary>
    public static HarborEventProjection Empty => default;
}

/// <summary>
///     Projects the wire-stable <see cref="HarborEvent" /> stream back into the
///     renderer-facing <see cref="AgentEvent" /> union and the interaction queue.
///     This is the single reverse mapping for both local and remote clients.
/// </summary>
public sealed class EventProjector
{
    private static readonly JsonElement EmptyArgs = ParseEmptyArgs();

    private readonly Func<string, CancellationToken, Task<IReadOnlyList<AgentMessage>>> _historyLoader;
    private readonly Action<string, AgentMessage>? _rememberMessage;
    private readonly Func<string?> _activeSessionId;
    private readonly ILogger? _logger;

    /// <summary>Construct the projector with history and session callbacks.</summary>
    public EventProjector(
        Func<string, CancellationToken, Task<IReadOnlyList<AgentMessage>>> historyLoader,
        Func<string?> activeSessionId,
        Action<string, AgentMessage>? rememberMessage = null,
        ILogger? logger = null)
    {
        _historyLoader = historyLoader ?? throw new ArgumentNullException(nameof(historyLoader));
        _activeSessionId = activeSessionId ?? throw new ArgumentNullException(nameof(activeSessionId));
        _rememberMessage = rememberMessage;
        _logger = logger;
    }

    /// <summary>Project one wire event.</summary>
    public async Task<HarborEventProjection> ProjectAsync(HarborEvent evt, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(evt);
        switch (evt)
        {
            case HarborEvent.AgentStarted started:
            {
                IReadOnlyList<AgentMessage> history = await _historyLoader(started.SessionId, ct).ConfigureAwait(false);
                return HarborEventProjection.ForAgent(
                    new AgentStartEvent(started.SessionId, history, started.Model, started.KindValue));
            }
            case HarborEvent.MessageUpdate update:
                return HarborEventProjection.ForAgent(new MessageUpdateEvent(
                    update.LlmEvent ?? new TextDeltaEvent("remote", update.Delta), update.Partial));
            case HarborEvent.MessageEnd end:
                _rememberMessage?.Invoke(end.Final.SessionId, end.Final);
                return HarborEventProjection.ForAgent(new MessageEndEvent(end.Final));
            case HarborEvent.ToolStart start:
                return HarborEventProjection.ForAgent(
                    new ToolExecutionStartEvent(start.ToolCallId, start.ToolName, EmptyArgs));
            case HarborEvent.ToolUpdate update:
                return HarborEventProjection.ForAgent(new ToolExecutionUpdateEvent(
                    update.ToolCallId,
                    update.PartialResult,
                    update.RetryAttempt,
                    update.RetryMaxAttempts,
                    update.RetryBackoffSeconds));
            case HarborEvent.ToolEnd end:
                return HarborEventProjection.ForAgent(
                    new ToolExecutionEndEvent(end.ToolCallId, end.Result, end.Result.IsError));
            case HarborEvent.TurnStart turn:
                return HarborEventProjection.ForAgent(new TurnStartEvent(turn.Turn, _activeSessionId()));
            case HarborEvent.TurnEnd turn:
            {
                string turnSessionId = turn.SessionId ?? _activeSessionId() ?? string.Empty;
                if (turn.Assistant is not null)
                {
                    _rememberMessage?.Invoke(turn.Assistant.SessionId, turn.Assistant);
                }

                if (turn.ToolResults is not null)
                {
                    foreach (ToolResultMessage result in turn.ToolResults)
                    {
                        _rememberMessage?.Invoke(result.SessionId, result);
                    }
                }

                return HarborEventProjection.ForAgent(new TurnEndEvent(
                    turn.Assistant ?? AssistantMessage.Empty(turnSessionId, string.Empty),
                    turn.ToolResults ?? [],
                    turn.SessionId ?? _activeSessionId()));
            }
            case HarborEvent.AgentEnded end:
                return HarborEventProjection.ForAgent(new AgentEndEvent([], end.Cancelled, end.Limit));
            case HarborEvent.AgentError error:
                return HarborEventProjection.ForAgent(new AgentErrorEvent(error.Message, error.Exception));
            case HarborEvent.CompactionStarted started:
                return HarborEventProjection.ForAgent(new CompactionStartedEvent(started.SessionId));
            case HarborEvent.CompactionCompleted completed:
                return HarborEventProjection.ForAgent(new CompactionCompletedEvent(
                    completed.SessionId,
                    completed.Summary ?? string.Empty,
                    completed.Pruned,
                    completed.Saved,
                    completed.Duration ?? TimeSpan.Zero));
            case HarborEvent.CompactionFailed failed:
                return HarborEventProjection.ForAgent(new CompactionFailedEvent(failed.SessionId, failed.Error));
            case HarborEvent.SessionStats stats:
                return HarborEventProjection.ForAgent(new SessionStatsEvent(stats.SessionId, stats.Metadata));
            case HarborEvent.InteractionRequested interaction:
                return HarborEventProjection.ForInteraction(interaction.Request);
            default:
                if (_logger is not null)
                {
                    HarborClientHostLog.UnmappedHarborEvent(_logger, evt.Kind.ToString());
                }

                return HarborEventProjection.Empty;
        }
    }

    private static JsonElement ParseEmptyArgs()
    {
        using JsonDocument document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }
}
