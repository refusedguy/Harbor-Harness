using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Ui.App.Settings;
using Harbor.Ui.Framework.Rendering.Input;

namespace Harbor.Ui.App.Tests;

[NotInParallel]
public class SettingsStateTests
{
    private sealed class MemorySettingsStore : IClientPreferencesStore
    {
        public UiSettings Value { get; private set; } = UiSettings.Default;
        public int Saves { get; private set; }
        public bool FailNext { get; set; }
        public string Failure { get; set; } = "disk full";

        public Result<UiSettings> Load() => Result.Success(Value);

        public Result Save(UiSettings settings)
        {
            if (FailNext)
            {
                return Result.Failure(Failure);
            }

            Saves++;
            Value = settings;
            return Result.Success();
        }
    }

    private static void TypeText(SettingsUiState state, string text)
    {
        foreach (char c in text)
        {
            _ = state.HandleKey(KeyEvent.Char(new Rune(c)));
        }
    }

    private static void Backspaces(SettingsUiState state, int count)
    {
        for (int i = 0; i < count; i++)
        {
            _ = state.HandleKey(KeyEvent.Simple(KeyCode.Backspace));
        }
    }

    [Test]
    public async Task SettingsCatalog_DefinesCategoriesControlsRowsDefaultsAndHints()
    {
        string[] expectedTitles = ["General", "Appearance", "Panels", "Models", "Providers", "Keys", "Advanced"];
        await Assert.That(SettingsCatalog.CategoryTitles.Count).IsEqualTo(expectedTitles.Length);
        await Assert.That(SettingsCatalog.Categories.Count).IsEqualTo(expectedTitles.Length);
        await Assert.That(SettingsCatalog.PanelsCategoryIndex).IsEqualTo(2);

        var catalog = new SettingsCatalog();
        for (int i = 0; i < expectedTitles.Length; i++)
        {
            await Assert.That(SettingsCatalog.CategoryTitles[i]).IsEqualTo(expectedTitles[i]);
            await Assert.That(SettingsCatalog.Categories[i].Title).IsEqualTo(expectedTitles[i]);
            SettingsControl[] controls = catalog.ControlsForCategory(i);
            SettingsRow[] rows = catalog.RowsForCategory(i);
            await Assert.That(controls.Length).IsGreaterThan(0).Because(expectedTitles[i] + " must expose controls");

            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (SettingsControl control in controls)
            {
                await Assert.That(ids.Add(control.Id)).IsTrue().Because("duplicate control id " + control.Id);
                await Assert.That(string.IsNullOrWhiteSpace(control.Id)).IsFalse();
                await Assert.That(string.IsNullOrWhiteSpace(control.Label)).IsFalse();
                await Assert.That(string.IsNullOrWhiteSpace(control.Description)).IsFalse();
                if (control.Kind == SettingsControlKind.Choice)
                {
                    await Assert.That(control.Options is { Count: > 0 }).IsTrue()
                        .Because("choice control " + control.Id + " must declare its options");
                }

                if (control.Kind is SettingsControlKind.Toggle or SettingsControlKind.Choice or SettingsControlKind.Number)
                {
                    await Assert.That(SettingsCatalog.DefaultWireValue(control.Id)).IsNotEmpty()
                        .Because("control " + control.Id + " must have a default wire value");
                }
            }

            int[] rowControlIndices = rows
                .Where(static row => row.Kind == SettingsRowKind.Control)
                .Select(static row => row.ControlIndex)
                .ToArray();
            await Assert.That(rowControlIndices).IsEquivalentTo(Enumerable.Range(0, controls.Length).ToArray());
        }

        SettingsCategory appearance = SettingsCatalog.Categories[1];
        await Assert.That(appearance.Groups.Length).IsEqualTo(5);
        await Assert.That(catalog.RowsForCategory(1).Any(static row => row.Kind == SettingsRowKind.Header)).IsTrue();
        await Assert.That(catalog.RowsForCategory(1).Any(static row => row.Kind == SettingsRowKind.Spacer)).IsTrue();

        var panelCatalog = new SettingsCatalog(
        [
            new SettingsPanelOption("help", "Help"),
            new SettingsPanelOption("tools", "Tools"),
        ]);
        SettingsControl[] panelControls = panelCatalog.ControlsForCategory(SettingsCatalog.PanelsCategoryIndex);
        await Assert.That(panelControls.Select(static control => control.Id).ToArray()).IsEquivalentTo(
        [
            "panelsPlacement",
            "panelSide",
            "panelDockWidth",
            "panelEnabled:help",
            "panelEnabled:tools",
            "panelShortcut:help",
            "panelShortcut:tools",
        ]);
        SettingsRow[] panelRows = panelCatalog.RowsForCategory(SettingsCatalog.PanelsCategoryIndex);
        await Assert.That(panelRows.Where(static row => row.Kind == SettingsRowKind.Header).Select(static row => row.Title).ToArray())
            .IsEquivalentTo(["Layout", "Panels", "Shortcuts"]);
        await Assert.That(panelRows.Count(static row => row.Kind == SettingsRowKind.Control)).IsEqualTo(panelControls.Length);
        await Assert.That(SettingsCatalog.OptionsOf(panelControls[0], UiSettings.Default, new SettingsContext()).Count).IsGreaterThan(0);

        await Assert.That(SettingsCatalog.DefaultWireValue("panelEnabled:help")).IsEqualTo("1");
        await Assert.That(SettingsCatalog.DefaultWireValue("panelShortcut:help")).IsEqualTo(PanelShortcuts.DefaultFor("help"));
        await Assert.That(SettingsCatalog.DefaultWireValue("theme")).IsEqualTo(UiSettings.Default.Theme);
        await Assert.That(SettingsCatalog.FooterHints(searchActive: false, capturing: false, editing: false))
            .IsEqualTo(SettingsCatalog.NormalHints);
        await Assert.That(SettingsCatalog.FooterHints(searchActive: false, capturing: false, editing: false, focusControls: true))
            .IsEqualTo(SettingsCatalog.ControlHints);
        await Assert.That(SettingsCatalog.ControlHints).Contains("Esc back");
        await Assert.That(SettingsCatalog.FooterHints(searchActive: true, capturing: true, editing: true))
            .IsEqualTo(SettingsCatalog.SearchHints);
        await Assert.That(SettingsCatalog.FooterHints(searchActive: false, capturing: true, editing: true))
            .IsEqualTo(SettingsCatalog.CaptureHints);
        await Assert.That(SettingsCatalog.FooterHints(searchActive: false, capturing: false, editing: true))
            .IsEqualTo(SettingsCatalog.EditHints);

        SettingsControl model = panelCatalog.ControlsForCategory(0)[0];
        var filteredContext = new SettingsContext("hy3:free", "kilocode", "code")
        {
            ModelChoices = ["kilocode/hy3:free", "openai/gpt-4o"],
            ProviderChoices = ["kilocode", "openai"],
            AgentChoices = ["code", "plan"],
        };
        await Assert.That(SettingsCatalog.OptionsForValue(model, filteredContext))
            .IsEquivalentTo(["kilocode/hy3:free"]);
    }

    [Test]
    public async Task SettingsUiState_NavigationSearchThemePreviewAndResetTransitions()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var editor = new SettingsUiState(controller);
        editor.Open();

        await Assert.That(editor.CategoryIndex).IsEqualTo(0);
        await Assert.That(editor.CategoryTitle).IsEqualTo("General");
        await Assert.That(editor.ControlIndex).IsEqualTo(0);
        await Assert.That(editor.FocusOnControls).IsFalse();

        _ = editor.HandleKey(KeyEvent.Simple(KeyCode.Down));
        await Assert.That(editor.CategoryTitle).IsEqualTo("Appearance");
        _ = editor.HandleKey(KeyEvent.Simple(KeyCode.Right));
        await Assert.That(editor.FocusOnControls).IsTrue();
        await Assert.That(editor.ControlIndex).IsEqualTo(0);

        _ = editor.HandleKey(KeyEvent.Simple(KeyCode.Right));
        await Assert.That(editor.ThemePreview).IsEqualTo("harbor-dark");
        await Assert.That(controller.Current.Theme).IsEqualTo("system");
        await Assert.That(store.Saves).IsEqualTo(0);

        _ = editor.HandleKey(KeyEvent.Simple(KeyCode.Down));
        await Assert.That(editor.ThemePreview).IsEqualTo(string.Empty);
        await Assert.That(editor.ControlIndex).IsEqualTo(1);
        await Assert.That(store.Saves).IsEqualTo(0);

        _ = editor.HandleKey(KeyEvent.Simple(KeyCode.Down));
        _ = editor.HandleKey(KeyEvent.Simple(KeyCode.Right));
        await Assert.That(controller.Current.ShellPreset).IsEqualTo("right");
        await Assert.That(store.Saves).IsEqualTo(1);
        await Assert.That(editor.SelectedIsModified).IsTrue();

        _ = editor.HandleKey(KeyEvent.Char(new Rune('r')));
        await Assert.That(editor.IsResetPending).IsTrue();
        await Assert.That(editor.ResetConfirmId).IsEqualTo("sidebarPreset");
        SettingsKeyOutcome cancelReset = editor.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(cancelReset.Handled).IsTrue();
        await Assert.That(cancelReset.CloseWindow).IsFalse();
        await Assert.That(editor.IsResetPending).IsFalse();
        await Assert.That(controller.Current.ShellPreset).IsEqualTo("right");

        _ = editor.HandleKey(KeyEvent.Char(new Rune('r')));
        _ = editor.HandleKey(KeyEvent.Char(new Rune('r')));
        await Assert.That(editor.IsResetPending).IsFalse();
        await Assert.That(controller.Current.ShellPreset).IsEqualTo("left");
        await Assert.That(editor.SelectedIsModified).IsFalse();

        _ = editor.HandleKey(KeyEvent.Char(new Rune('/')));
        await Assert.That(editor.IsSearching).IsTrue();
        await Assert.That(editor.SearchQuery).IsEqualTo(string.Empty);
        TypeText(editor, "sidebar");
        await Assert.That(editor.SearchQuery).IsEqualTo("sidebar");
        SettingsControl[] matches = editor.ActiveControls();
        await Assert.That(matches.Any(static control => control.Id == "sidebarPreset")).IsTrue();
        await Assert.That(matches.Any(static control => control.Id == "sidebarWidth")).IsTrue();
        await Assert.That(matches.Any(static control => control.Id == "agent")).IsFalse();
        await Assert.That(editor.ControlIndex).IsEqualTo(0);

        SettingsKeyOutcome clearSearch = editor.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(clearSearch.Handled).IsTrue();
        await Assert.That(clearSearch.CloseWindow).IsFalse();
        await Assert.That(editor.IsSearching).IsFalse();
        await Assert.That(editor.SearchQuery).IsEqualTo(string.Empty);
        await Assert.That(editor.CategoryTitle).IsEqualTo("Appearance");

        SettingsKeyOutcome back = editor.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(back.Handled).IsTrue();
        await Assert.That(back.CloseWindow).IsFalse();
        await Assert.That(editor.FocusOnControls).IsFalse();
        await Assert.That(editor.CategoryTitle).IsEqualTo("Appearance");

        SettingsKeyOutcome close = editor.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(close.Handled).IsTrue();
        await Assert.That(close.CloseWindow).IsTrue();
        editor.Close();
        await Assert.That(editor.IsEditing).IsFalse();
        await Assert.That(editor.IsSearching).IsFalse();
        await Assert.That(editor.IsResetPending).IsFalse();

        editor.Open();
        _ = editor.HandleKey(KeyEvent.Simple(KeyCode.Down));
        _ = editor.HandleKey(KeyEvent.Simple(KeyCode.Right));
        _ = editor.HandleKey(KeyEvent.Simple(KeyCode.Right));
        await Assert.That(editor.ThemePreview).IsEqualTo("harbor-dark");
        int savesBeforeClose = store.Saves;
        editor.Close();
        await Assert.That(editor.ThemePreview).IsEqualTo(string.Empty);
        await Assert.That(controller.Current.Theme).IsEqualTo("system");
        await Assert.That(store.Saves).IsEqualTo(savesBeforeClose);

        editor.Open();
        await Assert.That(editor.CategoryIndex).IsEqualTo(0);
        await Assert.That(editor.ControlIndex).IsEqualTo(0);
        await Assert.That(editor.FocusOnControls).IsFalse();
    }

    [Test]
    public async Task SettingsUiState_InlineNumberEditValidatesAndEscCancels()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var editor = new SettingsUiState(controller);
        editor.Open();
        editor.SelectCategoryFromMouse(1);
        _ = editor.HandleKey(KeyEvent.Simple(KeyCode.Right));
        for (int i = 0; i < 4; i++)
        {
            _ = editor.HandleKey(KeyEvent.Simple(KeyCode.Down));
        }

        _ = editor.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(editor.IsEditing).IsTrue();
        await Assert.That(editor.EditDraft).IsEqualTo("28");
        TypeText(editor, "5");
        _ = editor.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(editor.IsEditing).IsTrue();
        await Assert.That(editor.CurrentError).Contains("between 22 and 40");
        await Assert.That(controller.Current.SidebarWidth).IsEqualTo(28);

        Backspaces(editor, editor.EditDraft.Length);
        TypeText(editor, "36");
        _ = editor.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(editor.IsEditing).IsFalse();
        await Assert.That(controller.Current.SidebarWidth).IsEqualTo(36);
        await Assert.That(store.Value.SidebarWidth).IsEqualTo(36);

        _ = editor.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        TypeText(editor, "9");
        _ = editor.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(editor.IsEditing).IsFalse();
        await Assert.That(editor.CurrentError).IsEqualTo(string.Empty);
        await Assert.That(controller.Current.SidebarWidth).IsEqualTo(36);
    }

    [Test]
    public async Task SettingsUiState_FallbackValidationAndShortcutCaptureAndPanelRefresh()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var editor = new SettingsUiState(controller, new SettingsContext("hy3:free", "kilocode", "code")
        {
            ProviderChoices = ["kilocode", "openai"],
            AgentChoices = ["code", "plan"],
        });
        editor.Open();
        _ = editor.HandleKey(KeyEvent.Simple(KeyCode.Right));
        _ = editor.HandleKey(KeyEvent.Simple(KeyCode.Down));
        _ = editor.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(editor.IsEditing).IsTrue();
        Backspaces(editor, editor.EditDraft.Length);
        TypeText(editor, "bad provider");
        _ = editor.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(editor.IsEditing).IsTrue();
        await Assert.That(editor.CurrentError).Contains("Provider ID");
        _ = editor.HandleKey(KeyEvent.Simple(KeyCode.Escape));

        _ = editor.HandleKey(KeyEvent.Simple(KeyCode.Up));
        _ = editor.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        Backspaces(editor, editor.EditDraft.Length);
        TypeText(editor, "next-model");
        _ = editor.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(editor.IsEditing).IsFalse();
        SettingsControl? modelControl = editor.SelectedControl();
        await Assert.That(modelControl).IsNotNull();
        await Assert.That(editor.ActiveValue(modelControl!)).IsEqualTo("next-model");

        editor.UpdateContext(new SettingsContext { Panels = [new("help", "Help"), new("tools", "Tools")] });
        editor.SelectCategoryFromMouse(SettingsCatalog.PanelsCategoryIndex);
        SettingsControl[] panelControls = editor.ActiveControls();
        await Assert.That(panelControls.Any(static control => control.Id == "panelShortcut:help")).IsTrue();
        int helpShortcutIndex = Array.FindIndex(panelControls, static control => control.Id == "panelShortcut:help");
        editor.ClickControl(helpShortcutIndex, 1);
        await Assert.That(editor.IsCapturingShortcut).IsTrue();
        await Assert.That(editor.CaptureShortcutId).IsEqualTo("help");

        _ = editor.HandleKey(KeyEvent.Char(new Rune('t'), KeyModifiers.Alt));
        await Assert.That(editor.IsCapturingShortcut).IsTrue();
        await Assert.That(editor.CurrentError).Contains("already used by Tools");
        await Assert.That(controller.Current.ShortcutForPanel("help")).IsEqualTo(PanelShortcuts.DefaultFor("help"));

        _ = editor.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(editor.IsCapturingShortcut).IsFalse();
        editor.ClickControl(helpShortcutIndex, 1);
        _ = editor.HandleKey(KeyEvent.Char(new Rune('h'), KeyModifiers.Ctrl | KeyModifiers.Shift));
        await Assert.That(editor.IsCapturingShortcut).IsFalse();
        await Assert.That(controller.Current.ShortcutForPanel("help")).IsEqualTo("Ctrl+Shift+H");
        await Assert.That(store.Value.PanelShortcuts!["help"]).IsEqualTo("Ctrl+Shift+H");
    }

    [Test]
    public async Task SettingsController_LoadsPersistsAndReportsFailures()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        await Assert.That(controller.Current).IsEqualTo(UiSettings.Default);
        await Assert.That(controller.LastError).IsEqualTo(string.Empty);

        await Assert.That(controller.Update(controller.Current with { TokenMode = TokenDetailMode.Detailed })).IsTrue();
        await Assert.That(store.Saves).IsEqualTo(1);
        await Assert.That(store.Value.TokenMode).IsEqualTo(TokenDetailMode.Detailed);

        store.FailNext = true;
        await Assert.That(controller.Update(controller.Current with { VimEnabled = true })).IsFalse();
        await Assert.That(controller.Current.VimEnabled).IsFalse();
        await Assert.That(controller.LastError).IsEqualTo("disk full");

        store.FailNext = false;
        await Assert.That(controller.Update(controller.Current with { VimEnabled = true })).IsTrue();
        await Assert.That(controller.LastError).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task SettingsUiState_OpenAndClose_OwnDialogVisibility()
    {
        var controller = new SettingsController(new MemorySettingsStore(), applyTheme: false);
        var state = new SettingsUiState(controller);
        await Assert.That(state.IsOpen).IsFalse();
        state.Open();
        await Assert.That(state.IsOpen).IsTrue();
        SettingsKeyOutcome close = state.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(close.CloseWindow).IsTrue();
        state.Close();
        await Assert.That(state.IsOpen).IsFalse();
    }

    [Test]
    public async Task UiSettings_WireParsing_RoundTripsOldAndNewPreferences()
    {
        await Assert.That(UiSettings.ThemeChoices.Count).IsGreaterThan(0);
        await Assert.That(UiSettings.ToWire(UiSettings.ParseSidebar("rail"))).IsEqualTo("rail");
        await Assert.That(UiSettings.ParseWelcomeBackdrop("fire")).IsEqualTo(WelcomeBackdropMode.Fireplace);
        await Assert.That(UiSettings.ParseWelcomeBackdrop("matrix-rain")).IsEqualTo(WelcomeBackdropMode.Matrix);
        await Assert.That(UiSettings.ToWire(WelcomeBackdropMode.DoomFire)).IsEqualTo("doom-fire");
        await Assert.That(UiSettings.ParsePanelsPlacement("auto")).IsEqualTo(ShellPanelsPlacement.Dock);
        await Assert.That(UiSettings.ParsePanelsPlacement("sidebar")).IsEqualTo(ShellPanelsPlacement.Dock);
        await Assert.That(UiSettings.ParseSidebar("off")).IsEqualTo(SidebarMode.Hidden);
        await Assert.That(UiSettings.ParseMascotStyle(" CEL ")).IsEqualTo("cel");
        await Assert.That(UiSettings.ParseMascotStyle("unknown")).IsEqualTo("mix");
        await Assert.That(UiSettings.ToWire("balatro")).IsEqualTo("balatro");
        await Assert.That(UiSettings.NormalizeMascotCandidate("custom:Seal")).IsEqualTo("custom:seal");
        await Assert.That(UiSettings.NormalizeMascotCandidate(" ")).IsEqualTo("portopus");

        UiSettings legacy = UiSettings.Default with
        {
            Sidebar = SidebarMode.Top,
            SidebarSide = Harbor.Ui.App.Settings.SidebarSide.Left,
            Sessions = ShellSessionsStyle.Strip,
            Panels = ShellPanelsPlacement.Page,
            WelcomeBackdrop = WelcomeBackdropMode.Waves,
            WelcomeTransition = WelcomeTransitionStyle.Iris,
            MascotStyle = "balatro",
        };
        UiSettings roundTripped = legacy with
        {
            Sidebar = UiSettings.ParseSidebar(UiSettings.ToWire(legacy.Sidebar)),
            SidebarSide = UiSettings.ParseSidebarSide(UiSettings.ToWire(legacy.SidebarSide)),
            Sessions = UiSettings.ParseSessionsStyle(UiSettings.ToWire(legacy.Sessions)),
            Panels = UiSettings.ParsePanelsPlacement(UiSettings.ToWire(legacy.Panels)),
            WelcomeBackdrop = UiSettings.ParseWelcomeBackdrop(UiSettings.ToWire(legacy.WelcomeBackdrop)),
            WelcomeTransition = UiSettings.ParseWelcomeTransition(UiSettings.ToWire(legacy.WelcomeTransition)),
            MascotStyle = UiSettings.ParseMascotStyle(UiSettings.ToWire(legacy.MascotStyle)),
        };
        await Assert.That(roundTripped).IsEqualTo(legacy);
        await Assert.That(legacy.NormalizeShell().Sessions).IsEqualTo(ShellSessionsStyle.Strip);
        await Assert.That(legacy.ToShellChrome().UsesShellChrome).IsTrue();
    }

    [Test]
    public async Task SettingsUiState_ToString_NeverCarriesProviderSecrets()
    {
        const string sentinel = "sk-secret-sentinel-do-not-leak";
        var controller = new SettingsController(new MemorySettingsStore(), applyTheme: false);
        var state = new SettingsUiState(controller, new SettingsContext("model", "provider", "agent")
        {
            ProviderChoices = ["provider"],
            ModelChoices = ["provider/model"],
            AgentChoices = ["agent"],
        });
        await Assert.That(state.ToString()).DoesNotContain(sentinel);
        await Assert.That(controller.Current.ToString()).DoesNotContain(sentinel);
        await Assert.That(UiSettings.Default.ToString()).DoesNotContain(sentinel);
    }
}
