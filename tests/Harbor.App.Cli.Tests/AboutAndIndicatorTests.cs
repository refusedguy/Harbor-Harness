using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Harbor.Ui.App.Commands;
using Harbor.Tui.CellForge.Host.Commands;
using Harbor.App.Cli.Update;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Widgets;
using TUnit.Assertions;
using TUnit.Core;
using EngineInput = Harbor.Tui.CellForge.Input;
using RenderKeyCode = Harbor.Ui.Framework.Rendering.Input.KeyCode;
using RenderKeyEvent = Harbor.Ui.Framework.Rendering.Input.KeyEvent;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.Palette;

using Harbor.Ui.App.Shell;
namespace Harbor.App.Cli.Tests;

public class AboutAndIndicatorTests
{
    private static UpdateService PlainService(string? rootPath = null)
    {
        var options = new UpdateOptions(
            CurrentVersion: "0.9.1",
            Rid: "linux-x64",
            InstallDir: rootPath ?? "/tmp/harbor/lib/harbor",
            ScriptPath: null,
            AutoCheckEnabled: false,
            AutoApplyEnabled: false,
            InstallRootEligible: false);
        return new UpdateService(
            new UpdateServiceTests.FakeReleaseClient(),
            new UpdateServiceTests.FakeInstaller(),
            options);
    }

    private static async Task<UpdateService> AvailableServiceAsync(string version = "0.9.2")
    {
        (UpdateOptions options, UpdateServiceTests.TempRoot root) = UpdateServiceTests.MakeOptions(autoApply: false);
        using (root)
        {
            var client = new UpdateServiceTests.FakeReleaseClient
            {
                Release = UpdateServiceTests.Release("v" + version, "harbor-" + options.Rid + ".tar.gz", "SHA256SUMS.txt"),
            };
            var service = new UpdateService(client, new UpdateServiceTests.FakeInstaller(), options);
            await service.CheckNowAsync(CancellationToken.None);
            return service;
        }
    }

    private static async Task<UpdateService> FailingServiceAsync()
    {
        (UpdateOptions options, UpdateServiceTests.TempRoot root) = UpdateServiceTests.MakeOptions(autoApply: false);
        using (root)
        {
            var client = new UpdateServiceTests.FakeReleaseClient { Error = "curl: (6) Could not resolve host" };
            var service = new UpdateService(client, new UpdateServiceTests.FakeInstaller(), options);
            await service.CheckNowAsync(CancellationToken.None);
            return service;
        }
    }

    private static async Task<CommandItem?> CommitAboutItemAsync(ReplTestRig rig, string query)
    {
        PaletteKeys.Type(rig.Runner._palette, query);
        _ = rig.Runner._palette.HandleKey(RenderKeyEvent.Simple(RenderKeyCode.Enter));
        var action = rig.Runner._palette.Controller.TakePendingAction();
        if (action is not CommandPaletteAction.Commit commit)
        {
            return null;
        }

        await rig.Runner._palette.Controller.ExecuteAsync(commit, CancellationToken.None);
        return commit.Item;
    }

    private static void Sync(ReplTestRig rig, int cols, int rows)
    {
        rig.Runner.Shell.Sync(cols, rows);
        rig.Screen.Tree.Solve(cols, rows);
    }

    private static async Task ClickAsync(ReplTestRig rig, int col, int row)
    {
        await rig.Runner.Input.HandleInputAsync(
            EngineInput.InputEvent.FromMouse(new EngineInput.MouseEvent(
                EngineInput.MouseEventType.Press,
                EngineInput.MouseButton.Left,
                col,
                row,
                EngineInput.KeyModifiers.None)),
            CancellationToken.None);
    }

    private static bool Overlaps(Rect a, Rect b) =>
        a.Width > 0 && a.Height > 0 && b.Width > 0 && b.Height > 0
        && a.X < b.Right && a.Right > b.X && a.Y < b.Bottom && a.Bottom > b.Y;

    [Test]
    public async Task About_IsInCtrlPPalette_AndNotOnSlashSurface()
    {
        using var rig = ReplTestRig.Create();
        rig.Runner.Commands.OpenCommandPalette();
        CommandItem? about = rig.Runner._palette.State.Results.SingleOrDefault(i => i.Id == "about");
        await Assert.That(about).IsNotNull();
        await Assert.That(about!.Title).IsEqualTo("About");
        await Assert.That(about.Group).IsEqualTo("App");
        await Assert.That(about.Detail).IsEqualTo("version, install info, and updates");

        SlashCommandDefinition descriptor = SlashCommandCatalog.Find("about")!;
        await Assert.That(descriptor.Allows(CommandSurface.Palette)).IsTrue();
        await Assert.That(descriptor.Allows(CommandSurface.Slash)).IsFalse();
        await Assert.That(descriptor.Scope).IsEqualTo(CommandScope.App);

        rig.Runner.Commands.OpenSlashPalette();
        await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Id == "about")).IsFalse();
    }

    [Test]
    public async Task Slash_About_RedirectsToCtrlP()
    {
        using var rig = ReplTestRig.Create();
        await rig.Runner.Pipeline.SubmitSlashAsync("/about", CancellationToken.None);
        await Assert.That(rig.Runner._palette.State.Visible).IsFalse();
        bool found = false;
        for (int i = rig.Runner._timeline.Count - 1; i >= 0; i--)
        {
            if (rig.Runner._timeline.BlockAt(i) is SystemBlock block
                && block.RawText().Contains("Ctrl+P", StringComparison.OrdinalIgnoreCase)
                && block.RawText().Contains("About", StringComparison.OrdinalIgnoreCase))
            {
                found = true;
                break;
            }
        }

        await Assert.That(found).IsTrue();
    }

    [Test]
    public async Task About_ShowsAppInstallAndUpdateFacts()
    {
        UpdateService service = await AvailableServiceAsync();
        using var rig = ReplTestRig.CreateWithUpdateService(service);
        rig.Runner.Commands.OpenCommandPalette();
        CommandItem aboutItem = rig.Runner._palette.State.Results.Single(i => i.Id == "about");
        await rig.Runner.Commands.ExecutePaletteItemAsync(aboutItem, CancellationToken.None);

        CommandPaletteView palette = rig.Runner._palette;
        await Assert.That(palette.State.Visible).IsTrue();
        await Assert.That(palette.State.CurrentBreadcrumb).IsEqualTo("about");

        IReadOnlyList<CommandItem> items = palette.State.Results;
        string[] titles = items.Select(i => i.Title).ToArray();
        await Assert.That(titles.Any(t => t == "Harbor v" + AppInfo.Version)).IsTrue();
        await Assert.That(titles.Any(t => t == "Harbor Contributors")).IsTrue();
        await Assert.That(titles.Any(t => t == "MIT")).IsTrue();
        await Assert.That(titles.Any(t => t == AppInfo.RepositoryUrl)).IsTrue();
        await Assert.That(titles.Any(t => t == AppInfo.ReleasesUrl)).IsTrue();
        await Assert.That(titles.Any(t => t == AppInfo.InstallSource)).IsTrue();
        await Assert.That(titles.Any(t => t == service.Options.InstallDir)).IsTrue();
        await Assert.That(titles.Any(t => t == service.Options.Rid)).IsTrue();
        await Assert.That(titles.Any(t => t == "Update available · v0.9.2")).IsTrue();
        await Assert.That(titles.Any(t => t == "v0.9.2")).IsTrue();
        await Assert.That(items.Any(i => i.Id == "about:check" && i.Title == "Check for updates now")).IsTrue();
        await Assert.That(items.Any(i => i.Id == "about:update" && i.Title == "Install v0.9.2 now")).IsTrue();
        await Assert.That(items.Any(i => i.Id == "about:error")).IsFalse();

        var buffer = TestRender.Buffer(120, 60);
        palette.Paint(buffer, new Rect(0, 0, 110, 50));
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("Harbor v");
        await Assert.That(art).Contains("Harbor Contributors");
        await Assert.That(art).Contains("MIT");
        await Assert.That(art).Contains("Check for updates now");
    }

    [Test]
    public async Task About_ShowsCheckError()
    {
        using var rig = ReplTestRig.CreateWithUpdateService(await FailingServiceAsync());
        rig.Runner.Commands.OpenCommandPalette();
        CommandItem aboutItem = rig.Runner._palette.State.Results.Single(i => i.Id == "about");
        await rig.Runner.Commands.ExecutePaletteItemAsync(aboutItem, CancellationToken.None);
        await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Title == "Update check failed")).IsTrue();
        await Assert.That(rig.Runner._palette.State.Results.Any(
            i => i.Id == "about:error" && i.Title.Contains("Could not resolve host", StringComparison.Ordinal))).IsTrue();
        await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Id == "about:update")).IsFalse();
    }

    [Test]
    public async Task About_CheckNowAction_RefreshesAvailableRelease()
    {
        (UpdateOptions options, UpdateServiceTests.TempRoot root) = UpdateServiceTests.MakeOptions(autoApply: false);
        using (root)
        {
            var client = new UpdateServiceTests.FakeReleaseClient
            {
                Release = UpdateServiceTests.Release("v0.9.2", "harbor-linux-x64.tar.gz"),
            };
            var service = new UpdateService(client, new UpdateServiceTests.FakeInstaller(), options);
            await service.CheckNowAsync(CancellationToken.None);

            using var rig = ReplTestRig.CreateWithUpdateService(service);
            rig.Runner.Commands.OpenCommandPalette();
            CommandItem aboutItem = rig.Runner._palette.State.Results.Single(i => i.Id == "about");
            await rig.Runner.Commands.ExecutePaletteItemAsync(aboutItem, CancellationToken.None);
            await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Title == "Update available · v0.9.2")).IsTrue();

            client.Release = UpdateServiceTests.Release("v0.9.3", "harbor-linux-x64.tar.gz");
            CommandItem? committed = await CommitAboutItemAsync(rig, "Check for updates now");
            await Assert.That(committed).IsNotNull();
            await Assert.That(committed!.Id).IsEqualTo("about:check");
            await Assert.That(service.Snapshot.LatestVersion).IsEqualTo("0.9.3");
            await Assert.That(rig.Runner._palette.State.Visible).IsTrue();
            await Assert.That(rig.Runner._palette.State.CurrentBreadcrumb).IsEqualTo("about");
            await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Title == "Update available · v0.9.3")).IsTrue();
            await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Title == "Install v0.9.3 now")).IsTrue();
        }
    }

    [Test]
    public async Task About_UpdateAction_RunsInstaller_AndRefreshesToInstalled()
    {
        (UpdateOptions options, UpdateServiceTests.TempRoot root) = UpdateServiceTests.MakeOptions(autoApply: false);
        using (root)
        {
            var client = new UpdateServiceTests.FakeReleaseClient
            {
                Release = UpdateServiceTests.Release("v0.9.2", "harbor-linux-x64.tar.gz"),
            };
            var installer = new UpdateServiceTests.FakeInstaller();
            var service = new UpdateService(client, installer, options);
            await service.CheckNowAsync(CancellationToken.None);

            using var rig = ReplTestRig.CreateWithUpdateService(service);
            rig.Runner.Commands.OpenCommandPalette();
            CommandItem aboutItem = rig.Runner._palette.State.Results.Single(i => i.Id == "about");
            await rig.Runner.Commands.ExecutePaletteItemAsync(aboutItem, CancellationToken.None);

            CommandItem? committed = await CommitAboutItemAsync(rig, "Install v0.9.2");
            await Assert.That(committed).IsNotNull();
            await Assert.That(committed!.Id).IsEqualTo("about:update");
            await Assert.That(installer.Calls).IsEqualTo(1);
            await Assert.That(service.Snapshot.Phase).IsEqualTo(UpdatePhase.Installed);
            await Assert.That(rig.Runner._palette.State.Visible).IsTrue();
            await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Title == "Updated to v0.9.2")).IsTrue();
            await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Id == "about:update")).IsFalse();
        }
    }

    [Test]
    public async Task Indicator_ExpandedSidebar_PaintsRow_HitTestsAndOpensAbout()
    {
        UpdateService service = await AvailableServiceAsync();
        const int cols = 108, rows = 34;
        using var rig = ReplTestRig.CreateWithUpdateService(service, cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        Sync(rig, cols, rows);
        var renderer = new ReplFrameRenderer(rig.Runner);
        await renderer.RenderFrameAsync(CancellationToken.None);
        string art = TestRender.Art(rig.ScreenSession.PaintBuffer);
        await Assert.That(art).Contains("↑ Update available v0.9.2");

        Rect sidebar = rig.Screen.ShellSidebar!.Rect;
        int bottom = sidebar.Bottom - 1;
        ShellSidebarState state = rig.Screen.ShellSidebar.ShellState;
        await Assert.That(state.UpdateVersion).IsEqualTo("0.9.2");
        ShellSidebarHit hit = ShellSidebarView.HitTest(
            sidebar, ShellSidebarDisplayMode.Expanded, state, sidebar.X + 4, bottom);
        await Assert.That(hit.Zone).IsEqualTo(ShellSidebarZone.Update);
        await Assert.That(hit.Id).IsEqualTo("update");
        await Assert.That(hit.NavIndex).IsEqualTo(2 + state.SessionRows.Count);

        await ClickAsync(rig, sidebar.X + 4, bottom);
        await Assert.That(rig.Runner._palette.State.Visible).IsTrue();
        await Assert.That(rig.Runner._palette.State.CurrentBreadcrumb).IsEqualTo("about");
    }

    [Test]
    public async Task Indicator_ExpandedSidebar_HiddenWithoutUpdate_AndIndependentOfHints()
    {
        var state = new ShellSidebarState(UpdateVersion: "0.9.2")
        {
            Sessions = [new ShellSessionRow("s1", "Session one", IsActive: true)],
            Panels = Array.Empty<ShellPanelRow>(),
            Hint = "Sidebar: ↑↓ move · Enter open · Esc back",
            IsFocused = true,
        };
        var rect = new Rect(0, 0, 28, 12);
        string Paint(ShellSidebarState snapshot, ShellChromeConfig config)
        {
            var buffer = TestRender.Buffer(28, 12);
            ShellSidebarView.Paint(buffer, rect, ShellSidebarDisplayMode.Expanded, snapshot, ShellHeaderState.Empty, config);
            return TestRender.Art(buffer);
        }

        string withHints = Paint(state, ShellChromeConfig.Default);
        await Assert.That(withHints).Contains("↑ Update available v0.9.2");
        await Assert.That(withHints).Contains("Sidebar: ↑↓ move");
        ShellSidebarHit hintOnHit = ShellSidebarView.HitTest(
            rect, ShellSidebarDisplayMode.Expanded, state, 4, rect.Bottom - 2, showHints: true);
        await Assert.That(hintOnHit.Zone).IsEqualTo(ShellSidebarZone.Update);

        string hintsOff = Paint(state, ShellChromeConfig.Default with { ShowHints = false });
        await Assert.That(hintsOff).Contains("↑ Update available v0.9.2");
        await Assert.That(hintsOff).DoesNotContain("Sidebar: ↑↓ move");
        ShellSidebarHit hintOffHit = ShellSidebarView.HitTest(
            rect, ShellSidebarDisplayMode.Expanded, state, 4, rect.Bottom - 1, showHints: false);
        await Assert.That(hintOffHit.Zone).IsEqualTo(ShellSidebarZone.Update);

        ShellSidebarState noUpdate = state with { UpdateVersion = null };
        string hidden = Paint(noUpdate, ShellChromeConfig.Default);
        await Assert.That(hidden).DoesNotContain("Update available");
        await Assert.That(ShellSidebarView.HitTest(
            rect, ShellSidebarDisplayMode.Expanded, noUpdate, 4, rect.Bottom - 2).Zone)
            .IsEqualTo(ShellSidebarZone.None);
    }

    [Test]
    public async Task Indicator_Rail_PaintsCenteredBottomUpArrow_AndHitTests()
    {
        var state = new ShellSidebarState(ActiveIcon: "sessions", UpdateVersion: "0.9.2")
        {
            Sessions = Array.Empty<ShellSessionRow>(),
            Panels = Array.Empty<ShellPanelRow>(),
        };
        var rect = new Rect(0, 0, ShellChromeConfig.RailWidth, 24);
        var buffer = TestRender.Buffer(rect.Width, rect.Height);
        ShellSidebarView.Paint(buffer, rect, ShellSidebarDisplayMode.Rail, state, ShellHeaderState.Empty, ShellChromeConfig.Default);
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("↑");

        int centerX = (rect.Width - 1) / 2;
        await Assert.That(UnicodeWidth.Width("↑")).IsEqualTo(1);
        Cell glyph = buffer.Get(centerX, rect.Bottom - 1);
        await Assert.That(glyph.Rune).IsEqualTo('↑');
        await Assert.That(glyph.Width).IsEqualTo(Cell.Narrow);
        await Assert.That(glyph.Style.Fg).IsEqualTo(ChatPalette.Warning);
        await Assert.That((glyph.Style.Attrs & StyleAttr.Bold) != 0).IsTrue();
        await Assert.That(buffer.Get(rect.Right - 1, rect.Bottom - 1).Rune).IsEqualTo('│');

        ShellSidebarHit centerHit = ShellSidebarView.HitTest(
            rect, ShellSidebarDisplayMode.Rail, state, centerX, rect.Bottom - 1);
        await Assert.That(centerHit.Zone).IsEqualTo(ShellSidebarZone.Update);
        await Assert.That(centerHit.Id).IsEqualTo("update");
        ShellSidebarHit leftHit = ShellSidebarView.HitTest(
            rect, ShellSidebarDisplayMode.Rail, state, rect.X, rect.Bottom - 1);
        await Assert.That(leftHit.Zone).IsEqualTo(ShellSidebarZone.Update);
        await Assert.That(ShellSidebarView.HitTest(
            rect, ShellSidebarDisplayMode.Rail, state, rect.Right - 1, rect.Bottom - 1).Zone)
            .IsEqualTo(ShellSidebarZone.None);
        await Assert.That(ShellSidebarView.HitTest(
            rect, ShellSidebarDisplayMode.Rail, state, centerX, rect.Bottom - 2).Zone)
            .IsEqualTo(ShellSidebarZone.None);

        var plainState = state with { UpdateVersion = null };
        var plainBuffer = TestRender.Buffer(rect.Width, rect.Height);
        ShellSidebarView.Paint(plainBuffer, rect, ShellSidebarDisplayMode.Rail, plainState, ShellHeaderState.Empty, ShellChromeConfig.Default);
        await Assert.That(plainBuffer.Get(centerX, rect.Bottom - 1).Rune).IsEqualTo(' ');
        await Assert.That(ShellSidebarView.HitTest(
            rect, ShellSidebarDisplayMode.Rail, plainState, centerX, rect.Bottom - 1).Zone)
            .IsEqualTo(ShellSidebarZone.None);
    }

    [Test]
    public async Task Indicator_RailClick_AndSidebarKeyboardEnter_OpenAbout()
    {
        UpdateService service = await AvailableServiceAsync();
        const int cols = 108, rows = 34;
        using var rig = ReplTestRig.CreateWithUpdateService(service, cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        _ = rig.Runner.SettingsFlow.Controller.Update(UiSettings.Default.WithShellPreset("rail"));
        Sync(rig, cols, rows);
        Rect rail = rig.Screen.ShellSidebar!.Rect;
        await Assert.That(rail.Width).IsEqualTo(5);
        await Assert.That(rig.Screen.ShellSidebar.DisplayMode).IsEqualTo(ShellSidebarDisplayMode.Rail);
        await ClickAsync(rig, rail.X + 2, rail.Bottom - 1);
        await Assert.That(rig.Runner._palette.State.Visible).IsTrue();
        await Assert.That(rig.Runner._palette.State.CurrentBreadcrumb).IsEqualTo("about");
        rig.Runner._palette.Controller.Hide();

        _ = rig.Runner.SettingsFlow.Controller.Update(UiSettings.Default.WithShellPreset("left"));
        Sync(rig, cols, rows);
        ShellSidebarState state = rig.Runner.Shell.BuildSidebarState();
        int updateIndex = 2 + state.SessionRows.Count;
        rig.Runner.Shell.SetSelection(updateIndex);
        bool activated = await rig.Runner.Shell.ActivateSelectionAsync(CancellationToken.None);
        await Assert.That(activated).IsTrue();
        await Assert.That(rig.Runner._palette.State.Visible).IsTrue();
        await Assert.That(rig.Runner._palette.State.CurrentBreadcrumb).IsEqualTo("about");
    }

    [Test]
    public async Task Indicator_HiddenWithoutUpdate_AtAllShellWidths_AndLayoutStaysIntact()
    {
        const int cols = 140, rows = 40;
        using (var rig = ReplTestRig.CreateWithUpdateService(
            PlainService(), cols: cols, rows: rows, shell: ShellChromeConfig.Default))
        {
            Sync(rig, cols, rows);
            await Assert.That(rig.Screen.ShellSidebar!.ShellState.HasUpdate).IsFalse();
            var renderer = new ReplFrameRenderer(rig.Runner);
            await renderer.RenderFrameAsync(CancellationToken.None);
            string art = TestRender.Art(rig.ScreenSession.PaintBuffer);
            await Assert.That(art).DoesNotContain("Update available");
        }

        UpdateService service = await AvailableServiceAsync();
        foreach ((int width, int height) in new[] { (80, 24), (108, 34), (140, 40) })
        {
            using var rig = ReplTestRig.CreateWithUpdateService(service, cols: width, rows: height, shell: ShellChromeConfig.Default);
            Sync(rig, width, height);
            Rect sidebar = rig.Screen.ShellSidebar!.Rect;
            Rect header = rig.Screen.Header!.Rect;
            Rect chat = rig.Screen.Shell.ChatRect;
            if (width < 100)
            {
                await Assert.That(sidebar.Width).IsEqualTo(0);
                await Assert.That(header.Width).IsEqualTo(width);
                await Assert.That(chat.Width).IsEqualTo(width);
            }
            else
            {
                await Assert.That(sidebar.Width).IsEqualTo(28);
                await Assert.That(rig.Screen.ShellSidebar.ShellState.UpdateVersion).IsEqualTo("0.9.2");
                await Assert.That(Overlaps(sidebar, chat)).IsFalse();
                await Assert.That(Overlaps(sidebar, header)).IsFalse();
            }

            if (width == 140)
            {
                await Assert.That(rig.Screen.Sidebar!.IsVisible).IsTrue();
                await Assert.That(rig.Screen.Sidebar.Rect.Width).IsEqualTo(ShellChromeConfig.ContextSidebarWidth);
                await Assert.That(Overlaps(rig.Screen.Sidebar.Rect, sidebar)).IsFalse();
                await Assert.That(Overlaps(rig.Screen.Sidebar.Rect, chat)).IsFalse();
            }
        }
    }
}
