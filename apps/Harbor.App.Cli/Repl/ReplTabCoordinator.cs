using System.Collections.Immutable;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.App.Cli.Repl.Commands;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Widgets;
using UIR = Harbor.Ui.Framework.Rendering;

using Harbor.Ui.App.State;
namespace Harbor.App.Cli.Repl;

/// <summary>
///     Owns the CellForge REPL's session-tab lifecycle: wiring the strip's
///     dispatch sink, running the session-switch effects a tab transition emits,
///     recovering from closing the last tab, and the tab context menu. The tab
///     state itself stays in <see cref="UiStore" />; this owner performs the host
///     operations around it.
/// </summary>
internal sealed class ReplTabCoordinator(CellForgeReplRunner host, ISessionStore? sessionStore)
{
    private readonly ReplTabEffectRunner _effects = new(
        id => host.Sessions.SwitchToSessionAsync(id, CancellationToken.None),
        () => host.Sessions.OpenSessionsPalette(),
        ex => CellForgeReplRunnerLog.TabStripEffectFailed(host.Log, ex));
    private TabContextMenu? _contextMenu;
    private TabContextMenuLayer? _contextMenuLayer;

    /// <summary>Right-click menu for a session tab (Close / Close others / Close all).</summary>
    internal TabContextMenu ContextMenu => _contextMenu ??= new TabContextMenu();

    /// <summary>Overlay layer that paints the tab context menu.</summary>
    internal TabContextMenuLayer ContextMenuLayer =>
        _contextMenuLayer ??= new TabContextMenuLayer(ContextMenu);

    /// <summary>Wire the tab strip's click sink; idempotent per coordinator.</summary>
    internal void WireScreenActions()
    {
        SessionTabStripPanel? tabs = host.Screen.Tabs;
        if (tabs is not null)
        {
            tabs.Dispatch = Dispatch;
        }
    }

    /// <summary>Dispatch a tab/session message and run any session-switch effect it emits.</summary>
    internal void Dispatch(HarborAppMsg msg)
    {
        int tabsBefore = host._replStore.State.Chat.TabStrip.Tabs.Length;
        HarborEffect effect = host._replStore.Dispatch(msg);
        RunEffect(effect);
        HandleTabStripAfterMutation(tabsBefore);
        host._wake.Writer.TryWrite(null);
    }

    /// <summary>Keep a closed last tab from leaving an empty workspace behind.</summary>
    internal void HandleTabStripAfterMutation(int tabsBefore)
    {
        if (tabsBefore > 0 && host._replStore.State.Chat.TabStrip.Tabs.Length == 0)
        {
            RecoverFromLastTabClosed();
        }
    }

    private void RecoverFromLastTabClosed()
    {
        if (host.Agent.IsRunning())
        {
            RestoreCurrentSessionTab();
            host.Bridge.AppendSystemLine("⚠ Cannot close the last session while running");
            host._wake.Writer.TryWrite(null);
            return;
        }

        if (sessionStore is null)
        {
            RestoreCurrentSessionTab();
            host.Bridge.AppendSystemLine("⇄ session storage unavailable — keeping the current session");
            host._wake.Writer.TryWrite(null);
            return;
        }

        TaskFireAndForget.Forget(
            RecoverToFreshSessionAsync(),
            ex => CellForgeReplRunnerLog.TabStripEffectFailed(host.Log, ex));
    }

    private async Task RecoverToFreshSessionAsync()
    {
        await new NewSessionCommand()
            .ExecuteAsync(new ReplCommandContext(host, "new"), CancellationToken.None)
            .ConfigureAwait(false);
        if (host._replStore.State.Chat.TabStrip.Tabs.Length == 0)
        {
            RestoreCurrentSessionTab();
            host._wake.Writer.TryWrite(null);
        }
    }

    private void RestoreCurrentSessionTab()
    {
        // Ignore OpenTab's ActivateSession effect: this session is already
        // bound, so switching would only announce a no-op.
        _ = host._replStore.Dispatch(new HarborAppMsg.OpenTab(
            new SessionTab(
                SessionId.Create(host.SessionModel.Id),
                SessionTabLabel.Format(host.SessionModel.Id, host.SessionModel.Directory),
                WorkingDirectory: host.SessionModel.Directory)));
    }

    internal void RunEffect(HarborEffect effect)
    {
        if (effect is HarborEffect.ActivateSession or HarborEffect.RequestOpenSession)
        {
            _effects.Run(effect);
        }
    }

    /// <summary>Close the focused tab (leader chord / command path).</summary>
    internal void CloseFocusedTab()
    {
        if (host._replStore.State.Chat.TabStrip.ActiveTabId is { } active)
        {
            Dispatch(new HarborAppMsg.CloseTab(active));
        }
    }

    /// <summary>Close every tab except the focused one (leader chord path).</summary>
    internal void CloseOtherTabs()
    {
        if (host._replStore.State.Chat.TabStrip.ActiveTabId is { } active)
        {
            Dispatch(new HarborAppMsg.CloseOtherTabs(active));
        }
    }

    /// <summary>
    ///     Opens the session-tab context menu when the pointer is over a tab in
    ///     the top strip, expanded sidebar row, or legacy tab strip.
    /// </summary>
    internal bool TryOpenContextMenu(in MouseEvent mouse)
    {
        if (!host.Screen.Shell.SupportsShell && host.Screen.Tabs is { } legacyTabs)
        {
            UIR.Rect legacyRect = legacyTabs.Rect;
            if (legacyRect.Width > 0
                && legacyRect.Height > 0
                && legacyRect.Contains(mouse.Column, mouse.Row)
                && legacyTabs.HitTest(mouse.Column - legacyRect.X) is var tabIndex
                && tabIndex >= 0
                && tabIndex < legacyTabs.Strip.Tabs.Length)
            {
                ContextMenu.Show(
                    legacyTabs.Strip.Tabs[tabIndex].SessionId.Value,
                    mouse.Column,
                    mouse.Row);
                return true;
            }
        }

        if (!host.Screen.Shell.SupportsShell)
        {
            return false;
        }

        if (host.Screen.Header is { IsVisible: true } header
            && header.Rect.Width > 0
            && header.Rect.Contains(mouse.Column, mouse.Row))
        {
            ShellSidebarHit hit = ShellSidebarView.HitTestHeader(
                header.Rect, header.HeaderState, mouse.Column, mouse.Row);
            if ((hit.Zone is ShellSidebarZone.Session or ShellSidebarZone.SessionClose)
                && hit.Id.Length > 0)
            {
                ContextMenu.Show(hit.Id, mouse.Column, mouse.Row);
                return true;
            }
        }

        if (host.Screen.ShellSidebar is { IsVisible: true } sidebar
            && sidebar.Rect.Width > 0
            && sidebar.Rect.Contains(mouse.Column, mouse.Row))
        {
            ShellSidebarHit hit = ShellSidebarView.HitTest(
                sidebar.Rect,
                sidebar.DisplayMode,
                sidebar.ShellState,
                mouse.Column,
                mouse.Row,
                host.Screen.Shell.Config.ShowHints,
                host.Screen.Shell.Config.Side);
            if ((hit.Zone is ShellSidebarZone.Session or ShellSidebarZone.SessionClose)
                && hit.Id.Length > 0
                && IsOpenTab(hit.Id))
            {
                ContextMenu.Show(hit.Id, mouse.Column, mouse.Row);
                return true;
            }
        }

        return false;
    }

    internal bool IsOpenTab(string sessionId)
    {
        ImmutableArray<SessionTab> tabs = host._replStore.State.Chat.TabStrip.Tabs;
        for (int i = 0; i < tabs.Length; i++)
        {
            if (string.Equals(tabs[i].SessionId.Value, sessionId, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Runs a chosen tab context-menu action against the tab strip.</summary>
    internal void ExecuteContextAction(TabContextAction action)
    {
        string sessionId = ContextMenu.TargetSessionId;
        ContextMenu.Hide();
        if (sessionId.Length == 0)
        {
            return;
        }

        switch (action)
        {
            case TabContextAction.Close:
                Dispatch(new HarborAppMsg.CloseTab(SessionId.Create(sessionId)));
                break;
            case TabContextAction.CloseOthers:
                Dispatch(new HarborAppMsg.CloseOtherTabs(SessionId.Create(sessionId)));
                break;
            case TabContextAction.CloseAll:
                Dispatch(new HarborAppMsg.CloseAllTabs());
                break;
        }

        host._replStore.DamageAll();
        host._wake.Writer.TryWrite(null);
    }
}
