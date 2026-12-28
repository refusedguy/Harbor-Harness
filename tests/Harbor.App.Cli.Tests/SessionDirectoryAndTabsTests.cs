using System.Text;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.App.Cli.Commands;
using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Harbor.Tui.CellForge.Host.Commands;
using Harbor.Application.Configuration;
using Harbor.Storage.Memory;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Projection;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Input;
using TUnit.Assertions;
using EngineInput = Harbor.Tui.CellForge.Input;
using RenderKeyEvent = Harbor.Ui.Framework.Rendering.Input.KeyEvent;
using RenderKeyEventType = Harbor.Ui.Framework.Rendering.Input.KeyEventType;
using RenderKeyModifiers = Harbor.Ui.Framework.Rendering.Input.KeyModifiers;

using Harbor.Ui.App.ModelPicker;
using Harbor.Ui.App.State;
using Harbor.Ui.App.Settings;
using Harbor.App.Cli.Configuration;
using Harbor.Hosting.Configuration;
using Harbor.Ui.App.Palette;
namespace Harbor.App.Cli.Tests;

/// <summary>
///     Sidebar directory projection, /cd validation and persistence, tab-strip
///     commands/click routing and the Ghostty-safe tab shortcuts.
/// </summary>
public class SessionDirectoryAndTabsTests
{
    [Test]
    public async Task SideBarDirectory_TailTruncatesLongPaths_AndKeepsShortOnes()
    {
        string shortPath = "/tmp/work";
        string longPath = "/home/user/projects/harbor/apps/cli";
        SideBarFacts facts = SideBarFacts.Of(longPath, directoryCells: 14, contextTokens: 4_000, contextWindow: 10_000);

        await Assert.That(SideBarDirectory.TailTruncate(shortPath, 20)).IsEqualTo(shortPath);
        await Assert.That(facts.DirectoryDisplay!.Length).IsLessThanOrEqualTo(14);
        await Assert.That(facts.DirectoryDisplay!.StartsWith("…", StringComparison.Ordinal)).IsTrue();
        await Assert.That(facts.DirectoryDisplay!.EndsWith("apps/cli", StringComparison.Ordinal)).IsTrue();
        await Assert.That(facts.ContextPercent).IsEqualTo(40);
        await Assert.That(SideBarDirectory.TailTruncate(null)).IsNull();
    }

    [Test]
    public async Task CdCommand_ValidPath_UpdatesSessionProjectAndStore_AndRefreshesSidebar()
    {
        var store = new MemorySessionStore();
        Session created = (await store.CreateAsync(Directory.GetCurrentDirectory(), "code", "test", "test-model")).Value;
        using var rig = ReplTestRig.Create(sessionStore: store, session: created, cols: 140, rows: 40);
        string target = Path.Combine(Path.GetTempPath(), "harbor-cd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(target);
        try
        {
            await new CdCommand().ExecuteAsync(
                new TuiCommandContext(rig.Runner, "cd", "/cd " + target),
                CancellationToken.None);

            string expected = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
            await Assert.That(rig.Runner.SessionModel.Directory).IsEqualTo(expected);
            await Assert.That(rig.Runner.SessionModel.ProjectId).IsEqualTo(Session.ProjectIdFor(expected));

            var stored = await store.GetAsync(created.Id);
            await Assert.That(stored.IsSuccess).IsTrue();
            await Assert.That(stored.Value.Directory).IsEqualTo(expected);
            await Assert.That(rig.Screen.Sidebar!.State.SessionTitle).IsEqualTo(created.Title);
            await Assert.That(rig.Screen.Sidebar!.State.SessionId).IsEqualTo(created.Id);
            await Assert.That(SystemLines(rig).Any(l => l.Contains(expected, StringComparison.Ordinal))).IsTrue();
        }
        finally
        {
            Directory.Delete(target, recursive: true);
        }
    }

    [Test]
    public async Task CdCommand_MissingPath_LeavesSessionUntouched()
    {
        using var rig = ReplTestRig.Create();
        string beforeDirectory = rig.Runner.SessionModel.Directory;
        string beforeProject = rig.Runner.SessionModel.ProjectId;
        string missing = Path.Combine(Path.GetTempPath(), "harbor-cd-missing-" + Guid.NewGuid().ToString("N"));

        await new CdCommand().ExecuteAsync(
            new TuiCommandContext(rig.Runner, "cd", "/cd " + missing),
            CancellationToken.None);

        await Assert.That(rig.Runner.SessionModel.Directory).IsEqualTo(beforeDirectory);
        await Assert.That(rig.Runner.SessionModel.ProjectId).IsEqualTo(beforeProject);
        await Assert.That(SystemLines(rig).Any(l => l.Contains("directory not found", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task CdCommand_RelativePath_ResolvesAgainstSessionDirectory()
    {
        string root = Path.Combine(Path.GetTempPath(), "harbor-cd-root-" + Guid.NewGuid().ToString("N"));
        string child = Path.Combine(root, "nested");
        Directory.CreateDirectory(child);
        try
        {
            bool resolved = CdCommand.TryResolveDirectory(root, "nested", Directory.Exists, out string fullPath, out string error);

            await Assert.That(resolved).IsTrue();
            await Assert.That(error).IsEmpty();
            await Assert.That(fullPath).IsEqualTo(Path.GetFullPath(child));
            await Assert.That(CdCommand.ExtractPath("/cd \"nested\"")).IsEqualTo("nested");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task CloseOtherTabsCommand_KeepsActiveTab_AndPaletteResolvesIt()
    {
        using var rig = ReplTestRig.Create();
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.OpenTab(new SessionTab(SessionId.Create("a"), "Alpha")));
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.OpenTab(new SessionTab(SessionId.Create("b"), "Beta")));
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.OpenTab(new SessionTab(SessionId.Create("c"), "Gamma")));
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.ActivateTab(SessionId.Create("b")));

        var catalog = ReplCommandCatalog.CreateDefault();
        await Assert.That(catalog.TryResolve("close-other-tabs", out var closeTabs)).IsTrue();

        await closeTabs!.ExecuteAsync(
            new TuiCommandContext(rig.Runner, "close-other-tabs"),
            CancellationToken.None);

        TabStripState strip = rig.Runner._replStore.State.Chat.TabStrip;
        await Assert.That(strip.Tabs.Length).IsEqualTo(1);
        await Assert.That(strip.Tabs[0].SessionId.Value).IsEqualTo("b");
        await Assert.That(strip.ActiveTabId!.Value).IsEqualTo("b");
    }

    [Test]
    public async Task TabStripClick_LeftActivatesAndMiddleClosesTab()
    {
        using var rig = ReplTestRig.Create();
        rig.Runner.Tabs.WireScreenActions();
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.OpenTab(new SessionTab(SessionId.Create("tab-a"), "Alpha")));
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.OpenTab(new SessionTab(SessionId.Create("tab-b"), "Beta")));

        var tabs = rig.Screen.Tabs!;
        rig.Screen.SyncTabStrip(rig.Runner._replStore.State.Chat.TabStrip, ReplTestRig.Rows);
        rig.Screen.Tree.Solve(ReplTestRig.Cols, ReplTestRig.Rows);
        tabs.Paint(rig.ScreenSession.PaintBuffer);
        await Assert.That(tabs.LastPlan.Cells.Length).IsEqualTo(2);

        int firstX = tabs.Rect.X + tabs.LastPlan.Cells[0].X + 1;
        await rig.Runner.Input.HandleInputAsync(
            EngineInput.InputEvent.FromMouse(new EngineInput.MouseEvent(
                EngineInput.MouseEventType.Press, EngineInput.MouseButton.Left, firstX, tabs.Rect.Y, EngineInput.KeyModifiers.None)),
            CancellationToken.None);
        await Assert.That(rig.Runner._replStore.State.Chat.TabStrip.ActiveTabId!.Value).IsEqualTo("tab-a");

        tabs.Paint(rig.ScreenSession.PaintBuffer);
        int secondX = tabs.Rect.X + tabs.LastPlan.Cells[1].X + 1;
        await rig.Runner.Input.HandleInputAsync(
            EngineInput.InputEvent.FromMouse(new EngineInput.MouseEvent(
                EngineInput.MouseEventType.Press, EngineInput.MouseButton.Middle, secondX, tabs.Rect.Y, EngineInput.KeyModifiers.None)),
            CancellationToken.None);
        await Assert.That(rig.Runner._replStore.State.Chat.TabStrip.Tabs.Length).IsEqualTo(1);
        await Assert.That(rig.Runner._replStore.State.Chat.TabStrip.Tabs[0].SessionId.Value).IsEqualTo("tab-a");
    }

    [Test]
    public async Task SidebarHeaderClick_ModelOpensPicker_AndSessionOpensSessionPicker()
    {
        var store = new MemorySessionStore();
        Session created = (await store.CreateAsync(Directory.GetCurrentDirectory(), "code", "test", "test-model")).Value;
        using var rig = ReplTestRig.Create(sessionStore: store, session: created, cols: 140, rows: 40);
        rig.Screen.Tree.Solve(140, 40);
        var sidebar = rig.Screen.Sidebar!;
        sidebar.State = sidebar.State with
        {
            SessionTitle = created.Title,
            SessionId = created.Id,
            Model = "test/test-model",
            Agent = "code",
        };
        sidebar.Paint(rig.ScreenSession.PaintBuffer);

        int modelRow = FindRow(rig.ScreenSession.PaintBuffer, sidebar.Rect, "● MODEL");
        await rig.Runner.Input.HandleInputAsync(
            EngineInput.InputEvent.FromMouse(new EngineInput.MouseEvent(
                EngineInput.MouseEventType.Press, EngineInput.MouseButton.Left, sidebar.Rect.X + 6, modelRow, EngineInput.KeyModifiers.None)),
            CancellationToken.None);
        await Assert.That(rig.Runner.Overlays.ModelPicker.Overlay.Visible).IsTrue();
        await Assert.That(rig.Runner.Overlays.ModelPicker.Overlay.State.Scope).IsEqualTo(ModelPickerScope.All);
        await Assert.That(rig.Runner._palette.State.Visible).IsFalse();
        rig.Runner.Overlays.ModelPicker.Controller.Hide();

        sidebar.Paint(rig.ScreenSession.PaintBuffer);
        int sessionRow = FindRow(rig.ScreenSession.PaintBuffer, sidebar.Rect, "● SESSION");
        await rig.Runner.Input.HandleInputAsync(
            EngineInput.InputEvent.FromMouse(new EngineInput.MouseEvent(
                EngineInput.MouseEventType.Press, EngineInput.MouseButton.Left, sidebar.Rect.X + 6, sessionRow, EngineInput.KeyModifiers.None)),
            CancellationToken.None);
        await Assert.That(rig.Runner.Overlays.SessionPicker.Overlay.Visible).IsTrue();
        await Assert.That(rig.Runner.Overlays.SessionPicker.Overlay.State.Entries.Count).IsGreaterThanOrEqualTo(1);
        await Assert.That(rig.Runner.Overlays.SessionPicker.Overlay.State.Entries.Any(
            e => e.SessionId == created.Id && e.IsActive)).IsTrue();
        await Assert.That(rig.Runner._palette.State.Visible).IsFalse();
    }

    [Test]
    public async Task SettingsCommand_AndCtrlComma_OpenTheSettingsWindow()
    {
        using var rig = ReplTestRig.Create();
        var catalog = ReplCommandCatalog.CreateDefault();
        await Assert.That(catalog.TryResolve("settings", out IReplCommand? settings)).IsTrue();
        await settings!.ExecuteAsync(
            new TuiCommandContext(rig.Runner, "settings"),
            CancellationToken.None);
        await Assert.That(rig.Runner.SettingsFlow.Window.Visible).IsTrue();

        await rig.Runner.Input.HandleKeyAsync(
            new RenderKeyEvent(KeyCode.Char, new Rune(','), RenderKeyModifiers.Ctrl, RenderKeyEventType.Press, false),
            CancellationToken.None);
        await Assert.That(rig.Runner.SettingsFlow.Window.Visible).IsFalse();
    }

    [Test]
    public async Task SettingsOverlay_MascotOpacity_StaysClearlyDimmed()
    {
        float opacity = ReplFrameRenderer.SettingsMascotOpacity;
        await Assert.That(opacity).IsGreaterThan(0f);
        await Assert.That(opacity).IsLessThanOrEqualTo(0.15f);
    }

    [Test]
    public async Task SlashPalette_TypedSettings_RedirectsToCtrlP()
    {
        using var rig = ReplTestRig.Create();
        await TypeLineAsync(rig, "/settings");

        await Assert.That(rig.Runner.SettingsFlow.Window.Visible).IsFalse();
        await Assert.That(rig.Runner._palette.State.Visible).IsFalse();
        await Assert.That(SystemLines(rig).Any(l => l.Contains("Ctrl+P", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task CommandPalette_Settings_OpensWindow()
    {
        using var rig = ReplTestRig.Create();
        rig.Runner.Commands.OpenCommandPalette();
        CommandItem settings = rig.Runner._palette.State.Results.Single(i => i.Id == "settings");

        await rig.Runner.Commands.ExecutePaletteItemAsync(settings, CancellationToken.None);

        await Assert.That(rig.Runner.SettingsFlow.Window.Visible).IsTrue();
        await Assert.That(rig.Runner._palette.State.Visible).IsFalse();
    }

    [Test]
    public async Task SlashPalette_TypedContext_OpensModalAndClosesPalette()
    {
        using var rig = ReplTestRig.Create();
        await TypeLineAsync(rig, "/context");

        await Assert.That(rig.Runner.Overlays.ContextBreakdown.Overlay.Visible).IsTrue();
        await Assert.That(rig.Runner._palette.State.Visible).IsFalse();
    }

    [Test]
    public async Task SlashPalette_TypedUndo_ClosesPalette()
    {
        var store = new MemorySessionStore();
        Session created = (await store.CreateAsync(Directory.GetCurrentDirectory(), "code", "test", "test-model")).Value;
        _ = await store.AppendMessageAsync(created.Id, TestMessages.User("first", id: "m1", sessionId: created.Id));
        _ = await store.AppendMessageAsync(created.Id, TestMessages.Assistant("answer", id: "m2", sessionId: created.Id));
        _ = await store.AppendMessageAsync(created.Id, TestMessages.User("second", id: "m3", sessionId: created.Id));
        _ = await store.AppendMessageAsync(created.Id, TestMessages.Assistant("answer two", id: "m4", sessionId: created.Id));
        using var rig = ReplTestRig.Create(sessionStore: store, session: created);
        await TypeLineAsync(rig, "/undo");

        await Assert.That(rig.Runner._palette.State.Visible).IsFalse();
        await Assert.That(SystemLines(rig).Any(l => l.Contains("undone", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task SlashPalette_TypedCdWithPath_UpdatesSessionDirectory()
    {
        var store = new MemorySessionStore();
        Session created = (await store.CreateAsync(Directory.GetCurrentDirectory(), "code", "test", "test-model")).Value;
        using var rig = ReplTestRig.Create(sessionStore: store, session: created);
        string target = Path.Combine(Path.GetTempPath(), "harbor-cd-slash-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(target);
        try
        {
            await TypeLineAsync(rig, "/cd " + target);

            await Assert.That(rig.Runner.SessionModel.Directory)
                .IsEqualTo(Path.TrimEndingDirectorySeparator(Path.GetFullPath(target)));
            await Assert.That(rig.Runner._palette.State.Visible).IsFalse();
        }
        finally
        {
            Directory.Delete(target, recursive: true);
        }
    }

    [Test]
    public async Task SlashPalette_ListsLocalSlashCommands_AndBareCdOpensPathInput()
    {
        using var rig = ReplTestRig.Create();
        rig.Runner.Commands.OpenSlashPalette();
        await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Id == "settings")).IsFalse();
        await Assert.That(rig.Runner._palette.State.Results.Any(i => i.Id == "cd")).IsTrue();
        rig.Runner._palette.Controller.Hide();

        await TypeLineAsync(rig, "/cd");
        await Assert.That(rig.Runner._palette.State.Visible).IsTrue();
        await Assert.That(rig.Runner._palette.State.CurrentBreadcrumb).IsEqualTo("cd");
    }

    [Test]
    public async Task AttachPlaceholder_DoesNotLeaveConnectingTabBehind()
    {
        Session placeholder = ReplTestRig.MakeSession(AttachRunner.PlaceholderSessionId, "Connecting…");
        using var rig = ReplTestRig.Create(session: placeholder);

        await rig.Runner.Sessions.SeedWelcomeChromeAsync("test/test-model");

        await Assert.That(rig.Runner._replStore.State.Chat.TabStrip.Tabs.Length).IsEqualTo(0);
    }

    [Test]
    public async Task ConfigSettingsStore_RoundTripsAllUiSettingsThroughConfigJson()
    {
        string dir = Path.Combine(Path.GetTempPath(), "harbor-ui-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "config.json");
        try
        {
            var store = new ConfigSettingsStore(new JsonConfigStore(path));
            await Assert.That(store.Load().IsSuccess).IsTrue();
            await Assert.That(store.Load().Value).IsEqualTo(UiSettings.Default);

            var settings = new UiSettings(
                Theme: "harbor-light",
                TokenMode: TokenDetailMode.Detailed,
                Sidebar: SidebarMode.Always,
                Mascot: MascotMode.Panel,
                ResumeCwd: true,
                VimEnabled: true,
                AutoReloadPlugins: false,
                PluginsEnabled: false,
                SkillFreshnessPill: false,
                ShowDiagnostics: false,
                ShowTrace: false,
                MascotStyle: "cel",
                WelcomeBackdrop: WelcomeBackdropMode.Waves,
                WelcomeScene: "drowned-keeper",
                LastWelcomeScene: "transmission-01",
                WelcomeEffects: WelcomeEffectsMode.Light,
                Hints: false);

            await Assert.That(store.Save(settings).IsSuccess).IsTrue();
            await Assert.That(store.Load().Value).IsEqualTo(settings);

            var config = await new JsonConfigStore(path).LoadAsync();
            await Assert.That(config.IsSuccess).IsTrue();
            await Assert.That(config.Value.Settings.SidebarMode).IsEqualTo("always");
            await Assert.That(config.Value.Settings.ShowSidebar).IsTrue();
            await Assert.That(config.Value.Settings.VimMode).IsTrue();
            await Assert.That(config.Value.Settings.MascotStyle).IsEqualTo("cel");
            await Assert.That(config.Value.Settings.WelcomeBackdrop).IsEqualTo("waves");
            await Assert.That(config.Value.Settings.WelcomeScene).IsEqualTo("drowned-keeper");
            await Assert.That(config.Value.Settings.LastWelcomeScene).IsEqualTo("transmission-01");
            await Assert.That(config.Value.Settings.WelcomeEffects).IsEqualTo("light");
            await Assert.That(config.Value.Settings.Hints).IsFalse();
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task GhosttySafeTabShortcuts_AltArrowsAndDigitsSwitchTabs()
    {
        using var rig = ReplTestRig.Create();
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.OpenTab(new SessionTab(SessionId.Create("tab-a"), "Alpha")));
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.OpenTab(new SessionTab(SessionId.Create("tab-b"), "Beta")));

        await rig.Runner.Input.HandleKeyAsync(
            new RenderKeyEvent(KeyCode.Left, default, RenderKeyModifiers.Alt, RenderKeyEventType.Press, false),
            CancellationToken.None);
        await Assert.That(rig.Runner._replStore.State.Chat.TabStrip.ActiveTabId!.Value).IsEqualTo("tab-a");

        await rig.Runner.Input.HandleKeyAsync(
            new RenderKeyEvent(KeyCode.Right, default, RenderKeyModifiers.Alt, RenderKeyEventType.Press, false),
            CancellationToken.None);
        await Assert.That(rig.Runner._replStore.State.Chat.TabStrip.ActiveTabId!.Value).IsEqualTo("tab-b");

        await rig.Runner.Input.HandleKeyAsync(
            new RenderKeyEvent(KeyCode.Char, new Rune('1'), RenderKeyModifiers.Alt, RenderKeyEventType.Press, false),
            CancellationToken.None);
        await Assert.That(rig.Runner._replStore.State.Chat.TabStrip.ActiveTabId!.Value).IsEqualTo("tab-a");
    }

    [Test]
    public async Task LeaderChords_CloseTab_AndOpenNewSession()
    {
        var store = new MemorySessionStore();
        Session created = (await store.CreateAsync(Directory.GetCurrentDirectory(), "code", "test", "test-model")).Value;
        using var rig = ReplTestRig.Create(sessionStore: store, session: created);
        rig.Runner.Commands.BindLeaderKeys();
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.OpenTab(new SessionTab(SessionId.Create("tab-a"), "Alpha")));
        _ = rig.Runner._replStore.Dispatch(new HarborAppMsg.OpenTab(new SessionTab(SessionId.Create("tab-b"), "Beta")));

        await rig.Runner.Input.HandleKeyAsync(CtrlX(), CancellationToken.None);
        await rig.Runner.Input.HandleKeyAsync(Char('w'), CancellationToken.None);
        await Assert.That(rig.Runner._replStore.State.Chat.TabStrip.Tabs.Length).IsEqualTo(1);

        string before = rig.Runner.SessionModel.Id;
        await rig.Runner.Input.HandleKeyAsync(CtrlX(), CancellationToken.None);
        await rig.Runner.Input.HandleKeyAsync(Char('n'), CancellationToken.None);
        await Assert.That(rig.Runner.SessionModel.Id).IsNotEqualTo(before);
    }

    [Test]
    public async Task CommandPalette_ShowsWorkspaceAndAppShortcutHints()
    {
        using var rig = ReplTestRig.Create();
        rig.Runner.Commands.OpenCommandPalette();

        await Assert.That(rig.Runner._palette.State.Visible).IsTrue();
        string text = PaletteText(rig.Runner._palette);
        await Assert.That(text).Contains("Ctrl+X h");
        await Assert.That(text).DoesNotContain("Ctrl+X n");
        await Assert.That(text).Contains("Ctrl+,");
        await Assert.That(text).Contains("Ctrl+B");
        await Assert.That(text).Contains("Alt+6");
        await Assert.That(text).DoesNotContain("Ctrl+X s");
    }

    private static RenderKeyEvent CtrlX() =>
        new(KeyCode.Char, new Rune('x'), RenderKeyModifiers.Ctrl, RenderKeyEventType.Press, false);

    private static RenderKeyEvent Char(char c) =>
        new(KeyCode.Char, new Rune(c), RenderKeyModifiers.None, RenderKeyEventType.Press, false);

    private static async Task TypeLineAsync(ReplTestRig rig, string text)
    {
        foreach (char c in text)
        {
            await rig.Runner.Input.HandleKeyAsync(Char(c), CancellationToken.None);
        }

        await rig.Runner.Input.HandleKeyAsync(
            new RenderKeyEvent(KeyCode.Enter, default, RenderKeyModifiers.None, KeyEventType.Press, false),
            CancellationToken.None);
    }

    private static int FindRow(Harbor.Ui.Framework.Rendering.ScreenBuffer buffer, Rect rect, string text)
    {
        for (int y = rect.Y; y < rect.Bottom; y++)
        {
            var sb = new StringBuilder();
            for (int x = rect.X; x < rect.Right; x++)
            {
                int rune = buffer.Get(x, y).Rune;
                sb.Append(rune is >= 0x20 and <= 0xFFFF ? (char)rune : ' ');
            }

            if (sb.ToString().Contains(text, StringComparison.Ordinal))
            {
                return y;
            }
        }

        throw new InvalidOperationException($"'{text}' not painted inside sidebar:\n{RenderBuffer(buffer, rect)}");
    }

    private static string RenderBuffer(Harbor.Ui.Framework.Rendering.ScreenBuffer buffer, Rect rect)
    {
        var sb = new StringBuilder();
        for (int y = rect.Y; y < rect.Bottom; y++)
        {
            for (int x = rect.X; x < rect.Right; x++)
            {
                int rune = buffer.Get(x, y).Rune;
                sb.Append(rune is >= 0x20 and <= 0xFFFF ? (char)rune : ' ');
            }

            sb.Append('\n');
        }

        return sb.ToString();
    }

    private static string PaletteText(Harbor.Tui.CellForge.Widgets.CommandPaletteView palette)
    {
        var buffer = TestRender.Buffer(120, 60);
        palette.Paint(buffer, new Rect(0, 0, 110, 50));
        return TestRender.Art(buffer);
    }

    private static List<string> SystemLines(ReplTestRig rig)
    {
        var lines = new List<string>();
        for (int i = 0; i < rig.Runner._timeline.Count; i++)
        {
            if (rig.Runner._timeline.BlockAt(i) is Harbor.Ui.Framework.Rendering.Widgets.SystemBlock block)
            {
                lines.Add(block.RawText());
            }
        }

        return lines;
    }
}
