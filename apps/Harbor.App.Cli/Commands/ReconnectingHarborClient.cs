using System.Runtime.CompilerServices;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Tools;
using Harbor.Ipc;
using Microsoft.Extensions.Logging;

namespace Harbor.App.Cli.Commands;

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
