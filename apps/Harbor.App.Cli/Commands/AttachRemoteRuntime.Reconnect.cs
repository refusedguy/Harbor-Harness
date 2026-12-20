#if HARBOR_WITH_DAEMON
namespace Harbor.App.Cli.Commands;

internal sealed partial class ReconnectingHarborClient
{
    /// <summary>Publish the initial connecting status before the first dial.</summary>
    internal void BeginConnecting()
    {
        Interlocked.Exchange(ref _reconnectAttempt, 0);
        long retryAtMs = Environment.TickCount64 + (long)Math.Ceiling(_reconnectDelay.TotalMilliseconds);
        PublishStatus(new ReconnectStatus(ReconnectPhase.Reconnecting, 1, retryAtMs));
    }

    /// <summary>
    ///     Dial until connected, publishing the reconnect countdown between
    ///     attempts. Used by the thin attach bootstrap so a stopped daemon
    ///     never ends the TUI and a starting daemon is picked up when it
    ///     appears.
    /// </summary>
    internal async Task<bool> ConnectWithRetryAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await EnsureConnectedOnceAsync(ct).ConfigureAwait(false);
                MarkConnected();
                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception ex)
            {
                ReconnectingHarborClientLog.ReconnectFailed(_logger, ex);
                if (!await WaitForReconnectAsync(ct).ConfigureAwait(false))
                {
                    return false;
                }
            }
        }

        return false;
    }

    /// <summary>
    ///     Drop a connection that failed mid-handshake and wait one backoff
    ///     window before the caller retries the connect loop.
    /// </summary>
    internal async Task DisconnectAndWaitForReconnectAsync(CancellationToken ct)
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
#endif
