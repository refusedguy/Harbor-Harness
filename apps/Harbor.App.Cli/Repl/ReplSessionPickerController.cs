using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Tools;
using Harbor.Tui.CellForge.Widgets;

namespace Harbor.App.Cli.Repl;

/// <summary>
///     Owns the grouped session picker: lazy overlay/layer creation, the
///     session action callbacks, show/update/notice/preview/hide effects, and
///     the pinned-session set shared with the shell sidebar.
/// </summary>
internal sealed class ReplSessionPickerController(CellForgeReplRunner host)
{
    private SessionPickerOverlay? _overlay;
    private SessionPickerOverlayLayer? _layer;
    private readonly HashSet<string> _pinnedSessionIds = new(StringComparer.Ordinal);

    /// <summary>Grouped-by-project session picker overlay.</summary>
    internal SessionPickerOverlay Overlay => _overlay ??= CreateOverlay();

    /// <summary>Overlay layer that paints the session picker.</summary>
    internal SessionPickerOverlayLayer Layer => _layer ??= new SessionPickerOverlayLayer(Overlay);

    /// <summary>True while the session picker is open.</summary>
    internal bool Visible => Overlay.Visible;

    private SessionPickerOverlay CreateOverlay()
    {
        var picker = new SessionPickerOverlay { ShowHints = host.SettingsFlow.Current.Hints };
        picker.OnOpen = entry => TaskFireAndForget.Forget(
            host.Sessions.SwitchToSessionAsync(entry.SessionId, CancellationToken.None),
            ex => CellForgeReplRunnerLog.SessionPickerOpenFailed(host.Log, ex));
        picker.OnRename = (entry, title) => TaskFireAndForget.Forget(
            host.Sessions.RenameSessionAsync(entry.SessionId, title, CancellationToken.None),
            ex => CellForgeReplRunnerLog.SessionPickerOpenFailed(host.Log, ex));
        picker.OnDelete = entry => TaskFireAndForget.Forget(
            host.Sessions.DeleteSessionAsync(entry, CancellationToken.None),
            ex => CellForgeReplRunnerLog.SessionPickerOpenFailed(host.Log, ex));
        picker.OnNew = () => TaskFireAndForget.Forget(
            host.Sessions.CreateSessionFromPickerAsync(CancellationToken.None),
            ex => CellForgeReplRunnerLog.SessionPickerOpenFailed(host.Log, ex));
        picker.OnRetry = () => TaskFireAndForget.Forget(
            host.Sessions.TryOpenSessionPickerAsync(CancellationToken.None),
            ex => CellForgeReplRunnerLog.SessionPickerOpenFailed(host.Log, ex));
        picker.OnPreviewRequested = entry => TaskFireAndForget.Forget(
            host.Sessions.LoadSessionPreviewAsync(entry, CancellationToken.None),
            ex => CellForgeReplRunnerLog.SessionPickerOpenFailed(host.Log, ex));
        picker.OnPin = entry =>
        {
            TogglePin(entry.SessionId);
            host._replStore.DamageAll();
            host._wake.Writer.TryWrite(null);
        };
        return picker;
    }

    internal void SetShowHints(bool showHints)
    {
        if (_overlay is not null)
        {
            _overlay.ShowHints = showHints;
        }
    }

    internal bool IsPinned(string sessionId) => _pinnedSessionIds.Contains(sessionId);

    internal void TogglePin(string sessionId)
    {
        if (string.IsNullOrEmpty(sessionId))
        {
            return;
        }

        if (!_pinnedSessionIds.Remove(sessionId))
        {
            _pinnedSessionIds.Add(sessionId);
        }
    }

    internal void ShowLoading()
    {
        host._palette.Model.Hide();
        Overlay.State.CurrentProjectDirectory = host.SessionModel.Directory ?? string.Empty;
        Overlay.State.AgentBusy = host.Agent.IsRunning();
        Overlay.ShowLoading();
        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);
    }

    internal void ShowError(string error)
    {
        host._palette.Model.Hide();
        Overlay.State.CurrentProjectDirectory = host.SessionModel.Directory ?? string.Empty;
        Overlay.State.AgentBusy = host.Agent.IsRunning();
        Overlay.ShowError(error);
        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);
    }

    internal void Show(IReadOnlyList<SessionPickerEntry> entries)
    {
        host._palette.Model.Hide();
        Overlay.State.CurrentProjectDirectory = host.SessionModel.Directory ?? string.Empty;
        Overlay.State.AgentBusy = host.Agent.IsRunning();
        if (Overlay.Visible && !Overlay.State.IsLoading && !Overlay.State.IsError)
        {
            Overlay.State.UpdateEntries(entries);
        }
        else
        {
            Overlay.Show(entries);
        }

        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);
    }

    internal void UpdateEntries(IReadOnlyList<SessionPickerEntry> entries)
    {
        Overlay.State.UpdateEntries(entries);
        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);
    }

    internal void SetNotice(string notice)
    {
        Overlay.State.SetNotice(notice);
        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);
    }

    internal void UpdatePreview(string sessionId, int messageCount, string recentPrompt)
    {
        Overlay.State.UpdateEntryPreview(sessionId, messageCount, recentPrompt);
        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);
    }

    internal void Hide()
    {
        if (!Overlay.Visible)
        {
            return;
        }

        Overlay.Hide();
        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);
    }
}
