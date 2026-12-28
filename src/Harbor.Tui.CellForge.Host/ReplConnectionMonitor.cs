using Harbor.Ipc;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Ui.App.Client;

namespace Harbor.Tui.CellForge.Host;

/// <summary>
///     Renderer-side view of the connection controller. On the attach path the
///     reconnect status, banner text and edge-triggered notices live in the
///     shared <see cref="ConnectionController" />; this monitor adds the mascot
///     quip and frame wake-up. Local test rigs without a client host keep the
///     standalone state shape for the renderer ownership tests.
/// </summary>
internal sealed class ReplConnectionMonitor
{
    private readonly CellForgeReplRunner _host;
    private readonly ConnectionController? _controller;
    private readonly Lock _lock = new();
    private ConnectionStatus _status = ConnectionStatus.Connected;
    private ConnectionStatus _observedStatus = ConnectionStatus.Connected;
    private bool _pendingDisconnectNotice;
    private bool _pendingReconnectNotice;

    internal ReplConnectionMonitor(CellForgeReplRunner host)
    {
        _host = host;
        _controller = host.ClientHost?.Connection;
        if (_controller is not null)
        {
            _observedStatus = _controller.Status;
            _controller.Changed += OnControllerChanged;
        }
    }

    internal ConnectionStatus Status => _controller?.Status ?? StatusLocked();

    internal string? BannerText => _controller?.BannerText ?? BannerLocked();

    internal void Apply(ConnectionStatus status)
    {
        if (_controller is not null)
        {
            _controller.Apply(status);
            return;
        }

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

        if (!changed)
        {
            return;
        }

        NotifyMascot(lost, restored);
    }

    internal bool TakeDisconnectNotice()
    {
        if (_controller is not null)
        {
            return _controller.TakeDisconnectNotice();
        }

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
        if (_controller is not null)
        {
            return _controller.TakeReconnectNotice();
        }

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

    private void OnControllerChanged(object? sender, EventArgs e)
    {
        ConnectionStatus status = _controller!.Status;
        ConnectionStatus previous = _observedStatus;
        _observedStatus = status;
        bool lost = status.IsReconnecting && !previous.IsReconnecting;
        bool restored = !status.IsReconnecting && previous.IsReconnecting;
        if (lost || restored)
        {
            NotifyMascot(lost, restored);
        }
    }

    private void NotifyMascot(bool lost, bool restored)
    {
        if (lost)
        {
            _host.NotifyMascotQuip(MascotQuipEvent.Reconnecting);
        }
        else if (restored)
        {
            _host.NotifyMascotQuip(MascotQuipEvent.Restored);
        }

        _host._wake.Writer.TryWrite(null);
    }

    private ConnectionStatus StatusLocked()
    {
        lock (_lock)
        {
            return _status;
        }
    }

    private string? BannerLocked()
    {
        ConnectionStatus status = StatusLocked();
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
