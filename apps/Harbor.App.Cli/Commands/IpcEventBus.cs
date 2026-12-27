using System.Collections.Immutable;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Ipc;
using Microsoft.Extensions.Logging;

namespace Harbor.App.Cli.Commands;

/// <summary>
///     <see cref="IEventBus" /> backed by <see cref="IHarborClient.SubscribeToEventsAsync" />.
///     Projects wire <see cref="HarborEvent" />s back onto the <see cref="AgentEvent" />
///     union the CellForge REPL consumes.
/// </summary>
internal sealed partial class IpcEventBus : IEventBus, IDisposable
{
    private static readonly JsonElement EmptyArgs = ParseEmptyArgs();

    private readonly IHarborClient _client;
    private readonly CancellationTokenSource _cts = new();
    private readonly Lock _lock = new();
    private readonly ILogger _logger;
    private readonly string? _sessionId;
    private readonly List<Func<AgentEvent, CancellationToken, ValueTask>> _subscribers = [];
    private readonly Lock _historyLock = new();
    private string? _cachedHistorySessionId;
    private ImmutableList<AgentMessage>? _cachedHistory;
    private HashSet<string>? _cachedHistoryIds;
    private long _cachedHistoryGeneration;
    private Task? _pump;
    private bool _disposed;

    public IpcEventBus(IHarborClient client, string? sessionId, ILogger logger)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _sessionId = sessionId;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    private static JsonElement ParseEmptyArgs()
    {
        using JsonDocument document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }

    public Task PublishAsync(AgentEvent @event, CancellationToken ct = default) => Task.CompletedTask;

    public IDisposable Subscribe(Func<AgentEvent, CancellationToken, ValueTask> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (_lock)
        {
            if (_disposed)
                return new NopDisposable();
            _subscribers.Add(handler);
            EnsurePumpLocked();
        }

        return new Subscription(this, handler);
    }

    public IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, ValueTask> handler)
        where TEvent : AgentEvent
    {
        ArgumentNullException.ThrowIfNull(handler);
        return Subscribe((evt, ct) => evt is TEvent typed ? handler(typed, ct) : ValueTask.CompletedTask);
    }

    public IReadOnlyList<AgentEvent> GetScrollback(int maxEvents) => Array.Empty<AgentEvent>();

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
                return;
            _disposed = true;
            _subscribers.Clear();
        }

        _cts.Cancel();
    }

    private void EnsurePumpLocked()
    {
        if (_pump is not null)
            return;
        _pump = Task.Run(() => PumpAsync(_cts.Token));
    }

    private async Task PumpAsync(CancellationToken ct)
    {
        try
        {
            await foreach (HarborEvent evt in _client.SubscribeToEventsAsync(ct).ConfigureAwait(false))
            {
                AgentEvent? mapped = await MapAsync(evt, ct).ConfigureAwait(false);
                if (mapped is null)
                    continue;
                await DispatchAsync(mapped, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown path.
        }
        catch (Exception ex)
        {
            IpcEventBusLog.PumpStopped(_logger, ex);
        }
    }

    private async Task<AgentEvent?> MapAsync(HarborEvent evt, CancellationToken ct)
    {
        switch (evt)
        {
            case HarborEvent.AgentStarted started:
            {
                IReadOnlyList<AgentMessage> history =
                    await GetHistoryAsync(started.SessionId, ct).ConfigureAwait(false);
                return new AgentStartEvent(started.SessionId, history, started.Model, started.KindValue);
            }
            case HarborEvent.MessageUpdate update:
                return new MessageUpdateEvent(
                    update.LlmEvent ?? new TextDeltaEvent("remote", update.Delta),
                    update.Partial);
            case HarborEvent.MessageEnd end:
                RememberMessage(end.Final.SessionId, end.Final);
                return new MessageEndEvent(end.Final);
            case HarborEvent.ToolStart start:
                return new ToolExecutionStartEvent(start.ToolCallId, start.ToolName, EmptyArgs);
            case HarborEvent.ToolUpdate update:
                return new ToolExecutionUpdateEvent(
                    update.ToolCallId,
                    update.PartialResult,
                    update.RetryAttempt,
                    update.RetryMaxAttempts,
                    update.RetryBackoffSeconds);
            case HarborEvent.ToolEnd end:
                return new ToolExecutionEndEvent(end.ToolCallId, end.Result, end.Result.IsError);
            case HarborEvent.TurnStart turn:
                return new TurnStartEvent(turn.Turn, _sessionId);
            case HarborEvent.TurnEnd turn:
            {
                string turnSessionId = turn.SessionId ?? _sessionId ?? string.Empty;
                if (turn.Assistant is not null)
                {
                    RememberMessage(turn.Assistant.SessionId, turn.Assistant);
                }

                if (turn.ToolResults is not null)
                {
                    foreach (ToolResultMessage result in turn.ToolResults)
                    {
                        RememberMessage(result.SessionId, result);
                    }
                }

                return new TurnEndEvent(
                    turn.Assistant ?? AssistantMessage.Empty(turnSessionId, string.Empty),
                    turn.ToolResults ?? [],
                    turn.SessionId ?? _sessionId);
            }
            case HarborEvent.AgentEnded end:
                return new AgentEndEvent([], end.Cancelled, end.Limit);
            case HarborEvent.AgentError error:
                return new AgentErrorEvent(error.Message, error.Exception);
            case HarborEvent.CompactionStarted started:
                return new CompactionStartedEvent(started.SessionId);
            case HarborEvent.CompactionCompleted completed:
                return new CompactionCompletedEvent(
                    completed.SessionId,
                    completed.Summary ?? string.Empty,
                    completed.Pruned,
                    completed.Saved,
                    completed.Duration ?? TimeSpan.Zero);
            case HarborEvent.CompactionFailed failed:
                return new CompactionFailedEvent(failed.SessionId, failed.Error);
            case HarborEvent.SessionStats stats:
                return new SessionStatsEvent(stats.SessionId, stats.Metadata);
            default:
                IpcEventBusLog.UnmappedEvent(_logger, evt.Kind);
                return null;
        }
    }

    private async Task<IReadOnlyList<AgentMessage>> GetHistoryAsync(string sessionId, CancellationToken ct)
    {
        long generation = CurrentHistoryGeneration();
        lock (_historyLock)
        {
            if (_cachedHistory is not null
                && string.Equals(_cachedHistorySessionId, sessionId, StringComparison.Ordinal)
                && _cachedHistoryGeneration == generation)
            {
                return _cachedHistory;
            }
        }

        if (_client is ReconnectingHarborClient reconnecting)
        {
            Maybe<IReadOnlyList<AgentMessage>> cached = reconnecting.GetCachedHistory(sessionId);
            if (cached.HasValue)
            {
                StoreHistory(sessionId, cached.Value, generation);
                return cached.Value;
            }
        }

        try
        {
            Result<IReadOnlyList<AgentMessage>> messages =
                await _client.GetMessagesAsync(sessionId, ct).ConfigureAwait(false);
            if (messages.IsSuccess)
            {
                long after = CurrentHistoryGeneration();
                if (after == generation)
                {
                    StoreHistory(sessionId, messages.Value, after);
                }

                return messages.Value;
            }

            IpcEventBusLog.HistoryFetchFailed(_logger, messages.Error);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            IpcEventBusLog.HistoryFetchFailed(_logger, ex.Message);
        }

        return Array.Empty<AgentMessage>();
    }

    private long CurrentHistoryGeneration() =>
        _client is ReconnectingHarborClient reconnecting ? reconnecting.HistoryGeneration : 0L;

    private void StoreHistory(string sessionId, IReadOnlyList<AgentMessage> history, long generation)
    {
        ImmutableList<AgentMessage> immutable = history as ImmutableList<AgentMessage>
            ?? ImmutableList.CreateRange(history);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (AgentMessage message in immutable)
        {
            if (!string.IsNullOrEmpty(message.Id))
            {
                ids.Add(message.Id);
            }
        }

        lock (_historyLock)
        {
            _cachedHistorySessionId = sessionId;
            _cachedHistory = immutable;
            _cachedHistoryIds = ids;
            _cachedHistoryGeneration = generation;
        }
    }

    private void RememberMessage(string sessionId, AgentMessage message)
    {
        lock (_historyLock)
        {
            if (_cachedHistory is null
                || !string.Equals(_cachedHistorySessionId, sessionId, StringComparison.Ordinal))
            {
                return;
            }

            if (!string.IsNullOrEmpty(message.Id)
                && _cachedHistoryIds is not null
                && !_cachedHistoryIds.Add(message.Id))
            {
                return;
            }

            _cachedHistory = _cachedHistory.Add(message);
        }
    }

    private async Task DispatchAsync(AgentEvent evt, CancellationToken ct)
    {
        Func<AgentEvent, CancellationToken, ValueTask>[] snapshot;
        lock (_lock)
        {
            if (_subscribers.Count == 0)
                return;
            snapshot = [.. _subscribers];
        }

        foreach (Func<AgentEvent, CancellationToken, ValueTask> handler in snapshot)
        {
            try
            {
                await handler(evt, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                IpcEventBusLog.SubscriberFailed(_logger, ex);
            }
        }
    }

    private void Unsubscribe(Func<AgentEvent, CancellationToken, ValueTask> handler)
    {
        lock (_lock)
        {
            _subscribers.Remove(handler);
        }
    }

    private sealed class Subscription(IpcEventBus owner, Func<AgentEvent, CancellationToken, ValueTask> handler) : IDisposable
    {
        public void Dispose() => owner.Unsubscribe(handler);
    }

    private sealed class NopDisposable : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
