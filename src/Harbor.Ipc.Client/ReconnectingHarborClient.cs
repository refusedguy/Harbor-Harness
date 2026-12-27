using System.Runtime.CompilerServices;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Sessions;

namespace Harbor.Ipc;

/// <summary>
///     <see cref="IHarborClient" /> decorator for remote clients: reconnects after
///     a dropped transport, re-subscribes the event stream and re-issues transient
///     requests once. Initial connect stays fail-fast so authentication and
///     handshake errors surface at once.
/// </summary>
/// <remarks>
///     <para>
///         This decorator operates over the <see cref="IHarborClient" /> facade; the
///         wire-level reconnect state machine lives in
///         <see cref="Protocol.ReconnectableRpcClient" /> (sequence-aware replay).
///         The two layers do not duplicate each other: this layer owns the
///         connection status snapshot, history-cache invalidation and the
///         event-stream resubscription loop used by attach clients.
///     </para>
/// </remarks>
public sealed partial class ReconnectingHarborClient : IHarborClient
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
    private ConnectionStatus _status = ConnectionStatus.Connected;
    private int _reconnectAttempt;

    /// <summary>
    ///     Construct a reconnecting decorator over <paramref name="inner" />.
    /// </summary>
    public ReconnectingHarborClient(IHarborClient inner, ILogger logger, TimeSpan? reconnectDelay = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _reconnectDelay = reconnectDelay is { } delay && delay > TimeSpan.Zero ? delay : DefaultReconnectDelay;
    }

    /// <inheritdoc />
    public ConnectionStatus ConnectionState
    {
        get
        {
            lock (_statusLock)
            {
                return _status;
            }
        }
    }

    /// <inheritdoc />
    public event EventHandler<ConnectionStatusChangedEventArgs>? ConnectionStateChanged;

    /// <inheritdoc />
    public bool IsConnected => _inner.IsConnected;

    /// <inheritdoc />
    public DaemonHandshakeInfo? Handshake => _inner.Handshake;

    /// <inheritdoc />
    public ulong? LastSequence => _inner.LastSequence;

    /// <inheritdoc />
    public async Task ConnectAsync(CancellationToken ct = default)
    {
        ClearHistoryCache();
        await _inner.ConnectAsync(ct).ConfigureAwait(false);
        PublishStatus(ConnectionStatus.Connected);
    }

    /// <inheritdoc />
    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        ClearHistoryCache();
        await _inner.DisconnectAsync(ct).ConfigureAwait(false);
        PublishStatus(ConnectionStatus.Disconnected);
    }

    /// <summary>Monotonic counter bumped on every history invalidation.</summary>
    public long HistoryGeneration
    {
        get
        {
            lock (_historyLock)
            {
                return _historyGeneration;
            }
        }
    }

    /// <summary>Read the cached history for a session without a round trip, when present.</summary>
    public Maybe<IReadOnlyList<AgentMessage>> GetCachedHistory(string sessionId)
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

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _inner.DisposeAsync().ConfigureAwait(false);
        _gate.Dispose();
    }

    /// <inheritdoc />
    public Task<Result> StartAgentAsync(string sessionId, string agentName, CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.StartAgentAsync(sessionId, agentName, token), retry: true, ct);

    /// <inheritdoc />
    public Task<Result> AbortAgentAsync(CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.AbortAgentAsync(token), retry: true, ct);

    /// <inheritdoc />
    public Task<Result> SendPromptAsync(string prompt, CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.SendPromptAsync(prompt, token), retry: false, ct);

    /// <inheritdoc />
    public Task<Result<SessionBinding>> BindSessionAsync(
        string sessionId,
        string? agentName = null,
        CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.BindSessionAsync(sessionId, agentName, token), retry: true, ct);

    /// <inheritdoc />
    public async Task<Result> SendPromptAsync(string sessionId, string prompt, CancellationToken ct = default)
    {
        Result bound = await BindSessionAsync(sessionId, null, ct).ConfigureAwait(false);
        if (bound.IsFailure) return bound;
        return await SendPromptAsync(prompt, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<Result> SteerAsync(string sessionId, string message, CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.SteerAsync(sessionId, message, token), retry: false, ct);

    /// <inheritdoc />
    public Task<Result> AbortAsync(string? sessionId = null, CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.AbortAsync(sessionId, token), retry: true, ct);

    /// <inheritdoc />
    public Task<Result<Session>> CreateSessionAsync(
        string dir, string agent, string provider, string model, CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.CreateSessionAsync(dir, agent, provider, model, token), retry: true, ct);

    /// <inheritdoc />
    public Task<Result<IReadOnlyList<Session>>> ListSessionsAsync(CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.ListSessionsAsync(token), retry: true, ct);

    /// <inheritdoc />
    public Task<Result<Session>> GetSessionAsync(string sessionId, CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.GetSessionAsync(sessionId, token), retry: true, ct);

    /// <inheritdoc />
    public Task<Result> DeleteSessionAsync(string sessionId, CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.DeleteSessionAsync(sessionId, token), retry: true, ct);

    /// <inheritdoc />
    public Task<Result> UpdateSessionAsync(Session session, CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.UpdateSessionAsync(session, token), retry: true, ct);

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<AgentMessage>>> GetMessagesAsync(
        string sessionId, CancellationToken ct = default)
    {
        Result<IReadOnlyList<AgentMessage>> result = await ExecuteAsync(
            token => _inner.GetMessagesAsync(sessionId, token), retry: true, ct).ConfigureAwait(false);
        return result.Tap(messages => CacheHistory(sessionId, messages));
    }

    /// <inheritdoc />
    public Task<Result<SessionPage>> ListSessionsPageAsync(
        SessionListQuery query,
        CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.ListSessionsPageAsync(query, token), retry: true, ct);

    /// <inheritdoc />
    public Task<Result<SessionStatsInfo>> GetSessionStatsAsync(
        string sessionId,
        CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.GetSessionStatsAsync(sessionId, token), retry: true, ct);

    /// <inheritdoc />
    public Task<Result<SessionTreeResult>> GetSessionTreeAsync(
        string sessionId,
        CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.GetSessionTreeAsync(sessionId, token), retry: true, ct);

    /// <inheritdoc />
    public Task<Result<Session>> ForkSessionAsync(
        string sessionId,
        string? messageId = null,
        CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.ForkSessionAsync(sessionId, messageId, token), retry: true, ct);

    /// <inheritdoc />
    public Task<Result<int>> RewindSessionAsync(
        string sessionId,
        string messageId,
        CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.RewindSessionAsync(sessionId, messageId, token), retry: true, ct);

    /// <inheritdoc />
    public Task<Result<Session>> RetitleSessionAsync(
        string sessionId,
        string title,
        CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.RetitleSessionAsync(sessionId, title, token), retry: true, ct);

    /// <inheritdoc />
    public Task<Result<IReadOnlyList<Session>>> SearchSessionsAsync(
        string query,
        int limit = 50,
        string? projectId = null,
        CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.SearchSessionsAsync(query, limit, projectId, token), retry: true, ct);

    /// <inheritdoc />
    public Task<Result<SessionTranscriptResult>> GetTranscriptAsync(
        string sessionId,
        CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.GetTranscriptAsync(sessionId, token), retry: true, ct);

    /// <inheritdoc />
    public Task<Result<IReadOnlyList<AgentDefinition>>> ListAgentsAsync(CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.ListAgentsAsync(token), retry: true, ct);

    /// <inheritdoc />
    public Task<Result<IReadOnlyList<ProviderId>>> ListProvidersAsync(CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.ListProvidersAsync(token), retry: true, ct);

    /// <inheritdoc />
    public Task<Result<IReadOnlyList<ModelInfo>>> ListModelsAsync(
        string? providerId = null, CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.ListModelsAsync(providerId, token), retry: true, ct);

    /// <inheritdoc />
    public Task<Result<IReadOnlyList<ToolDescriptor>>> ListToolsAsync(CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.ListToolsAsync(token), retry: true, ct);

    /// <inheritdoc />
    public Task<Result<InteractionReplyResult>> RespondApprovalAsync(
        ApprovalReply reply,
        CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.RespondApprovalAsync(reply, token), retry: false, ct);

    /// <inheritdoc />
    public Task<Result<InteractionReplyResult>> RespondQuestionAsync(
        QuestionReply reply,
        CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.RespondQuestionAsync(reply, token), retry: false, ct);

    /// <inheritdoc />
    public Task<Result<HarborSettings>> GetSettingsAsync(CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.GetSettingsAsync(token), retry: true, ct);

    /// <inheritdoc />
    public Task<Result<HarborSettings>> UpdateSettingsAsync(
        HarborSettingsPatch patch,
        CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.UpdateSettingsAsync(patch, token), retry: true, ct);

    /// <inheritdoc />
    public Task<Result<AuthStatusSnapshot>> GetAuthStatusAsync(CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.GetAuthStatusAsync(token), retry: true, ct);

    /// <inheritdoc />
    public Task<Result<ProviderAuthStatusInfo>> SetProviderApiKeyAsync(
        string providerId,
        string apiKey,
        CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.SetProviderApiKeyAsync(providerId, apiKey, token), retry: true, ct);

    /// <inheritdoc />
    public Task<Result<ProviderAuthStatusInfo>> ClearProviderApiKeyAsync(
        string providerId,
        CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.ClearProviderApiKeyAsync(providerId, token), retry: true, ct);

    /// <inheritdoc />
    public Task<Result<ProviderTestResult>> TestProviderAsync(
        string providerId,
        CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.TestProviderAsync(providerId, token), retry: true, ct);

    /// <inheritdoc />
    public Task<Result<PanelDataResult>> QueryPanelDataAsync(
        PanelDataQuery query,
        CancellationToken ct = default) =>
        ExecuteAsync(token => _inner.QueryPanelDataAsync(query, token), retry: true, ct);

    /// <inheritdoc />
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
        DateTimeOffset retryAt = DateTimeOffset.UtcNow + delay;
        PublishStatus(new ConnectionStatus(ConnectionPhase.Reconnecting, attempt, retryAt));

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
        PublishStatus(ConnectionStatus.Connected);
    }

    private void PublishStatus(ConnectionStatus status)
    {
        bool changed;
        lock (_statusLock)
        {
            changed = _status != status;
            if (changed)
                _status = status;
        }

        if (changed)
            ConnectionStateChanged?.Invoke(this, new ConnectionStatusChangedEventArgs(status));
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
