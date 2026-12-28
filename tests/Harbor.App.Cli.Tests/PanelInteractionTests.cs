using System.Text;
using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Harbor.Tui.CellForge.Host.Commands;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Diagnostics;
using Harbor.Ui.App.Panels;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Panels;
using Microsoft.Extensions.Logging;
using TUnit.Assertions;
using TUnit.Core;
using RenderKeyEvent = Harbor.Ui.Framework.Rendering.Input.KeyEvent;
using RenderKeyEventType = Harbor.Ui.Framework.Rendering.Input.KeyEventType;
using RenderKeyCode = Harbor.Ui.Framework.Rendering.Input.KeyCode;
using RenderKeyModifiers = Harbor.Ui.Framework.Rendering.Input.KeyModifiers;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.Shell;
namespace Harbor.App.Cli.Tests;

/// <summary>
///     PR6 panel interaction contract: the sidebar, Ctrl+P palette and
///     <c>/panels</c> list all derive their rows from the live
///     <c>IPanelRegistry</c>; panel rows are real providers (Tools/Terminal
///     included); Ctrl+Shift+D toggles the dock/page and closing returns focus
///     to the composer.
/// </summary>
public class PanelInteractionTests
{
    private static RenderKeyEvent Key(char c, RenderKeyModifiers mods = RenderKeyModifiers.None) =>
        new(RenderKeyCode.Char, new Rune(c), mods, RenderKeyEventType.Press, false);

    private static RenderKeyEvent KeyCode(RenderKeyCode code) =>
        new(code, default, RenderKeyModifiers.None, RenderKeyEventType.Press, false);

    private static void Sync(ReplTestRig rig, int cols, int rows)
    {
        rig.Runner.Shell.Sync(cols, rows);
        rig.Runner.Panels.SyncPanelDock();
        rig.Screen.Tree.Solve(cols, rows);
    }

    [Test]
    public async Task PanelRows_PaletteAndSlashPanels_AllComeFromRegistry_SidebarStaysSessionsOnly()
    {
        const int cols = 108, rows = 34;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        Sync(rig, cols, rows);

        var providers = rig.Runner.Panels.Registry.All;
        var expected = providers.ToDictionary(p => p.Id, p => p.Title, StringComparer.Ordinal);

        ShellSidebarState sidebar = rig.Runner.Shell.BuildSidebarState();
        await Assert.That(sidebar.PanelRows.Count).IsEqualTo(0);
        var sidebarArt = new StringBuilder();
        var sidebarBuffer = TestRender.Buffer(cols, rows);
        ShellSidebarView.Paint(
            sidebarBuffer,
            rig.Screen.ShellSidebar!.Rect,
            rig.Screen.ShellSidebar.DisplayMode,
            sidebar,
            ShellHeaderState.Empty,
            ShellChromeConfig.Default);
        sidebarArt.Append(TestRender.Art(sidebarBuffer));
        await Assert.That(sidebarArt.ToString()).DoesNotContain("Panels");

        rig.Runner.Commands.OpenCommandPalette();
        var paletteRows = rig.Runner._palette.State.Results
            .Where(i => i.Id.StartsWith(ReplCommandHost.PanelItemPrefix, StringComparison.Ordinal))
            .ToList();
        await Assert.That(paletteRows.Count).IsEqualTo(providers.Count);
        foreach (var row in paletteRows)
        {
            string id = row.Id[ReplCommandHost.PanelItemPrefix.Length..];
            await Assert.That(expected.ContainsKey(id)).IsTrue();
            await Assert.That(row.Title).IsEqualTo(expected[id]);
        }

        await new PanelsCommand().ExecuteAsync(new TuiCommandContext(rig.Runner, "panels"), CancellationToken.None);
        await Assert.That(rig.Runner._palette.State.Results.Length).IsEqualTo(providers.Count);
        foreach (var row in rig.Runner._palette.State.Results)
        {
            await Assert.That(expected.ContainsKey(row.Id)).IsTrue();
            await Assert.That(row.Title).IsEqualTo(expected[row.Id]);
            await Assert.That(row.Detail).Contains("closed");
        }
    }

    [Test]
    public async Task ToolsAndTerminal_AreRealRegisteredPanels_ThatOpenAndPaint()
    {
        const int cols = 108, rows = 34;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        Sync(rig, cols, rows);

        await Assert.That(rig.Runner.Panels.Registry.Get("tools")).IsNotNull();
        await Assert.That(rig.Runner.Panels.Registry.Get("terminal")).IsNotNull();

        rig.Runner.Panels.OpenShellPanel("tools", toggle: true);
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["tools"]).IsEqualTo(TuiPanelState.Focused);
        var renderer = new ReplFrameRenderer(rig.Runner);
        await renderer.RenderFrameAsync(CancellationToken.None);
        await Assert.That(TestRender.Art(rig.ScreenSession.PaintBuffer)).Contains("No tool calls yet.");

        rig.Runner.Panels.OpenShellPanel("terminal", toggle: true);
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["terminal"]).IsEqualTo(TuiPanelState.Focused);
        await renderer.RenderFrameAsync(CancellationToken.None);
        await Assert.That(TestRender.Art(rig.ScreenSession.PaintBuffer)).Contains("No live terminal session.");

        rig.Runner.Panels.OpenShellPanel("terminal", toggle: true);
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["terminal"]).IsEqualTo(TuiPanelState.Hidden);
    }

    [Test]
    public async Task ShellPanels_UseHostWiredDiagnosticsAndFileTreeLoader()
    {
        const int cols = 108, rows = 34;
        var diagnostics = new InMemoryDiagnosticsPanel();
        diagnostics.Log(LogLevel.Warning, "Harbor.Test", "wired");
        var loader = new RecordingFileTreeLoader();
        using var rig = ReplTestRig.Create(
            cols: cols, rows: rows, shell: ShellChromeConfig.Default,
            diagnostics: diagnostics, panelData: loader);
        Sync(rig, cols, rows);
        var renderer = new ReplFrameRenderer(rig.Runner);

        rig.Runner.Panels.OpenShellPanel("logs", toggle: true);
        Sync(rig, cols, rows);
        await renderer.RenderFrameAsync(CancellationToken.None);
        await Assert.That(TestRender.Art(rig.ScreenSession.PaintBuffer)).Contains("wired");
        await Assert.That(TestRender.Art(rig.ScreenSession.PaintBuffer)).DoesNotContain("not registered");

        rig.Runner.Panels.OpenShellPanel("file-tree", toggle: true);
        Sync(rig, cols, rows);
        await renderer.RenderFrameAsync(CancellationToken.None);
        string art = TestRender.Art(rig.ScreenSession.PaintBuffer);
        await Assert.That(art).Contains("File Tree");
        await Assert.That(art).DoesNotContain("Directory loader unavailable.");
        await Assert.That(loader.Requests.Any(r => r.PanelId == "file-tree")).IsTrue();
    }

    private sealed class RecordingFileTreeLoader : IPanelDataGateway
    {
        public List<(string PanelId, string Directory)> Requests { get; } = [];

        public int InFlightCount => 0;

        public Task<CSharpFunctionalExtensions.Result<Harbor.Ipc.PanelDataResult>> QueryPanelDataAsync(
            Harbor.Ipc.PanelDataQuery query, CancellationToken ct = default) =>
            Harbor.Ipc.HarborClientErrors.UnsupportedAsync<Harbor.Ipc.PanelDataResult>(nameof(QueryPanelDataAsync));

        public void RequestFileTree(string panelId, string directory, HarborUiStore? store) =>
            Requests.Add((panelId, directory));

        public void CancelPanelLoad(string panelId)
        {
        }
    }

    [Test]
    public async Task CtrlShiftD_OpensFocusedPanel_AndEscClosesPanelInsteadOfQuitting()
    {
        const int cols = 108, rows = 34;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        Sync(rig, cols, rows);

        RenderKeyEvent toggle = Key('D', RenderKeyModifiers.Ctrl | RenderKeyModifiers.Shift);
        await rig.Runner.Input.HandleKeyAsync(toggle, CancellationToken.None);
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"]).IsEqualTo(TuiPanelState.Focused);
        await Assert.That(rig.Screen.Shell.PageActive).IsFalse();
        await Assert.That(rig.Runner.Panels.ShellPanelFocused).IsTrue();
        await Assert.That(rig.Screen.Status.ShellHint).Contains("Panel focused: Diagnostics");
        await Assert.That(rig.Screen.Status.ShellHint).Contains("Esc close");

        // Esc closes the focused panel and keeps the app alive.
        await rig.Runner.Input.HandleKeyAsync(KeyCode(RenderKeyCode.Escape), CancellationToken.None);
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"]).IsEqualTo(TuiPanelState.Hidden);
        await Assert.That(rig.Runner._replStore.State.Ui.FocusedPanelId).IsNull();
        await Assert.That(rig.Runner.Panels.ShellPanelFocused).IsFalse();
        await Assert.That(rig.Runner._replStore.State.Ui.ShouldQuit).IsFalse();

        // Closing leaves the composer as the input owner.
        await rig.Runner.Input.HandleKeyAsync(Key('x'), CancellationToken.None);
        await Assert.That(rig.Composer.Buffer.SnapshotText()).IsEqualTo("x");

        // While the panel owns key focus, plain text does not leak into the composer.
        await rig.Runner.Input.HandleKeyAsync(toggle, CancellationToken.None);
        await Assert.That(rig.Runner.Panels.ShellPanelFocused).IsTrue();
        await rig.Runner.Input.HandleKeyAsync(Key('y'), CancellationToken.None);
        await Assert.That(rig.Composer.Buffer.SnapshotText()).IsEqualTo("x");

        // Ctrl+Shift+D closes from any focus owner, including after focus left the panel.
        rig.Runner.Panels.ExitShellPanelFocus();
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner.Panels.ShellPanelFocused).IsFalse();
        await rig.Runner.Input.HandleKeyAsync(toggle, CancellationToken.None);
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"]).IsEqualTo(TuiPanelState.Hidden);
        await Assert.That(rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Any()).IsFalse();
    }

    [Test]
    public async Task PanelShortcuts_AltDigitsToolsTerminal_OpenFocusedAndEscCloses()
    {
        const int cols = 140, rows = 40;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        Sync(rig, cols, rows);

        (RenderKeyEvent Chord, string Panel)[] shortcuts =
        [
            (Key('1', RenderKeyModifiers.Alt), "help"),
            (Key('6', RenderKeyModifiers.Alt), "diagnostics"),
            (Key('t', RenderKeyModifiers.Alt), "tools"),
            (Key('`', RenderKeyModifiers.Ctrl), "terminal"),
        ];
        foreach ((RenderKeyEvent key, string panel) in shortcuts)
        {
            await rig.Runner.Input.HandleKeyAsync(key, CancellationToken.None);
            Sync(rig, cols, rows);
            await Assert.That(rig.Runner._replStore.State.Ui.PanelStates[panel])
                .IsEqualTo(TuiPanelState.Focused).Because(panel);
            await Assert.That(rig.Runner.Panels.ShellPanelFocused).IsTrue().Because(panel);
            await Assert.That(rig.Runner._replStore.State.Ui.FocusedPanelId).IsEqualTo(panel).Because(panel);

            await rig.Runner.Input.HandleKeyAsync(KeyCode(RenderKeyCode.Escape), CancellationToken.None);
            Sync(rig, cols, rows);
            await Assert.That(rig.Runner._replStore.State.Ui.PanelStates[panel])
                .IsEqualTo(TuiPanelState.Hidden).Because(panel);
            await Assert.That(rig.Runner._replStore.State.Ui.ShouldQuit).IsFalse().Because(panel);
        }
    }

    [Test]
    public async Task GhosttyKittyWireSequences_OpenPanelsFocused_AndEscapeCloses()
    {
        const int cols = 140, rows = 40;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        Sync(rig, cols, rows);

        async Task FeedAsync(string wire)
        {
            var parser = new Harbor.Tui.CellForge.Parsing.EscapeSequenceParser();
            parser.Parse(Encoding.UTF8.GetBytes(wire));
            while (parser.TryTakeEvent(out Harbor.Tui.CellForge.Input.InputEvent evt))
            {
                await rig.Runner.Input.HandleInputAsync(evt, CancellationToken.None);
            }
        }

        // Kitty standard CSI-u: Ctrl+Shift+D (D with shift=1|ctrl=4 -> 6).
        await FeedAsync("\u001b[100:68;6u");
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"])
            .IsEqualTo(TuiPanelState.Focused);
        await Assert.That(rig.Runner.Panels.ShellPanelFocused).IsTrue();
        await FeedAsync("\u001b[27u"); // kitty Escape
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"])
            .IsEqualTo(TuiPanelState.Hidden);
        await Assert.That(rig.Runner._replStore.State.Ui.ShouldQuit).IsFalse();

        // Alt+T (Alt bit=2 -> 3) opens Tools; Ctrl+` (Ctrl bit=4 -> 5) opens Terminal.
        await FeedAsync("\u001b[116;3u");
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["tools"])
            .IsEqualTo(TuiPanelState.Focused);
        await Assert.That(rig.Runner.Panels.ShellPanelFocused).IsTrue();
        await FeedAsync("\u001b[96;5u");
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["terminal"])
            .IsEqualTo(TuiPanelState.Focused);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["tools"])
            .IsEqualTo(TuiPanelState.Hidden);
        await Assert.That(rig.Runner.Panels.ShellPanelFocused).IsTrue();
    }

    [Test]
    public async Task MouseClickOnCloseAffordance_ClosesPanelAndReturnsFocusToComposer()
    {
        const int cols = 108, rows = 34;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        Sync(rig, cols, rows);
        rig.Runner.Panels.OpenShellPanel("diagnostics", toggle: false);
        Sync(rig, cols, rows);
        CellForgeDockPanel dock = rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Single();
        int closeCol = dock.Rect.Right - 1;
        int closeRow = dock.Rect.Y;
        await Assert.That(dock.TryHitClose(closeCol, closeRow)).IsTrue();

        var renderer = new ReplFrameRenderer(rig.Runner);
        await renderer.RenderFrameAsync(CancellationToken.None);
        string art = TestRender.Art(rig.ScreenSession.PaintBuffer);
        await Assert.That(art).Contains(CellForgeDockPanel.CloseLabel);

        await rig.Runner.Input.HandleInputAsync(
            Harbor.Tui.CellForge.Input.InputEvent.FromMouse(new Harbor.Tui.CellForge.Input.MouseEvent(
                Harbor.Tui.CellForge.Input.MouseEventType.Press,
                Harbor.Tui.CellForge.Input.MouseButton.Left,
                closeCol,
                closeRow,
                Harbor.Tui.CellForge.Input.KeyModifiers.None)),
            CancellationToken.None);
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"])
            .IsEqualTo(TuiPanelState.Hidden);
        await Assert.That(rig.Runner.Panels.ShellPanelFocused).IsFalse();

        // Clicking outside an unfocused-open panel returns input to the composer
        // without closing the panel.
        rig.Runner.Panels.OpenShellPanel("diagnostics", toggle: false);
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner.Panels.ShellPanelFocused).IsTrue();
        await rig.Runner.Input.HandleInputAsync(
            Harbor.Tui.CellForge.Input.InputEvent.FromMouse(new Harbor.Tui.CellForge.Input.MouseEvent(
                Harbor.Tui.CellForge.Input.MouseEventType.Press,
                Harbor.Tui.CellForge.Input.MouseButton.Left,
                dock.Rect.X - 2,
                closeRow,
                Harbor.Tui.CellForge.Input.KeyModifiers.None)),
            CancellationToken.None);
        await Assert.That(rig.Runner.Panels.ShellPanelFocused).IsFalse();
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"])
            .IsEqualTo(TuiPanelState.Visible);
        await rig.Runner.Input.HandleKeyAsync(Key('z'), CancellationToken.None);
        await Assert.That(rig.Composer.Buffer.SnapshotText()).Contains("z");
    }

    [Test]
    public async Task Tab_MovesFocus_ComposerToSidebarToPanelAndBack()
    {
        const int cols = 140, rows = 40;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        Sync(rig, cols, rows);
        rig.Runner.Panels.OpenShellPanel("diagnostics", toggle: false);
        rig.Runner.Panels.ExitShellPanelFocus();
        Sync(rig, cols, rows);

        await rig.Runner.Input.HandleKeyAsync(KeyCode(RenderKeyCode.Tab), CancellationToken.None);
        await Assert.That(rig.Runner.Shell.SidebarFocused).IsTrue();
        await rig.Runner.Input.HandleKeyAsync(KeyCode(RenderKeyCode.Tab), CancellationToken.None);
        await Assert.That(rig.Runner.Shell.SidebarFocused).IsFalse();
        await Assert.That(rig.Runner.Panels.ShellPanelFocused).IsTrue();

        await rig.Runner.Input.HandleKeyAsync(KeyCode(RenderKeyCode.Tab), CancellationToken.None);
        await Assert.That(rig.Runner.Panels.ShellPanelFocused).IsFalse();
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"]).IsEqualTo(TuiPanelState.Visible);
    }
}
