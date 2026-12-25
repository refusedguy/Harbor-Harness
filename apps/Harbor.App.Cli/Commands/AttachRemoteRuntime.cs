using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.Ipc;
using Microsoft.Extensions.Logging;

namespace Harbor.App.Cli.Commands;

internal enum ReconnectPhase : byte
{
    Connected = 0,
    Reconnecting = 1,
}

internal readonly record struct ReconnectStatus(ReconnectPhase Phase, int Attempt, long RetryAtMs)
{
    public static ReconnectStatus Connected { get; } = new(ReconnectPhase.Connected, 0, 0);

    public bool IsReconnecting => Phase == ReconnectPhase.Reconnecting;

    public int SecondsRemaining(long nowMs) =>
        Phase == ReconnectPhase.Reconnecting && RetryAtMs > nowMs
            ? (int)Math.Ceiling((RetryAtMs - nowMs) / 1000.0)
            : 0;
}

internal sealed class ReconnectStatusEventArgs(ReconnectStatus status) : EventArgs
{
    public ReconnectStatus Status { get; } = status;
}

/// <summary>
///     <see cref="IHarborClient" /> decorator for attach mode: reconnects after a
///     dropped transport and re-subscribes the event stream. Initial connect
///     stays fail-fast so authentication and handshake errors surface at once.
/// </summary>
internal sealed partial class ReconnectingHarborClient : IHarborClient
{
    private static readonly TimeSpan DefaultReconnectDelay = TimeSpan.FromSeconds(1);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _historyLock = new();
    private readonly Lock _statusLock = new();
    private readonly IHarborClient _inner;
    private string? _historySessionId;
    private IReadOnlyList<AgentMessage>? _history;
    private long _historyGeneration;
    private readonly ILogger _logger;
    private readonly TimeSpan _reconnectDelay;
    private ReconnectStatus _status = ReconnectStatus.Connected;
    private int _reconnectAttempt;

    public ReconnectingHarborClient(IHarborClient inner, ILogger logger, TimeSpan? reconnectDelay = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _reconnectDelay = reconnectDelay is { } delay && delay > TimeSpan.Zero ? delay : DefaultReconnectDelay;
    }

    public ReconnectStatus Status
    {
        get
        {
            lock (_statusLock)
            {
                return _status;
            }
        }
    }

    public event EventHandler<ReconnectStatusEventArgs>? StatusChanged;

    public bool IsConnected => _inner.IsConnected;

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        ClearHistoryCache();
        await _inner.ConnectAsync(ct).ConfigureAwait(false);
    }

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        ClearHistoryCache();
        await _inner.DisconnectAsync(ct).ConfigureAwait(false);
    }

    internal long HistoryGeneration
    {
        get
        {
            lock (_historyLock)
            {
                return _historyGeneration;
            }
        }
    }

    internal Maybe<IReadOnlyList<AgentMessage>> GetCachedHistory(string sessionId)
    {
        lock (_historyLock)
        {
            if (_history is not null && string.Equals(_historySessionId, sessionId, StringComparison.Ordinal))
            {
                return Maybe.From(_history);
            }
        }

        return Maybe<IReadOnlyList<AgentMessage>>.None;
    }

    private void CacheHistory(string sessionId, IReadOnlyList<AgentMessage> history)
    {
        lock (_historyLock)
        {
            _historySessionId = sessionId;
            _history = history;
        }
    }

    private void ClearHistoryCache()
    {
        lock (_historyLock)
        {
            _historySessionId = null;
            _history = null;
            _historyGeneration++;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _inner.DisposeAsync().ConfigureAwait(false);
        _gate.Dispose();
    }

    public Task<Result> StartAgentAsync(string sessionId, string agentName, CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.StartAgentAsync(sessionId, agentName, token), retry: true, ct);

    public Task<Result> AbortAgentAsync(CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.AbortAgentAsync(token), retry: true, ct);

    public Task<Result> SendPromptAsync(string prompt, CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.SendPromptAsync(prompt, token), retry: false, ct);

    public Task<Result<Session>> CreateSessionAsync(
        string dir, string agent, string provider, string model, CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.CreateSessionAsync(dir, agent, provider, model, token), retry: true, ct);

    public Task<Result<IReadOnlyList<Session>>> ListSessionsAsync(CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.ListSessionsAsync(token), retry: true, ct);

    public Task<Result<Session>> GetSessionAsync(string sessionId, CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.GetSessionAsync(sessionId, token), retry: true, ct);

    public Task<Result> DeleteSessionAsync(string sessionId, CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.DeleteSessionAsync(sessionId, token), retry: true, ct);

    public Task<Result> UpdateSessionAsync(Session session, CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.UpdateSessionAsync(session, token), retry: true, ct);

    public async Task<Result<IReadOnlyList<AgentMessage>>> GetMessagesAsync(
        string sessionId, CancellationToken ct = default)
    {
        Result<IReadOnlyList<AgentMessage>> result = await ExecuteAsync(
            token => _inner.GetMessagesAsync(sessionId, token), retry: true, ct).ConfigureAwait(false);
        return result.Tap(messages => CacheHistory(sessionId, messages));
    }

    public Task<Result<IReadOnlyList<AgentDefinition>>> ListAgentsAsync(CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.ListAgentsAsync(token), retry: true, ct);

    public Task<Result<IReadOnlyList<ProviderId>>> ListProvidersAsync(CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.ListProvidersAsync(token), retry: true, ct);

    public Task<Result<IReadOnlyList<ModelInfo>>> ListModelsAsync(
        string? providerId = null, CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.ListModelsAsync(providerId, token), retry: true, ct);

    public Task<Result<IReadOnlyList<ToolDescriptor>>> ListToolsAsync(CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.ListToolsAsync(token), retry: true, ct);

    public async IAsyncEnumerable<HarborEvent> SubscribeToEventsAsync(
        [EnumeratorCancellation] CancellationToken ct = default, ulong? sinceSequence = null)
    {
        while (!ct.IsCancellationRequested)
        {
            if (!_inner.IsConnected)
            {
                try
                {
                    await EnsureConnectedOnceAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    yield break;
                }
                catch (Exception ex)
                {
                    ReconnectingHarborClientLog.ReconnectFailed(_logger, ex);
                    if (!await WaitForReconnectAsync(ct).ConfigureAwait(false))
                        yield break;
                    continue;
                }
            }

            MarkConnected();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task monitor = MonitorConnectionAsync(linked);
            bool cancelled = false;
            bool streamLost = false;
            try
            {
                await using IAsyncEnumerator<HarborEvent> enumerator =
                    _inner.SubscribeToEventsAsync(linked.Token, sinceSequence).GetAsyncEnumerator(linked.Token);
                while (true)
                {
                    bool hasNext;
                    try
                    {
                        hasNext = await enumerator.MoveNextAsync().ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        cancelled = true;
                        hasNext = false;
                    }
                    catch (OperationCanceledException) when (linked.IsCancellationRequested)
                    {
                        streamLost = true;
                        hasNext = false;
                    }
                    catch (Exception ex) when (IsTransient(ex))
                    {
                        ReconnectingHarborClientLog.EventStreamLost(_logger, ex);
                        streamLost = true;
                        hasNext = false;
                    }

                    if (cancelled)
                        break;
                    if (!hasNext)
                    {
                        if (!ct.IsCancellationRequested && !linked.IsCancellationRequested)
                            streamLost = true;
                        break;
                    }

                    yield return enumerator.Current;
                }
            }
            finally
            {
                linked.Cancel();
                try
                {
                    await monitor.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Monitor stopped with the generation.
                }
            }

            if (cancelled || ct.IsCancellationRequested)
                yield break;

            if (streamLost && _inner.IsConnected)
            {
                try
                {
                    await _inner.DisconnectAsync(ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    ReconnectingHarborClientLog.EventStreamLost(_logger, ex);
                }
            }

            if (!await WaitForReconnectAsync(ct).ConfigureAwait(false))
                yield break;
        }
    }

    private async Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> operation, bool retry, CancellationToken ct)
    {
        await EnsureConnectedOnceAsync(ct).ConfigureAwait(false);
        try
        {
            return await operation(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (retry && IsTransient(ex) && !ct.IsCancellationRequested)
        {
            ReconnectingHarborClientLog.RequestRetry(_logger, ex);
            await EnsureConnectedOnceAsync(ct).ConfigureAwait(false);
            return await operation(ct).ConfigureAwait(false);
        }
    }

    private async Task EnsureConnectedOnceAsync(CancellationToken ct)
    {
        if (_inner.IsConnected)
        {
            MarkConnected();
            return;
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_inner.IsConnected)
            {
                MarkConnected();
                return;
            }

            await _inner.ConnectAsync(ct).ConfigureAwait(false);
            if (!_inner.IsConnected)
                throw new IOException("IPC connect did not establish a connection.");

            ClearHistoryCache();
            MarkConnected();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> WaitForReconnectAsync(CancellationToken ct)
    {
        ClearHistoryCache();
        int attempt = Interlocked.Increment(ref _reconnectAttempt);
        TimeSpan delay = BackoffDelay(attempt);
        long retryAtMs = Environment.TickCount64 + (long)Math.Ceiling(delay.TotalMilliseconds);
        PublishStatus(new ReconnectStatus(ReconnectPhase.Reconnecting, attempt, retryAtMs));

        try
        {
            await Task.Delay(delay, ct).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private TimeSpan BackoffDelay(int attempt)
    {
        double multiplier = 1 << Math.Min(Math.Max(attempt - 1, 0), 4);
        double ms = _reconnectDelay.TotalMilliseconds * multiplier;
        return TimeSpan.FromMilliseconds(Math.Min(Math.Max(1, ms), 10_000));
    }

    private void MarkConnected()
    {
        Interlocked.Exchange(ref _reconnectAttempt, 0);
        PublishStatus(ReconnectStatus.Connected);
    }

    private void PublishStatus(ReconnectStatus status)
    {
        bool changed;
        lock (_statusLock)
        {
            changed = _status != status;
            if (changed)
                _status = status;
        }

        if (changed)
            StatusChanged?.Invoke(this, new ReconnectStatusEventArgs(status));
    }

    private async Task MonitorConnectionAsync(CancellationTokenSource linked)
    {
        try
        {
            while (!linked.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200), linked.Token).ConfigureAwait(false);
                if (!_inner.IsConnected)
                {
                    linked.Cancel();
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Generation ended.
        }
    }

    private static bool IsTransient(Exception ex) =>
        ex is IOException or ObjectDisposedException
        || (ex is InvalidOperationException
            && ex.Message.Contains("not connected", StringComparison.OrdinalIgnoreCase));
}

internal static partial class ReconnectingHarborClientLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "IPC reconnect failed; retrying")]
    public static partial void ReconnectFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "IPC event stream lost; reconnecting")]
    public static partial void EventStreamLost(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "IPC request failed on a dropped connection; reconnecting and retrying once")]
    public static partial void RequestRetry(ILogger logger, Exception ex);
}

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

internal static partial class IpcEventBusLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "IPC event pump stopped")]
    public static partial void PumpStopped(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "IPC event subscriber failed")]
    public static partial void SubscriberFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Could not fetch session history for attach replay: {Error}")]
    public static partial void HistoryFetchFailed(ILogger logger, string error);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Unmapped HarborEvent arrived over IPC attach: {Kind}")]
    public static partial void UnmappedEvent(ILogger logger, HarborEventKind kind);
}

/// <summary>
///     <see cref="IAgent" /> over <see cref="IHarborClient" />. Prompts run on the
///     daemon; events arrive through the shared <see cref="IEventBus" />.
/// </summary>
internal sealed partial class RemoteAgent : IAgent
{
    private readonly IEventBus _eventBus;
    private readonly IHarborClient _client;
    private readonly Lock _lock = new();
    private readonly ILogger _logger;
    private CancellationTokenSource _abortSource = new();
    private TaskCompletionSource<bool> _idle = CompletedIdle();
    private int _running;
    private AgentState? _state;

    public RemoteAgent(IHarborClient client, IEventBus eventBus, ILogger logger)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _eventBus = eventBus ?? throw new ArgumentNullException(nameof(eventBus));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public CancellationToken AbortToken
    {
        get
        {
            lock (_lock)
            {
                return _abortSource.Token;
            }
        }
    }

    public Maybe<AgentState> State
    {
        get
        {
            lock (_lock)
            {
                return _state is { } bound ? Maybe.From(bound) : Maybe<AgentState>.None;
            }
        }
    }

    public void Initialize(Session session, AgentDefinition agent)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(agent);
        lock (_lock)
        {
            _state = AgentState.Idle(session.Id, agent);
        }
    }

    public IDisposable Subscribe(Func<AgentEvent, CancellationToken, ValueTask> listener) =>
        _eventBus.Subscribe(listener);

    public Task<Result> PromptAsync(UserMessage message, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        return PromptAsync(message.Content, ct);
    }

    public async Task<Result> PromptAsync(string text, CancellationToken ct = default)
    {
        AgentState? state;
        TaskCompletionSource<bool> idle;
        lock (_lock)
        {
            state = _state;
            if (state is null)
                return Result.Failure("Agent is not initialized.");
            if (_running == 1)
                return Result.Failure("Agent is already running.");
            _running = 1;
            idle = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _idle = idle;
            _state = state with
            {
                IsRunning = true,
                StartedAt = DateTimeOffset.UtcNow,
                LastActivityAt = DateTimeOffset.UtcNow,
            };
        }

        try
        {
            Result start = await _client.StartAgentAsync(state.SessionId, state.Agent.Name.Value, ct).ConfigureAwait(false);
            if (start.IsFailure)
                return start;
            return await _client.SendPromptAsync(text, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Result.Failure("Prompt cancelled.");
        }
        catch (Exception ex)
        {
            RemoteAgentLog.PromptFailed(_logger, ex);
            return Result.Failure(ex.Message);
        }
        finally
        {
            lock (_lock)
            {
                _running = 0;
                if (_state is { } current)
                {
                    _state = current with
                    {
                        IsRunning = false,
                        CurrentTurn = 0,
                        StartedAt = null,
                        LastActivityAt = DateTimeOffset.UtcNow,
                    };
                }
            }

            idle.TrySetResult(true);
        }
    }

    public async Task WaitForIdleAsync(CancellationToken ct = default)
    {
        Task<bool> idle;
        lock (_lock)
        {
            idle = _idle.Task;
        }

        await idle.WaitAsync(ct).ConfigureAwait(false);
    }

    public void RequestAbort()
    {
        lock (_lock)
        {
            _abortSource.Cancel();
        }

        Harbor.Abstractions.Tools.TaskFireAndForget.Forget(
            AbortRemoteAsync(),
            ex => RemoteAgentLog.AbortFailed(_logger, ex));
    }

    public void ResetAbortSource()
    {
        lock (_lock)
        {
            if (!_abortSource.IsCancellationRequested)
                return;
            _abortSource.Dispose();
            _abortSource = new CancellationTokenSource();
        }
    }

    public void Steer(AgentMessage message) => RemoteAgentLog.SteerUnsupported(_logger);

    public void Dispose()
    {
        lock (_lock)
        {
            _abortSource.Dispose();
        }
    }

    private async Task AbortRemoteAsync()
    {
        try
        {
            await _client.AbortAgentAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            RemoteAgentLog.AbortFailed(_logger, ex);
        }
    }

    private static TaskCompletionSource<bool> CompletedIdle()
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        tcs.SetResult(true);
        return tcs;
    }
}

internal static partial class RemoteAgentLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Remote prompt failed")]
    public static partial void PromptFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Remote abort failed")]
    public static partial void AbortFailed(ILogger logger, Exception ex);

    [LoggerMessage(EventId = 3, Level = LogLevel.Debug, Message = "Steering is not supported over IPC attach; message ignored")]
    public static partial void SteerUnsupported(ILogger logger);
}

/// <summary>
///     <see cref="ISessionStore" /> over <see cref="IHarborClient" />. Read and
///     create/delete calls go to the daemon; local-only mutation members fail
///     loudly instead of pretending to persist.
/// </summary>
internal sealed class RemoteSessionStore : ISessionStore
{
    private readonly IHarborClient _client;

    public RemoteSessionStore(IHarborClient client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public Task<Result<Session>> CreateAsync(
        string directory, string agentName, string providerId, string modelId, CancellationToken ct = default) =>
        _client.CreateSessionAsync(directory, agentName, providerId, modelId, ct);

    public Task<Result<Session>> GetAsync(string sessionId, CancellationToken ct = default) =>
        _client.GetSessionAsync(sessionId, ct);

    public async Task<Result<IReadOnlyList<Session>>> ListAsync(string? projectId = null, CancellationToken ct = default)
    {
        Result<IReadOnlyList<Session>> listed = await _client.ListSessionsAsync(ct).ConfigureAwait(false);
        if (listed.IsFailure || string.IsNullOrEmpty(projectId))
            return listed;
        return Result.Success<IReadOnlyList<Session>>(
            listed.Value.Where(session => string.Equals(session.ProjectId, projectId, StringComparison.Ordinal)).ToArray());
    }

    public Task<Result> AppendMessageAsync(string sessionId, AgentMessage message, CancellationToken ct = default) =>
        Task.FromResult(Result.Failure("Appending messages is not supported over IPC attach."));

    public Task<Result> UpdateMessageAsync(string sessionId, AgentMessage message, CancellationToken ct = default) =>
        Task.FromResult(Result.Failure("Updating messages is not supported over IPC attach."));

    public Task<Result<IReadOnlyList<AgentMessage>>> GetMessagesAsync(string sessionId, CancellationToken ct = default) =>
        _client.GetMessagesAsync(sessionId, ct);

    public Task<Result> DeleteAsync(string sessionId, CancellationToken ct = default) =>
        _client.DeleteSessionAsync(sessionId, ct);

    public Task<Result> UpdateAsync(Session session, CancellationToken ct = default) =>
        _client.UpdateSessionAsync(session, ct);

    public async Task<Result<SessionMetadata>> GetStatsAsync(string sessionId, CancellationToken ct = default)
    {
        Result<Session> session = await _client.GetSessionAsync(sessionId, ct).ConfigureAwait(false);
        return session.Map(bound => bound.Metadata);
    }

    public Task<Result> UpdateStatsAsync(string sessionId, SessionMetadata metadata, CancellationToken ct = default) =>
        Task.FromResult(Result.Failure("Updating session stats is not supported over IPC attach."));
}
