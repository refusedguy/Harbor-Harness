using Harbor.App.Cli.Commands;
using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Harbor.Ipc;
using Harbor.Tui.CellForge.Widgets;
using TUnit.Assertions;
using TUnit.Core;
using Harbor.Ui.App.Settings;

using Harbor.Ui.App.Shell;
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
        await Assert.That(connection.Status).IsEqualTo(ConnectionStatus.Connected);
        await Assert.That(connection.BannerText).IsNull();
        await Assert.That(connection.TakeDisconnectNotice()).IsFalse();
        await Assert.That(connection.TakeReconnectNotice()).IsFalse();

        connection.Apply(ConnectionStatus.Connected);
        await Assert.That(connection.TakeDisconnectNotice()).IsFalse();

        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(60);
        connection.Apply(new ConnectionStatus(ConnectionPhase.Reconnecting, 2, deadline));
        await Assert.That(connection.Status.IsReconnecting).IsTrue();
        await Assert.That(connection.BannerText).Contains("reconnecting in");
        await Assert.That(connection.BannerText).Contains("attempt 2");
        await Assert.That(connection.TakeDisconnectNotice()).IsTrue();
        await Assert.That(connection.TakeDisconnectNotice()).IsFalse();
        await Assert.That(connection.TakeReconnectNotice()).IsFalse();

        connection.Apply(new ConnectionStatus(ConnectionPhase.Reconnecting, 3, deadline));
        await Assert.That(connection.BannerText).Contains("attempt 3");
        await Assert.That(connection.TakeDisconnectNotice()).IsFalse()
            .Because("a second status in the same reconnecting phase must not re-arm the lost notice");

        connection.Apply(ConnectionStatus.Connected);
        await Assert.That(connection.Status).IsEqualTo(ConnectionStatus.Connected);
        await Assert.That(connection.BannerText).IsNull();
        await Assert.That(connection.TakeReconnectNotice()).IsTrue();
        await Assert.That(connection.TakeReconnectNotice()).IsFalse();
        await Assert.That(connection.TakeDisconnectNotice()).IsFalse();

        connection.Apply(ConnectionStatus.Connected);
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

    [Test]
    public async Task Runner_OwnsRendererFrameActionsAndContextWindowLookup()
    {
        using var rig = ReplTestRig.Create();
        ReplFrameRenderer renderer = rig.Runner.Renderer;
        await Assert.That(rig.Runner.Renderer).IsSameReferenceAs(renderer);

        int ran = 0;
        Task posted = rig.Runner.PostFrameActionAsync(
            _ =>
            {
                ran++;
                return Task.CompletedTask;
            },
            CancellationToken.None);
        await Assert.That(ran).IsEqualTo(0);
        await rig.Runner.DrainFrameActionsAsync(CancellationToken.None);
        await posted;
        await Assert.That(ran).IsEqualTo(1);

        int window = await rig.Runner.ResolveContextWindowAsync("missing", "missing-model", CancellationToken.None);
        await Assert.That(window).IsEqualTo(0);
    }

    [Test]
    public async Task ThemeController_OwnsThemeSourcesAndReloadLine()
    {
        using var rig = ReplTestRig.Create();
        ReplThemeController theme = rig.Runner.Theme;
        await Assert.That(rig.Runner.Theme).IsSameReferenceAs(theme);
        await Assert.That(theme.TakeReloadLine()).IsNull();
        await Assert.That(theme.TakeReloadLine()).IsNull();
    }

    [Test]
    public async Task WelcomePresenter_OwnsStartupPreparation()
    {
        using var rig = ReplTestRig.Create();
        await rig.Runner.Welcome.PrepareStartupAsync();
        string model = $"{rig.SessionModel.ProviderId}/{rig.SessionModel.Model}";
        await Assert.That(rig.Status.Model).IsEqualTo(model);
        await Assert.That(rig.Screen.Timeline.Welcome.Enabled).IsTrue();
        await Assert.That(rig.Screen.Timeline.Welcome.ModelLine).IsEqualTo("model: " + model);
    }

    [Test]
    public async Task ShellCoordinator_OwnsSidebarResizePolicy()
    {
        using var rig = ReplTestRig.Create(cols: 120, rows: 40);
        rig.Runner.Shell.ApplySidebarResizePolicy(120);
        rig.Runner.Shell.ApplySidebarResizePolicy(121);
        rig.Runner.Shell.ApplySidebarResizePolicy(121);
        await Assert.That(rig.Screen.Sidebar).IsNotNull();
    }
}
