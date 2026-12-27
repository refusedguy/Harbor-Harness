using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;
using Harbor.App.Cli.Repl.Commands;
using Harbor.Ipc;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.SessionPicker;

namespace Harbor.App.Cli.Repl;

/// <summary>
///     Thin CellForge adapter over the renderer-neutral sessions picker
///     controller: lazy overlay/layer creation, host context sync and repaint
///     wake. Session I/O lives in <see cref="SessionPickerController" />.
/// </summary>
internal sealed class ReplSessionPickerController(CellForgeReplRunner host)
{
    private SessionPickerOverlay? _overlay;
    private SessionPickerOverlayLayer? _layer;
    private SessionPickerController? _controller;

    /// <summary>Renderer-neutral sessions picker controller.</summary>
    internal SessionPickerController Controller => _controller ??= CreateController();

    /// <summary>Grouped-by-project session picker overlay.</summary>
    internal SessionPickerOverlay Overlay => _overlay ??= CreateOverlay();

    /// <summary>Overlay layer that paints the session picker.</summary>
    internal SessionPickerOverlayLayer Layer => _layer ??= new SessionPickerOverlayLayer(Overlay);

    /// <summary>True while the session picker is open.</summary>
    internal bool Visible => Overlay.Visible;

    private SessionPickerController CreateController()
    {
        ISessionStore? store = ((ITuiCommandSurface)host).SessionStore;
        IHarborSessionClient? client = store is not null
            ? new SessionStoreHarborSessionClient(store)
            : null;
        return new SessionPickerController(
            client,
            host._replStore,
            openSession: (sessionId, ct) => host.Sessions.SwitchToSessionAsync(sessionId, ct),
            createNewSession: ct => host.Sessions.CreateSessionFromPickerAsync(ct),
            sessionRenamed: ApplyRenamedSession,
            changed: NotifyChanged,
            pinChanged: _ => NotifyChanged(),
            sessionsListed: sessions => host.Sessions.RememberListedSessions(sessions),
            logger: host.Log);
    }

    private SessionPickerOverlay CreateOverlay()
    {
        return new SessionPickerOverlay(Controller.State)
        {
            ShowHints = host.SettingsFlow.Current.Hints,
        };
    }

    private void NotifyChanged()
    {
        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);
    }

    private void ApplyRenamedSession(Session updated)
    {
        host.SessionModel = updated;
        if (host.Screen.Sidebar is { } sidebar)
        {
            sidebar.State = sidebar.State with { SessionTitle = updated.Title };
        }

        host.ApplySessionTitle();
    }

    /// <summary>Copies live host session context into the app-owned picker state.</summary>
    internal void SyncHostContext()
    {
        SessionPickerUiState state = Controller.State;
        state.CurrentProjectDirectory = host.SessionModel.Directory ?? string.Empty;
        state.ActiveSessionId = host.SessionModel.Id;
        state.AgentBusy = host.Agent.IsRunning();
        state.AwaitingApproval = host.IsAwaitingApproval;
    }

    internal void SetShowHints(bool showHints)
    {
        if (_overlay is not null)
        {
            _overlay.ShowHints = showHints;
        }
    }

    internal bool IsPinned(string sessionId) => Controller.IsPinned(sessionId);

    internal void TogglePin(string sessionId) => _ = Controller.TogglePinned(sessionId);

    internal Task<bool> OpenAsync(CancellationToken ct)
    {
        host._palette.Controller.Hide();
        SyncHostContext();
        return Controller.OpenAsync(ct);
    }

    internal void ShowLoading()
    {
        host._palette.Controller.Hide();
        SyncHostContext();
        Controller.ShowLoading();
    }

    internal void ShowError(string error)
    {
        host._palette.Controller.Hide();
        SyncHostContext();
        Controller.ShowError(error);
    }

    internal void Show(IReadOnlyList<SessionPickerEntry> entries)
    {
        host._palette.Controller.Hide();
        SyncHostContext();
        Controller.Show(entries);
    }

    internal void UpdateEntries(IReadOnlyList<SessionPickerEntry> entries)
    {
        Controller.UpdateEntries(entries);
    }

    internal void SetNotice(string notice)
    {
        Controller.SetNotice(notice);
    }

    internal void UpdatePreview(string sessionId, int messageCount, string recentPrompt)
    {
        Controller.UpdatePreview(sessionId, messageCount, recentPrompt);
    }

    internal void Hide()
    {
        if (!Visible)
        {
            return;
        }

        Controller.Hide();
    }
}
