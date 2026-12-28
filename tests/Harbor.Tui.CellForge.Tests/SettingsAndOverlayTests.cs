using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Tui.CellForge;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Overlays;
using Harbor.Ui.App.SessionPicker;
using Harbor.Ui.App.Settings;

namespace Harbor.Tui.CellForge.Tests;

[NotInParallel]
public class SettingsAndOverlayTests
{
    private sealed class MemorySettingsStore : IClientPreferencesStore
    {
        public UiSettings Value { get; set; } = UiSettings.Default;
        public int Saves { get; private set; }
        public bool FailNext { get; set; }

        public Result<UiSettings> Load() => Result.Success(Value);

        public Result Save(UiSettings settings)
        {
            Saves++;
            if (FailNext)
            {
                return Result.Failure("disk full");
            }

            Value = settings;
            return Result.Success();
        }
    }

    private static CommandPaletteView OpenLauncher()
    {
        var palette = new CommandPaletteView();
        palette.Controller.ShowLauncher(CommandPaletteCatalog.GetLauncherCatalog());
        return palette;
    }

    [Test]
    public async Task SettingsController_PersistsEveryEditImmediately()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);

        await Assert.That(controller.Update(controller.Current with { TokenMode = TokenDetailMode.Detailed })).IsTrue();
        await Assert.That(store.Saves).IsEqualTo(1);
        await Assert.That(store.Value.TokenMode).IsEqualTo(TokenDetailMode.Detailed);

        controller.Update(controller.Current with { ResumeCwd = true });
        await Assert.That(store.Saves).IsEqualTo(2);
        await Assert.That(store.Value.ResumeCwd).IsTrue();
    }

    [Test]
    public async Task HintsOff_HidesPaletteAndSettingsFooters()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var window = new SettingsWindow(controller);
        window.Open();
        var viewport = new Rect(0, 0, 100, 30);
        var buffer = TestRender.Buffer(100, 30);

        window.Paint(buffer, viewport);
        await Assert.That(TestRender.Art(buffer)).Contains("Esc close");

        _ = window.HandleKey(KeyEvent.Char(new Rune('/')));
        foreach (char c in "hints")
        {
            _ = window.HandleKey(KeyEvent.Char(new Rune(c)));
        }

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(controller.Current.Hints).IsFalse();
        await Assert.That(store.Value.Hints).IsFalse();
        window.Paint(buffer, viewport);
        await Assert.That(TestRender.Art(buffer)).DoesNotContain("Esc close");

        var palette = new CommandPaletteView { ShowHints = false };
        palette.Controller.ShowLauncher(CommandPaletteCatalog.GetLauncherCatalog());
        var paletteBuffer = TestRender.Buffer(60, 12);
        palette.Paint(paletteBuffer, new Rect(2, 1, 50, 9));
        await Assert.That(TestRender.Art(paletteBuffer)).DoesNotContain("enter run");
    }

    [Test]
    public async Task SettingsController_ReportsSaveFailure_AndKeepsCurrent()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        store.FailNext = true;

        bool saved = controller.Update(controller.Current with { VimEnabled = true });

        await Assert.That(saved).IsFalse();
        await Assert.That(controller.Current.VimEnabled).IsFalse();
        await Assert.That(controller.LastError).IsEqualTo("disk full");
    }

    [Test]
    public async Task SettingsWindow_HasCategoriesAndRealControls_WithImmediatePersistence()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var window = new SettingsWindow(controller, new SettingsContext("kilocode/hy3", "kilocode", "code"));
        window.Open();

        await Assert.That(window.Editor.CategoryTitle).IsEqualTo("General");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down));
        await Assert.That(window.Editor.CategoryTitle).IsEqualTo("Appearance");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right));
        await Assert.That(window.Editor.FocusOnControls).IsTrue();

        // Theme is the first Appearance control: Right previews and Enter commits.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right));
        await Assert.That(window.Editor.ThemePreview).IsEqualTo("harbor-dark");
        await Assert.That(controller.Current.Theme).IsEqualTo("system");
        await Assert.That(store.Saves).IsEqualTo(0);
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(controller.Current.Theme).IsNotEqualTo("system");
        await Assert.That(store.Saves).IsEqualTo(1);

        // Down to token mode and cycle to detailed.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(controller.Current.TokenMode).IsEqualTo(TokenDetailMode.Detailed);
        await Assert.That(store.Value.TokenMode).IsEqualTo(TokenDetailMode.Detailed);
        await Assert.That(store.Saves).IsEqualTo(2);

        // Appearance controls: theme, tokens, sidebarPreset, sidebarSide,
        // sidebarWidth, contextSidebarWidth, contextSidebarCollapsed,
        // mascot, candidate, pack, style, quips...
        for (int i = 0; i < 10; i++)
        {
            _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down));
        }

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // quips off -> ru-memes
        await Assert.That(UiSettings.ToWire(controller.Current.Quips)).IsEqualTo("ru-memes");
        await Assert.That(store.Saves).IsEqualTo(3);

        var buffer = TestRender.Buffer(100, 34);
        window.Paint(buffer, new Rect(0, 0, 100, 34));
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("SETTINGS");
        await Assert.That(art).Contains("Appearance");
        await Assert.That(art).Contains("detailed");
        await Assert.That(art).Contains("Welcome scene");
        await Assert.That(art).DoesNotContain("Resume CWD");

        // Resume working directory lives under General > Behavior.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Tab));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Up)); // General
        await Assert.That(window.Editor.CategoryTitle).IsEqualTo("General");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // focus controls
        for (int i = 0; i < 3; i++)
        {
            _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // model, provider, agent
        }

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(controller.Current.ResumeCwd).IsTrue();
        await Assert.That(store.Saves).IsEqualTo(4);

        window.Paint(buffer, new Rect(0, 0, 100, 34));
        art = TestRender.Art(buffer);
        await Assert.That(art).Contains("General");
        await Assert.That(art).Contains("Behavior");
        await Assert.That(art).Contains("Resume CWD");
        await Assert.That(art).Contains("[x] On");

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(window.Visible).IsTrue();
        await Assert.That(window.Editor.FocusOnControls).IsFalse();
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(window.Visible).IsFalse();
    }

    [Test]
    public async Task SettingsWindow_AppearanceSelectsCustomMascotPackAndModes()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var context = new SettingsContext { MascotPacks = ["custom-demo"], QuipLocales = ["es"] };
        var window = new SettingsWindow(controller, context);
        window.Open();
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // Appearance
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // focus controls
        for (int i = 0; i < 7; i++)
        {
            _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // to mascot
        }

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // mascot auto -> 3d
        await Assert.That(UiSettings.ToWire(controller.Current.Mascot)).IsEqualTo("3d");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // candidate
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // pack
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // style
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // quips
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // off -> ru-memes
        await Assert.That(UiSettings.ToWire(controller.Current.Quips)).IsEqualTo("ru-memes");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Up)); // style
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Up)); // pack
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // builtin -> custom-demo
        await Assert.That(controller.Current.MascotPack).IsEqualTo("custom-demo");
        await Assert.That(controller.Current.MascotCandidate).IsEqualTo("custom:custom-demo");
        await Assert.That(store.Value.MascotPack).IsEqualTo("custom-demo");
    }

    [Test]
    public async Task SettingsWindow_MascotCharacterRowShowsFriendlyNameAndWireValue()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var window = new SettingsWindow(controller);
        window.Open();
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // Appearance
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // focus controls
        for (int i = 0; i < 8; i++)
        {
            _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // Mascot character
        }

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // portopus -> beacon
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // beacon -> bosun-cat
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // bosun-cat -> hermit-shell
        await Assert.That(controller.Current.MascotCandidate).IsEqualTo("hermit-shell");

        var buffer = TestRender.Buffer(100, 34);
        window.Paint(buffer, new Rect(0, 0, 100, 34));
        await Assert.That(TestRender.Art(buffer)).Contains("Hermit Shell (hermit-shell)");
    }

    [Test]
    public async Task SettingsWindow_TogglesAndChoicesRenderAllFiveCategories()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var window = new SettingsWindow(controller);
        window.Open();
        string[] expected = ["General", "Appearance", "Panels", "Models", "Providers", "Keys", "Advanced"];
        var buffer = TestRender.Buffer(100, 30);
        for (int i = 0; i < expected.Length; i++)
        {
            window.Paint(buffer, new Rect(0, 0, 100, 30));
            string art = TestRender.Art(buffer);
            await Assert.That(art).Contains(expected[i]);
            _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down));
        }
    }

    [Test]
    public async Task SettingsWindow_GroupsAppearanceWithDividers_AndScrollsSmallViewport()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var window = new SettingsWindow(controller);
        window.Open();
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // Appearance

        var viewport = new Rect(0, 0, 100, 34);
        var buffer = TestRender.Buffer(100, 34);
        window.Paint(buffer, viewport);
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("Theme");
        await Assert.That(art).Contains("Sidebar");
        await Assert.That(art).Contains("Context width");
        await Assert.That(art).Contains("Mascot");
        await Assert.That(art).Contains("Welcome");
        await Assert.That(art).Contains("Welcome scene");
        await Assert.That(art).DoesNotContain("─ Theme");

        var smallViewport = new Rect(0, 0, 60, 14);
        var smallBuffer = TestRender.Buffer(60, 14);
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // focus controls
        for (int i = 0; i < 16; i++)
        {
            _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down));
        }

        window.Paint(smallBuffer, smallViewport);
        string smallArt = TestRender.Art(smallBuffer);
        await Assert.That(smallArt).Contains("Welcome transition");
        await Assert.That(smallArt).Contains("› Welcome transition");

        Rect box = window.ComputeBox(smallViewport);
        int rightX = box.X + 2 + 19 + 2;
        int rightW = box.Right - 2 - rightX;
        await Assert.That(window.TryHandleMouse(rightX + rightW - 3, box.Y + 10)).IsTrue();
        await Assert.That(controller.Current.WelcomeTransition).IsEqualTo(WelcomeTransitionStyle.Dissolve);
    }

    [Test]
    public async Task SessionPicker_GroupsByPinnedTodayEarlier_AndInvokesCallback()
    {
        var now = new DateTimeOffset(2026, 1, 5, 12, 0, 0, TimeSpan.Zero);
        var actions = new OpenRecorder();
        var state = new SessionPickerUiState(actions) { Clock = () => now };
        state.Scope = SessionListScope.AllProjects;
        var picker = new SessionPickerOverlay(state);
        picker.Show([
            new SessionPickerEntry("s1", "First", "/repo/a", "code", IsActive: true, LastActivityAt: now.AddMinutes(-1)),
            new SessionPickerEntry("s2", "Second", "/repo/b", "m", false, LastActivityAt: now.AddMinutes(-5)),
            new SessionPickerEntry("s3", "Pinned old", "/repo/a", "m", false, LastActivityAt: now.AddDays(-3), IsPinned: true),
            new SessionPickerEntry("s4", "Earlier", "/repo/a", "m", false, LastActivityAt: now.AddDays(-4)),
        ]);

        await Assert.That(picker.State.Groups[0]).IsEqualTo("Pinned");
        await Assert.That(picker.State.Groups[1]).IsEqualTo("Today");
        await Assert.That(picker.State.Groups[2]).IsEqualTo("Earlier");
        await Assert.That(picker.State.TryGetSelected(out SessionPickerEntry first)).IsTrue();
        await Assert.That(first.Title).IsEqualTo("Pinned old");

        var buffer = TestRender.Buffer(100, 24);
        picker.Paint(buffer, new Rect(0, 0, 100, 24));
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("Pinned");
        await Assert.That(art).Contains("Today");
        await Assert.That(art).Contains("Earlier");
        await Assert.That(art).Contains("Pinned old");
        await Assert.That(art).Contains("First");
        await Assert.That(art).Contains("Second");

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Down));
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(actions.Opened!.SessionId).IsEqualTo("s1");
        await Assert.That(picker.Visible).IsFalse();
    }

    private sealed class OpenRecorder : ISessionPickerActions
    {
        public SessionPickerEntry? Opened { get; private set; }
        public void Open(SessionPickerEntry entry) => Opened = entry;
        public void Rename(SessionPickerEntry entry, string title) { }
        public void Delete(SessionPickerEntry entry) { }
        public void New() { }
        public void Retry() { }
        public void Pin(SessionPickerEntry entry) { }
        public void PreviewRequested(SessionPickerEntry entry) { }
    }

    [Test]
    public async Task SessionPicker_ShowsCurrentMarkerStatusAgePreviewAndHints()
    {
        var now = new DateTimeOffset(2026, 1, 5, 12, 0, 0, TimeSpan.Zero);
        var picker = new SessionPickerOverlay(new SessionPickerUiState { Clock = () => now });
        picker.Show([
            new SessionPickerEntry(
                "s1", "Fix login", "/repo/alpha", "abc12345", IsActive: true,
                LastActivityAt: now.AddHours(-2), MessageCount: 12, Model: "kilocode/hy3",
                Status: SessionPickerStatus.Running, Agent: "code", Branch: "main", IsDirty: true,
                RecentPrompt: "Fix the login flow", Tokens: 120),
            new SessionPickerEntry(
                "s2", "Write docs", "/repo/beta", "def67890", IsActive: false,
                LastActivityAt: now.AddDays(-3), MessageCount: 1, Model: "openai/gpt",
                Status: SessionPickerStatus.Permission),
        ]);

        var buffer = TestRender.Buffer(100, 24);
        picker.Paint(buffer, new Rect(0, 0, 100, 24));
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("SESSIONS");
        await Assert.That(art).Contains("selected");
        await Assert.That(art).Contains("running");
        await Assert.That(art).Contains("pinned");
        await Assert.That(art).Contains("dirty");
        await Assert.That(art).Contains("Search sessions");
        await Assert.That(art).Contains("Current project");
        await Assert.That(art).Contains("All projects");
        await Assert.That(art).Contains("2 sessions");
        await Assert.That(art).Contains("2 projects");
        await Assert.That(art).Contains("Fix login");
        await Assert.That(art).Contains("Write docs");
        await Assert.That(art).Contains("2h");
        await Assert.That(art).Contains("3d");
        await Assert.That(art).Contains("run");
        await Assert.That(art).Contains("!");
        await Assert.That(art).Contains("Ctrl+R");
        await Assert.That(art).Contains("Esc close");
        await Assert.That(art).Contains("Space preview");

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.End));
        _ = picker.HandleKey(KeyEvent.Char(new Rune(' ')));
        var previewBuffer = TestRender.Buffer(100, 24);
        picker.Paint(previewBuffer, new Rect(0, 0, 100, 24));
        string previewArt = TestRender.Art(previewBuffer);
        await Assert.That(previewArt).Contains("openai/gpt");
        await Assert.That(previewArt).Contains("/repo/beta");
        await Assert.That(previewArt).Contains("awaiting permission");

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Home));
        var firstBuffer = TestRender.Buffer(100, 24);
        picker.Paint(firstBuffer, new Rect(0, 0, 100, 24));
        string firstPreview = TestRender.Art(firstBuffer);
        await Assert.That(firstPreview).Contains("kilocode/hy3");
        await Assert.That(firstPreview).Contains("Fix the login flow");
        await Assert.That(firstPreview).Contains("main (dirty)");
        await Assert.That(firstPreview).Contains("messages  12 · 120 tokens");

        await Assert.That(SessionRowProjection.FormatAge(now.AddSeconds(-20), now)).IsEqualTo("just now");
        await Assert.That(SessionRowProjection.FormatAge(now.AddMinutes(-5), now)).IsEqualTo("5m ago");
        await Assert.That(SessionRowProjection.FormatAge(now.AddHours(-3), now)).IsEqualTo("3h ago");
        await Assert.That(SessionRowProjection.FormatAge(now.AddDays(-2), now)).IsEqualTo("2d ago");
    }

    [Test]
    public async Task SessionPicker_ScrollingKeepsSelectionVisible()
    {
        var now = new DateTimeOffset(2026, 1, 5, 12, 0, 0, TimeSpan.Zero);
        var entries = new List<SessionPickerEntry>
        {
            new("active", "Active older", "/repo/zeta", IsActive: true, LastActivityAt: now.AddDays(-5)),
            new("newest", "Newest elsewhere", "/repo/alpha", LastActivityAt: now.AddDays(-1)),
        };
        for (int i = 0; i < 18; i++)
        {
            entries.Add(new SessionPickerEntry(
                $"m{i:00}", $"Many {i:00}", "/repo/many", LastActivityAt: now.AddMinutes(-(i + 1))));
        }

        var state = new SessionPickerUiState { Clock = () => now };
        state.Scope = SessionListScope.AllProjects;
        var picker = new SessionPickerOverlay(state);
        picker.Show(entries);
        await Assert.That(picker.State.Groups[0]).IsEqualTo("Today");
        await Assert.That(picker.State.Groups[1]).IsEqualTo("Earlier");

        var buffer = TestRender.Buffer(90, 14);
        var viewport = new Rect(0, 0, 90, 14);
        picker.Paint(buffer, viewport);
        string firstArt = TestRender.Art(buffer);
        await Assert.That(firstArt).Contains("20 sessions");
        await Assert.That(firstArt).Contains("Today");
        await Assert.That(firstArt).Contains("Many 00");
        await Assert.That(firstArt).Contains("1-7 / 22");

        for (int i = 0; i < 8; i++)
        {
            _ = picker.HandleKey(KeyEvent.Simple(KeyCode.PageDown));
        }

        var scrolled = TestRender.Buffer(90, 14);
        picker.Paint(scrolled, viewport);
        string scrolledArt = TestRender.Art(scrolled);
        await Assert.That(scrolledArt).Contains("Active older");
        await Assert.That(scrolledArt).Contains("16-22 / 22");

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Home));
        var home = TestRender.Buffer(90, 14);
        picker.Paint(home, viewport);
        string homeArt = TestRender.Art(home);
        await Assert.That(homeArt).Contains("Many 00");
        await Assert.That(homeArt).Contains("1-8 / 22");

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.End));
        var end = TestRender.Buffer(90, 14);
        picker.Paint(end, viewport);
        string endArt = TestRender.Art(end);
        await Assert.That(endArt).Contains("Active older");
        await Assert.That(endArt).Contains("15-22 / 22");
    }

    [Test]
    public async Task SessionPicker_SidebarHeaderClickPath()
    {
        var sidebar = new Rect(78, 0, 42, 23);
        await Assert.That(SideBarView.TryHitHeader(sidebar, 80, 0)).IsTrue();
        await Assert.That(SideBarView.TryHitHeader(sidebar, 80, 1)).IsFalse();
        await Assert.That(SideBarView.TryHitHeader(sidebar, 20, 0)).IsFalse();
    }

    [Test]
    public async Task OverlayBackdrop_DimsCanvasOutsideBox_AndIsStaticUnderReducedMotion()
    {
        ChatPalette.PinFrame();
        try
        {
            var buffer = TestRender.Buffer(30, 10);
            var fill = Cell.From(new Rune('x'), new CellStyle(ChatPalette.Text, ChatPalette.Bg));
            buffer.Fill(new Rect(0, 0, 30, 10), in fill);
            MotionPreference.SetOverrideForTests(true);
            OverlayBackdrop.DimOutside(buffer, new Rect(0, 0, 30, 10), new Rect(10, 2, 10, 4));
            var dimmed = buffer.Get(0, 0);
            var untouched = buffer.Get(12, 3);
            await Assert.That(dimmed.Rune).IsEqualTo((int)'x');
            PackedColor expectedFg = PanelFx.Lerp(ChatPalette.Bg, ChatPalette.Text, 1.0 - OverlayBackdrop.DimAlpha);
            await Assert.That(dimmed.Style.Fg).IsEqualTo(expectedFg);
            await Assert.That(untouched.Style.Fg).IsEqualTo(ChatPalette.Text);
        }
        finally
        {
            MotionPreference.SetOverrideForTests(null);
            ChatPalette.UnpinFrame();
        }
    }

    [Test]
    public async Task CommandLauncher_HasShortcutHints_LiveSearchAndRecent()
    {
        var palette = OpenLauncher();
        var buffer = TestRender.Buffer(60, 16);
        palette.Paint(buffer, new Rect(2, 1, 56, 15));
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("Ctrl+,");
        await Assert.That(art).Contains("Ctrl+T");

        CommandItem? committed = null;
        palette.Controller.PushFrame(
            new PaletteFrame("Actions", "", CommandPaletteCatalog.GetLauncherCatalog(), ActionId: CommandPaletteActions.ExecuteItem),
            onCommitAsync: (item, _) =>
            {
                committed = item;
                palette.Controller.Hide();
                return Task.CompletedTask;
            });
        foreach (char c in "settings")
        {
            _ = palette.HandleKey(KeyEvent.Char(new Rune(c)));
        }

        await Assert.That(palette.State.Results.Length).IsGreaterThanOrEqualTo(1);
        await Assert.That(palette.State.Results[0].Id).IsEqualTo("settings");
        _ = palette.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        _ = await palette.Controller.ExecutePendingAsync(CancellationToken.None);
        await Assert.That(committed!.Id).IsEqualTo("settings");
        await Assert.That(palette.State.RecentItems.Length).IsEqualTo(1);

        palette.Controller.ShowLauncher(CommandPaletteCatalog.GetLauncherCatalog());
        string recentArt = TestRender.Art(Paint(palette, 60, 14));
        await Assert.That(recentArt).Contains("Recent");
        await Assert.That(recentArt).Contains("Settings");
    }

    private static ScreenBuffer Paint(CommandPaletteView palette, int width, int height)
    {
        var buffer = TestRender.Buffer(width, height);
        palette.Paint(buffer, new Rect(0, 0, width, height));
        return buffer;
    }

    [Test]
    public async Task ComposerBadge_ShowsVimModesOnlyWhenVimEnabled_OtherwiseReadiness()
    {
        var composer = new ComposerController();
        var panel = new ComposerPanel("c", composer, 10, 4)
        {
            ShowChrome = true,
            ShowFeedback = true,
            AgentBusy = false,
            VimEnabled = false,
        };
        panel.Rect = new Rect(0, 0, 40, 4);
        var buffer = TestRender.Buffer(40, 4);
        panel.Paint(buffer);
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("READY");
        await Assert.That(art).DoesNotContain("INSERT");
        await Assert.That(art).DoesNotContain("VIM:");

        panel.AgentBusy = true;
        panel.Paint(buffer);
        await Assert.That(TestRender.Art(buffer)).Contains("BUSY");

        panel.VimEnabled = true;
        panel.VimNormalMode = false;
        panel.Paint(buffer);
        await Assert.That(TestRender.Art(buffer)).Contains("VIM:INSERT");

        panel.VimNormalMode = true;
        panel.Paint(buffer);
        await Assert.That(TestRender.Art(buffer)).Contains("VIM:NORMAL");

        panel.VimEnabled = false;
        panel.AgentBusy = false;
        composer.EnqueueQueued("queued prompt");
        panel.Paint(buffer);
        await Assert.That(TestRender.Art(buffer)).Contains("QUEUED");
    }

    [Test]
    public async Task SystemBlock_ErrorNotice_HasNoOrphanRightRail()
    {
        var block = new SystemBlock("⚠ connection lost — reconnecting…", isError: true);
        var buffer = TestRender.Buffer(60, 1);
        block.Paint(TestRender.Ctx(buffer, 60, 1));
        await Assert.That(buffer.Get(59, 0).Rune).IsNotEqualTo((int)'▎');
        await Assert.That(TestRender.Art(buffer)).Contains("connection lost");
    }

    [Test]
    public async Task StatusViewModel_HidesEmptyPriceSegment()
    {
        var vm = new StatusViewModel { Model = "m", Mode = StatusBarMode.Idle };
        vm.SetUsage(100, 20, costUsd: null);
        var ws = new StatusSeg[8];
        int n = vm.BuildSegments(ws);
        string row = string.Join(" | ", ws.Take(n).Select(s => s.Text));
        await Assert.That(row).DoesNotContain("—");
        await Assert.That(row).DoesNotContain("$");
    }
}
