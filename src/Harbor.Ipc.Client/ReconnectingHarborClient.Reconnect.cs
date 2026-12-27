namespace Harbor.Ipc;

public sealed partial class ReconnectingHarborClient
{
    /// <summary>Publish the initial connecting status before the first dial.</summary>
    public void BeginConnecting()
    {
        Interlocked.Exchange(ref _reconnectAttempt, 0);
        DateTimeOffset retryAt = DateTimeOffset.UtcNow + _reconnectDelay;
        PublishStatus(new ConnectionStatus(ConnectionPhase.Reconnecting, 1, retryAt));
    }

    /// <summary>
    ///     Dial until connected, publishing the reconnect countdown between
    ///     attempts. Used by the attach bootstrap so a stopped daemon never
    ///     ends the TUI and a starting daemon is picked up when it appears.
    /// </summary>
    public async Task ConnectWithRetryAsync(CancellationToken ct = default)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await EnsureConnectedOnceAsync(ct).ConfigureAwait(false);
                MarkConnected();
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                ReconnectingHarborClientLog.ReconnectFailed(_logger, ex);
                if (!await WaitForReconnectAsync(ct).ConfigureAwait(false))
                {
                    return;
                }
            }
        }
    }

    /// <summary>
    ///     Drop a connection that failed mid-handshake and wait one backoff
    ///     window before the caller retries the connect loop.
    /// </summary>
    public async Task DisconnectAndWaitForReconnectAsync(CancellationToken ct)
    {
        try
        {
            await _inner.DisconnectAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            ReconnectingHarborClientLog.EventStreamLost(_logger, ex);
        }

        _ = await WaitForReconnectAsync(ct).ConfigureAwait(false);
    }
}
