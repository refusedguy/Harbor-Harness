using Harbor.App.Cli.Commands;
using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Widgets;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     WP3e: the runner-core owners extracted from <see cref="CellForgeReplRunner" />
///     keep their state and invariants: <see cref="ReplShellCoordinator" /> owns
///     shell sidebar/chrome interaction state, <see cref="ReplConnectionMonitor" />
///     owns edge-triggered reconnect notices and banner text, and
///     <see cref="SessionSwitchManager" /> owns per-session scroll offsets.
/// </summary>
public class ReplRunnerCoreOwnershipTests
{
    [Test]
    public async Task ShellCoordinator_OwnsInteractionStateAndSettingsApply()
    {
        using var rig = ReplTestRig.Create(shell: ShellChromeConfig.Default);
        ReplShellCoordinator shell = rig.Runner.Shell;
        await Assert.That(rig.Runner.Shell).IsSameReferenceAs(shell);

        _ = rig.Runner.SettingsFlow.Controller.Update(UiSettings.Default with { Sidebar = SidebarMode.Rail });
        await Assert.That(rig.Screen.Shell.Config.Mode).IsEqualTo(SidebarMode.Rail);
        await Assert.That(rig.Screen.Shell.Collapsed).IsTrue();
        _ = rig.Runner.SettingsFlow.Controller.Update(UiSettings.Default with { Sidebar = SidebarMode.Always });
        await Assert.That(rig.Screen.Shell.Config.Mode).IsEqualTo(SidebarMode.Always);
        await Assert.That(rig.Screen.Shell.Collapsed).IsFalse();

        shell.BeginSearch();
        shell.SearchAppend('a');
        shell.SearchAppend('b');
        ShellSidebarState search = shell.BuildSidebarState();
        await Assert.That(search.IsFocused).IsTrue();
        await Assert.That(search.SearchFocused).IsTrue();
        await Assert.That(search.Query).IsEqualTo("ab");
        await Assert.That(search.SelectedIndex).IsEqualTo(2);
        await Assert.That(search.Hint).IsEqualTo("Search sessions: type to filter · Esc clear");
        await Assert.That(search.ActiveIcon).IsEqualTo("search");

        shell.MoveSelection(1);
        ShellSidebarState moved = shell.BuildSidebarState();
        await Assert.That(moved.SelectedIndex).IsGreaterThanOrEqualTo(0);

        shell.ExitFocus();
        ShellSidebarState exited = shell.BuildSidebarState();
        await Assert.That(exited.IsFocused).IsFalse();
        await Assert.That(exited.SearchFocused).IsFalse();
        await Assert.That(exited.Query).IsEmpty();
        await Assert.That(exited.SelectedIndex).IsEqualTo(-1);
        await Assert.That(exited.Hint).IsEmpty();
        await Assert.That(exited.ActiveIcon).IsEqualTo("sessions");
    }

    [Test]
    public async Task ConnectionMonitor_OwnsEdgeTriggeredNoticesAndBannerText()
    {
        using var rig = ReplTestRig.Create();
        ReplConnectionMonitor connection = rig.Runner.Connection;
        await Assert.That(rig.Runner.Connection).IsSameReferenceAs(connection);
        await Assert.That(connection.Status).IsEqualTo(ReconnectStatus.Connected);
        await Assert.That(connection.BannerText).IsNull();
        await Assert.That(connection.TakeDisconnectNotice()).IsFalse();
        await Assert.That(connection.TakeReconnectNotice()).IsFalse();

        connection.Apply(ReconnectStatus.Connected);
        await Assert.That(connection.TakeDisconnectNotice()).IsFalse();

        long deadline = Environment.TickCount64 + 60_000;
        connection.Apply(new ReconnectStatus(ReconnectPhase.Reconnecting, 2, deadline));
        await Assert.That(connection.Status.IsReconnecting).IsTrue();
        await Assert.That(connection.BannerText).Contains("reconnecting in");
        await Assert.That(connection.BannerText).Contains("attempt 2");
        await Assert.That(connection.TakeDisconnectNotice()).IsTrue();
        await Assert.That(connection.TakeDisconnectNotice()).IsFalse();
        await Assert.That(connection.TakeReconnectNotice()).IsFalse();

        connection.Apply(new ReconnectStatus(ReconnectPhase.Reconnecting, 3, deadline));
        await Assert.That(connection.BannerText).Contains("attempt 3");
        await Assert.That(connection.TakeDisconnectNotice()).IsFalse()
            .Because("a second status in the same reconnecting phase must not re-arm the lost notice");

        connection.Apply(ReconnectStatus.Connected);
        await Assert.That(connection.Status).IsEqualTo(ReconnectStatus.Connected);
        await Assert.That(connection.BannerText).IsNull();
        await Assert.That(connection.TakeReconnectNotice()).IsTrue();
        await Assert.That(connection.TakeReconnectNotice()).IsFalse();
        await Assert.That(connection.TakeDisconnectNotice()).IsFalse();

        connection.Apply(ReconnectStatus.Connected);
        await Assert.That(connection.TakeReconnectNotice()).IsFalse();
    }

    [Test]
    public async Task SessionSwitchManager_OwnsPerSessionScrollOffsets()
    {
        using var rig = ReplTestRig.Create();
        SessionSwitchManager sessions = rig.Runner.Sessions;
        await Assert.That(rig.Runner.Sessions).IsSameReferenceAs(sessions);
        await Assert.That(sessions.RecallScroll("missing")).IsEqualTo(0);

        sessions.RememberScroll("alpha", 3);
        sessions.RememberScroll("beta", 9);
        sessions.RememberScroll("beta", -4);
        await Assert.That(sessions.RecallScroll("alpha")).IsEqualTo(3);
        await Assert.That(sessions.RecallScroll("beta")).IsEqualTo(0);

        sessions.RememberScroll("alpha", 12);
        await Assert.That(sessions.RecallScroll("alpha")).IsEqualTo(12);
        await Assert.That(sessions.RecallScroll("missing")).IsEqualTo(0);
    }
}
