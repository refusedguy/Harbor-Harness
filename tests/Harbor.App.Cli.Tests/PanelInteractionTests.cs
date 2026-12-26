using System.Text;
using Harbor.App.Cli.Repl;
using Harbor.App.Cli.Repl.Commands;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Diagnostics;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.State;
using Microsoft.Extensions.Logging;
using TUnit.Assertions;
using TUnit.Core;
using RenderKeyEvent = Harbor.Ui.Framework.Rendering.Input.KeyEvent;
using RenderKeyEventType = Harbor.Ui.Framework.Rendering.Input.KeyEventType;
using RenderKeyCode = Harbor.Ui.Framework.Rendering.Input.KeyCode;
using RenderKeyModifiers = Harbor.Ui.Framework.Rendering.Input.KeyModifiers;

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
        rig.Runner.SyncShellChrome(cols, rows);
        rig.Runner.SyncPanelDock();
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

        ShellSidebarState sidebar = rig.Runner.BuildShellSidebarState();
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
        var paletteRows = rig.Runner._palette.Results
            .Where(i => i.Id.StartsWith(ReplCommandHost.PanelItemPrefix, StringComparison.Ordinal))
            .ToList();
        await Assert.That(paletteRows.Count).IsEqualTo(providers.Count);
        foreach (var row in paletteRows)
        {
            string id = row.Id[ReplCommandHost.PanelItemPrefix.Length..];
            await Assert.That(expected.ContainsKey(id)).IsTrue();
            await Assert.That(row.Title).IsEqualTo(expected[id]);
        }

        await new PanelsCommand().ExecuteAsync(new ReplCommandContext(rig.Runner, "panels"), CancellationToken.None);
        await Assert.That(rig.Runner._palette.Results.Count).IsEqualTo(providers.Count);
        foreach (var row in rig.Runner._palette.Results)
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

        rig.Runner.OpenShellPanel("tools", toggle: true);
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["tools"]).IsEqualTo(TuiPanelState.Focused);
        var renderer = new ReplFrameRenderer(rig.Runner);
        await renderer.RenderFrameAsync(CancellationToken.None);
        await Assert.That(TestRender.Art(rig.ScreenSession.PaintBuffer)).Contains("No tool calls yet.");

        rig.Runner.OpenShellPanel("terminal", toggle: true);
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["terminal"]).IsEqualTo(TuiPanelState.Focused);
        await renderer.RenderFrameAsync(CancellationToken.None);
        await Assert.That(TestRender.Art(rig.ScreenSession.PaintBuffer)).Contains("No live terminal session.");

        rig.Runner.OpenShellPanel("terminal", toggle: true);
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["terminal"]).IsEqualTo(TuiPanelState.Hidden);
    }

    [Test]
    public async Task ShellPanels_UseHostWiredDiagnosticsAndFileTreeLoader()
    {
        const int cols = 108, rows = 34;
        var diagnostics = new InMemoryDiagnosticsPanel();
        diagnostics.Log(LogLevel.Warning, "Harbor.Test", "wired-log-entry");
        var loader = new RecordingFileTreeLoader();
        using var rig = ReplTestRig.Create(
            cols: cols, rows: rows, shell: ShellChromeConfig.Default,
            diagnostics: diagnostics, fileTrees: loader);
        Sync(rig, cols, rows);
        var renderer = new ReplFrameRenderer(rig.Runner);

        rig.Runner.OpenShellPanel("logs", toggle: true);
        Sync(rig, cols, rows);
        await renderer.RenderFrameAsync(CancellationToken.None);
        await Assert.That(TestRender.Art(rig.ScreenSession.PaintBuffer)).Contains("wired-log-entry");
        await Assert.That(TestRender.Art(rig.ScreenSession.PaintBuffer)).DoesNotContain("not registered");

        rig.Runner.OpenShellPanel("file-tree", toggle: true);
        Sync(rig, cols, rows);
        await renderer.RenderFrameAsync(CancellationToken.None);
        string art = TestRender.Art(rig.ScreenSession.PaintBuffer);
        await Assert.That(art).Contains("File Tree");
        await Assert.That(art).DoesNotContain("Directory loader unavailable.");
        await Assert.That(loader.Requests.Any(r => r.PanelId == "file-tree")).IsTrue();
    }

    private sealed class RecordingFileTreeLoader : IFileTreeLoader
    {
        public List<(string PanelId, string Directory)> Requests { get; } = [];

        public void Request(string panelId, string directory, UiStore? store) =>
            Requests.Add((panelId, directory));

        public void CancelPanelLoad(string panelId)
        {
        }
    }

    [Test]
    public async Task CtrlShiftD_TogglesActivePanel_AndEscClosesOnlyFocusedPanel()
    {
        const int cols = 108, rows = 34;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        Sync(rig, cols, rows);

        RenderKeyEvent toggle = Key('D', RenderKeyModifiers.Ctrl | RenderKeyModifiers.Shift);
        await rig.Runner.Input.HandleKeyAsync(toggle, CancellationToken.None);
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"]).IsEqualTo(TuiPanelState.Focused);
        await Assert.That(rig.Screen.ShellPageActive).IsTrue();

        // Focus is in the composer: Esc does not close the unfocused panel.
        await Assert.That(rig.Runner.ShellPanelFocused).IsFalse();
        await rig.Runner.Input.HandleKeyAsync(KeyCode(RenderKeyCode.Escape), CancellationToken.None);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"]).IsEqualTo(TuiPanelState.Focused);
        await Assert.That(rig.Runner._replStore.State.Ui.FocusedPanelId).IsEqualTo("diagnostics");

        // Ctrl+Shift+D closes the active panel from any focus owner.
        await rig.Runner.Input.HandleKeyAsync(toggle, CancellationToken.None);
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"]).IsEqualTo(TuiPanelState.Hidden);
        await Assert.That(rig.Runner._replStore.State.Ui.FocusedPanelId).IsNull();
        await Assert.That(rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Any()).IsFalse();

        // Closing leaves the composer as the input owner.
        await rig.Runner.Input.HandleKeyAsync(Key('x'), CancellationToken.None);
        await Assert.That(rig.Composer.Buffer.SnapshotText()).IsEqualTo("x");

        // Open again; Esc closes the panel when the panel owns key focus and
        // returns focus to the composer.
        await rig.Runner.Input.HandleKeyAsync(Key('d', RenderKeyModifiers.Ctrl | RenderKeyModifiers.Shift), CancellationToken.None);
        await Assert.That(rig.Runner.TryFocusShellPanel()).IsTrue();
        await rig.Runner.Input.HandleKeyAsync(KeyCode(RenderKeyCode.Escape), CancellationToken.None);
        Sync(rig, cols, rows);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"]).IsEqualTo(TuiPanelState.Hidden);
        await Assert.That(rig.Runner._replStore.State.Ui.FocusedPanelId).IsNull();
        await Assert.That(rig.Runner.ShellPanelFocused).IsFalse();
        await rig.Runner.Input.HandleKeyAsync(Key('y'), CancellationToken.None);
        await Assert.That(rig.Composer.Buffer.SnapshotText()).IsEqualTo("xy");
    }

    [Test]
    public async Task Tab_MovesFocus_ComposerToSidebarToPanelAndBack()
    {
        const int cols = 140, rows = 40;
        using var rig = ReplTestRig.Create(cols: cols, rows: rows, shell: ShellChromeConfig.Default);
        Sync(rig, cols, rows);
        rig.Runner.OpenShellPanel("diagnostics", toggle: false);
        rig.Runner.ExitShellPanelFocus();
        Sync(rig, cols, rows);

        await rig.Runner.Input.HandleKeyAsync(KeyCode(RenderKeyCode.Tab), CancellationToken.None);
        await Assert.That(rig.Runner.ShellSidebarFocused).IsTrue();
        await rig.Runner.Input.HandleKeyAsync(KeyCode(RenderKeyCode.Tab), CancellationToken.None);
        await Assert.That(rig.Runner.ShellSidebarFocused).IsFalse();
        await Assert.That(rig.Runner.ShellPanelFocused).IsTrue();

        await rig.Runner.Input.HandleKeyAsync(KeyCode(RenderKeyCode.Tab), CancellationToken.None);
        await Assert.That(rig.Runner.ShellPanelFocused).IsFalse();
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["diagnostics"]).IsEqualTo(TuiPanelState.Visible);
    }
}
