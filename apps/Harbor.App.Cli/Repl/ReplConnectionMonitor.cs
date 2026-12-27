using Harbor.Ipc;
using Harbor.Tui.CellForge.Mascot;

namespace Harbor.App.Cli.Repl;

/// <summary>
///     Owns the CellForge REPL's attach/reconnect state: the lock-protected
///     reconnect status, retry banner text, edge-triggered disconnect/restore
///     notices drained by the frame loop, and the mascot reaction/wake on status
///     transitions.
/// </summary>
internal sealed class ReplConnectionMonitor(CellForgeReplRunner host)
{
    private readonly Lock _lock = new();
    private ConnectionStatus _status = ConnectionStatus.Connected;
    private bool _pendingDisconnectNotice;
    private bool _pendingReconnectNotice;

    internal ConnectionStatus Status
    {
        get
        {
            lock (_lock)
            {
                return _status;
            }
        }
    }

    internal string? BannerText
    {
        get
        {
            ConnectionStatus status = Status;
            if (!status.IsReconnecting)
            {
                return null;
            }

            int seconds = status.RetryAt is { } retryAt
                ? Math.Max(0, (int)Math.Ceiling((retryAt - DateTimeOffset.UtcNow).TotalSeconds))
                : 0;
            return seconds > 0
                ? $"⚠ reconnecting in {seconds}s (attempt {status.Attempt})"
                : $"⚠ reconnecting… (attempt {status.Attempt})";
        }
    }

    internal void Apply(ConnectionStatus status)
    {
        bool changed;
        bool lost = false;
        bool restored = false;
        lock (_lock)
        {
            changed = _status != status;
            if (changed)
            {
                bool wasReconnecting = _status.IsReconnecting;
                _status = status;
                if (status.IsReconnecting)
                {
                    if (!wasReconnecting)
                    {
                        _pendingDisconnectNotice = true;
                        lost = true;
                    }
                }
                else if (wasReconnecting)
                {
                    _pendingReconnectNotice = true;
                    restored = true;
                }
            }
        }

        if (changed)
        {
            if (lost)
            {
                host.NotifyMascotQuip(MascotQuipEvent.Reconnecting);
            }
            else if (restored)
            {
                host.NotifyMascotQuip(MascotQuipEvent.Restored);
            }

            host._wake.Writer.TryWrite(null);
        }
    }

    internal bool TakeDisconnectNotice()
    {
        lock (_lock)
        {
            if (!_pendingDisconnectNotice)
            {
                return false;
            }

            _pendingDisconnectNotice = false;
            return true;
        }
    }

    internal bool TakeReconnectNotice()
    {
        lock (_lock)
        {
            if (!_pendingReconnectNotice)
            {
                return false;
            }

            _pendingReconnectNotice = false;
            return true;
        }
    }
}
