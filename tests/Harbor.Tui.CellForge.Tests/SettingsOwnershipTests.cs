using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Tui.CellForge;
using Harbor.Tui.CellForge.Panels;
using Harbor.Tui.CellForge.Widgets;

namespace Harbor.Tui.CellForge.Tests;

[NotInParallel]
public class SettingsOwnershipTests
{
    private sealed class MemorySettingsStore : ISettingsStore
    {
        public UiSettings Value { get; private set; } = UiSettings.Default;
        public int Saves { get; private set; }

        public Result<UiSettings> Load() => Result.Success(Value);

        public Result Save(UiSettings settings)
        {
            Saves++;
            Value = settings;
            return Result.Success();
        }
    }

    private static void TypeText(SettingsEditorState state, string text)
    {
        foreach (char c in text)
        {
            _ = state.HandleKey(KeyEvent.Char(new Rune(c)));
        }
    }

    private static void Backspaces(SettingsEditorState state, int count)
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
    public async Task SettingsEditorState_NavigationSearchThemePreviewAndResetTransitions()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var editor = new SettingsEditorState(controller);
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
    public async Task SettingsEditorState_InlineNumberEditValidatesAndEscCancels()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var editor = new SettingsEditorState(controller);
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
    public async Task SettingsEditorState_FallbackValidationAndShortcutCaptureAndPanelRefresh()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var editor = new SettingsEditorState(controller, new SettingsContext("hy3:free", "kilocode", "code")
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
}
