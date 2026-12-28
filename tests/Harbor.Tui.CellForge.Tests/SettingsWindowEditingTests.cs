using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Tui.CellForge;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Settings;

namespace Harbor.Tui.CellForge.Tests;

[NotInParallel]
public class SettingsWindowEditingTests
{
    private sealed class MemorySettingsStore : IClientPreferencesStore
    {
        public UiSettings Value { get; private set; } = UiSettings.Default;
        public int Saves { get; private set; }
        public bool FailNext { get; set; }

        public Result<UiSettings> Load() => Result.Success(Value);

        public Result Save(UiSettings settings)
        {
            if (FailNext)
            {
                return Result.Failure("disk full");
            }

            Saves++;
            Value = settings;
            return Result.Success();
        }
    }

    private sealed class SessionState
    {
        public string Model { get; set; } = "hy3:free";
        public string Provider { get; set; } = "kilocode";
        public string Agent { get; set; } = "code";
    }

    private static void TypeText(SettingsWindow window, string text)
    {
        foreach (char c in text)
        {
            _ = window.HandleKey(KeyEvent.Char(new Rune(c)));
        }
    }

    private static void Backspaces(SettingsWindow window, int count)
    {
        for (int i = 0; i < count; i++)
        {
            _ = window.HandleKey(KeyEvent.Simple(KeyCode.Backspace));
        }
    }

    private static SettingsContext SessionContext(
        SessionState state,
        List<(string Id, string Value)> applied,
        bool failAgentBad = true)
    {
        return new SettingsContext(state.Model, state.Provider, state.Agent)
        {
            ProviderChoices = ["kilocode", "openai"],
            ModelChoices = ["kilocode/hy3:free", "openai/gpt-4o"],
            AgentChoices = ["code", "plan"],
            ApplySessionValue = (id, value) =>
            {
                applied.Add((id, value));
                if (failAgentBad && id == "agent" && value == "bad")
                {
                    return Result.Failure<SettingsSessionValues>("Unknown agent 'bad'");
                }

                if (id == "model")
                {
                    string provider = state.Provider;
                    string model = value;
                    int slash = value.IndexOf('/');
                    if (slash > 0 && value.StartsWith("openai/", StringComparison.OrdinalIgnoreCase))
                    {
                        provider = "openai";
                        model = value[(slash + 1)..];
                    }

                    state.Provider = provider;
                    state.Model = model;
                }
                else if (id == "provider")
                {
                    state.Provider = value;
                }
                else if (id == "agent")
                {
                    state.Agent = value;
                }

                return Result.Success(new SettingsSessionValues(state.Model, state.Provider, state.Agent));
            },
        };
    }

    [Test]
    public async Task SettingsWindow_ModelProviderAgentEditThroughSelectorsAndCallback()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var state = new SessionState();
        var applied = new List<(string Id, string Value)>();
        var window = new SettingsWindow(controller, SessionContext(state, applied));
        window.Open();
        var viewport = new Rect(0, 0, 100, 30);
        var buffer = TestRender.Buffer(100, 30);
        window.Paint(buffer, viewport);

        // Enter from the category column moves focus into the controls.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(window.Editor.FocusOnControls).IsTrue();

        // Provider: Enter opens the selector, Down picks the next registered provider.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // provider
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(window.Editor.IsEditing).IsTrue();
        await Assert.That(window.Editor.EditDraft).IsEqualTo("kilocode");
        window.Paint(buffer, viewport);
        await Assert.That(TestRender.Art(buffer)).Contains("Edit Provider");
        await Assert.That(TestRender.Art(buffer)).Contains("Providers");
        await Assert.That(TestRender.Art(buffer)).DoesNotContain("Search settings");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down));
        await Assert.That(window.Editor.EditDraft).IsEqualTo("openai");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(window.Editor.IsEditing).IsFalse();
        await Assert.That(state.Provider).IsEqualTo("openai");
        await Assert.That(applied.Count).IsEqualTo(1);
        await Assert.That(applied[0].Id).IsEqualTo("provider");
        await Assert.That(applied[0].Value).IsEqualTo("openai");

        // Model: type to filter the model list, pick a suggestion, and commit.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Up)); // model
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(window.Editor.IsEditing).IsTrue();
        Backspaces(window, window.Editor.EditDraft.Length);
        TypeText(window, "gpt");
        window.Paint(buffer, viewport);
        string filtered = TestRender.Art(buffer);
        await Assert.That(filtered).Contains("openai/gpt-4o");
        await Assert.That(filtered).DoesNotContain("kilocode/hy3:free");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down));
        await Assert.That(window.Editor.EditDraft).IsEqualTo("openai/gpt-4o");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(state.Provider).IsEqualTo("openai");
        await Assert.That(state.Model).IsEqualTo("gpt-4o");
        await Assert.That(applied[^1].Id).IsEqualTo("model");
        await Assert.That(applied[^1].Value).IsEqualTo("openai/gpt-4o");

        window.Paint(buffer, viewport);
        string committedArt = TestRender.Art(buffer);
        await Assert.That(committedArt).Contains("gpt-4o ›");
        await Assert.That(committedArt).Contains("openai ›");
        await Assert.That(window.Editor.ControlIndex).IsEqualTo(0);

        // Agent: invalid value keeps the editor open and reports the error in the footer.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // provider
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // agent
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        Backspaces(window, window.Editor.EditDraft.Length);
        TypeText(window, "bad");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(window.Editor.IsEditing).IsTrue();
        await Assert.That(state.Agent).IsEqualTo("code");
        window.Paint(buffer, viewport);
        string errorArt = TestRender.Art(buffer);
        await Assert.That(errorArt).Contains("Unknown agent 'bad'");
        await Assert.That(errorArt).Contains("Esc cancel");

        // Esc cancels the editor without closing the settings window.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(window.Editor.IsEditing).IsFalse();
        await Assert.That(window.Visible).IsTrue();

        // A valid agent commits immediately.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        Backspaces(window, window.Editor.EditDraft.Length);
        TypeText(window, "plan");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(window.Editor.IsEditing).IsFalse();
        await Assert.That(state.Agent).IsEqualTo("plan");
        await Assert.That(applied[^1].Id).IsEqualTo("agent");
        await Assert.That(applied[^1].Value).IsEqualTo("plan");
    }

    [Test]
    public async Task SettingsWindow_ValueMouseClickOpensSelectorAndSuggestionClickCommits()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var state = new SessionState();
        var applied = new List<(string Id, string Value)>();
        var window = new SettingsWindow(controller, SessionContext(state, applied));
        window.Open();
        var viewport = new Rect(0, 0, 100, 30);
        var buffer = TestRender.Buffer(100, 30);
        window.Paint(buffer, viewport);
        Rect box = window.ComputeBox(viewport);
        int rightX = box.X + 2 + 19 + 2;

        // General rows: Session header 0, model 1, provider 2, agent 3.
        await Assert.That(window.TryHandleMouse(rightX + 4, box.Y + 3 + 2)).IsTrue();
        await Assert.That(window.Editor.IsEditing).IsTrue();
        await Assert.That(window.Editor.EditDraft).IsEqualTo("kilocode");

        window.Paint(buffer, viewport);
        // Editor suggestions start at box.Y + 4; second row is openai.
        await Assert.That(window.TryHandleMouse(rightX + 6, box.Y + 5)).IsTrue();
        await Assert.That(window.Editor.IsEditing).IsFalse();
        await Assert.That(state.Provider).IsEqualTo("openai");
        await Assert.That(applied.Count).IsEqualTo(1);
        await Assert.That(applied[0].Id).IsEqualTo("provider");
        await Assert.That(applied[0].Value).IsEqualTo("openai");

        // Clicking a category while editing cancels the editor and switches category.
        window.Paint(buffer, viewport);
        await Assert.That(window.TryHandleMouse(rightX + 4, box.Y + 3 + 1)).IsTrue();
        await Assert.That(window.Editor.IsEditing).IsTrue();
        await Assert.That(window.TryHandleMouse(box.X + 4, box.Y + 3)).IsTrue();
        await Assert.That(window.Editor.IsEditing).IsFalse();
        await Assert.That(window.Editor.CategoryTitle).IsEqualTo("Appearance");
    }

    [Test]
    public async Task SettingsWindow_AllControlKindsHandleKeyboardAndMouse()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var state = new SessionState();
        var applied = new List<(string Id, string Value)>();
        var window = new SettingsWindow(controller, SessionContext(state, applied));
        window.Open();
        var viewport = new Rect(0, 0, 100, 30);
        var buffer = TestRender.Buffer(100, 30);
        window.Paint(buffer, viewport);
        Rect box = window.ComputeBox(viewport);
        int rightX = box.X + 2 + 19 + 2;

        // Toggle via mouse click persists immediately.
        await Assert.That(window.TryHandleMouse(rightX + 4, box.Y + 3 + 6)).IsTrue();
        await Assert.That(controller.Current.ResumeCwd).IsTrue();
        await Assert.That(store.Value.ResumeCwd).IsTrue();

        // Toggle via Space in the controls column.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.End));
        _ = window.HandleKey(KeyEvent.Char(new Rune(' ')));
        await Assert.That(controller.Current.ResumeCwd).IsFalse();

        // Choice and Number via keyboard and mouse.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Tab));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // Appearance
        window.Paint(buffer, viewport);
        box = window.ComputeBox(viewport);
        rightX = box.X + 2 + 19 + 2;
        int rightW = box.Right - 2 - rightX;
        await Assert.That(window.TryHandleMouse(rightX + rightW - 3, box.Y + 3 + 1)).IsTrue(); // theme >>
        await Assert.That(window.Editor.ThemePreview).IsEqualTo("harbor-dark");
        await Assert.That(controller.Current.Theme).IsEqualTo("system");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(controller.Current.Theme).IsEqualTo("harbor-dark");
        await Assert.That(window.TryHandleMouse(rightX + 1, box.Y + 3 + 1)).IsTrue(); // theme <<
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(controller.Current.Theme).IsEqualTo("system");

        // Sidebar width is row 7 in Appearance.
        await Assert.That(window.TryHandleMouse(rightX + rightW - 3, box.Y + 3 + 7)).IsTrue();
        await Assert.That(controller.Current.SidebarWidth).IsEqualTo(ShellChromeConfig.DefaultWidth + SideBarLayout.ResizeStep);
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Left));
        await Assert.That(controller.Current.SidebarWidth).IsEqualTo(ShellChromeConfig.DefaultWidth);

        // Value row via mouse opens the editor; editor Esc cancels.
        await Assert.That(window.TryHandleMouse(box.X + 4, box.Y + 2)).IsTrue(); // General
        window.Paint(buffer, viewport);
        box = window.ComputeBox(viewport);
        rightX = box.X + 2 + 19 + 2;
        await Assert.That(window.TryHandleMouse(rightX + 4, box.Y + 3 + 3)).IsTrue(); // agent
        await Assert.That(window.Editor.IsEditing).IsTrue();
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(window.Editor.IsEditing).IsFalse();
        await Assert.That(window.Visible).IsTrue();
    }

    [Test]
    public async Task SettingsWindow_FallbackValidationCatchesInvalidProviderAndQualifiesModel()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var window = new SettingsWindow(controller, new SettingsContext("hy3:free", "kilocode", "code")
        {
            ProviderChoices = ["kilocode", "openai"],
            AgentChoices = ["code", "plan"],
        });
        window.Open();
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter)); // focus controls
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // provider
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        Backspaces(window, window.Editor.EditDraft.Length);
        TypeText(window, "bad provider");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(window.Editor.IsEditing).IsTrue();

        var buffer = TestRender.Buffer(100, 30);
        window.Paint(buffer, new Rect(0, 0, 100, 30));
        await Assert.That(TestRender.Art(buffer)).Contains("Provider ID");

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Up)); // model
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        Backspaces(window, window.Editor.EditDraft.Length);
        TypeText(window, "next-model");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(window.Editor.IsEditing).IsFalse();
        window.Paint(buffer, new Rect(0, 0, 100, 30));
        await Assert.That(TestRender.Art(buffer)).Contains("next-model ›");

        // Explicit reference to a known provider switches both fields.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        Backspaces(window, window.Editor.EditDraft.Length);
        TypeText(window, "openai/gpt-4o");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(window.Editor.IsEditing).IsFalse();
        window.Paint(buffer, new Rect(0, 0, 100, 30));
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("openai ›");
        await Assert.That(art).Contains("gpt-4o ›");
    }

    [Test]
    public async Task SettingsWindow_ChromeMatchesPaletteAndShowsErrorAndScrollbar()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var window = new SettingsWindow(controller, new SettingsContext("hy3:free", "kilocode", "code"));
        window.Open();
        var viewport = new Rect(0, 0, 100, 30);
        var buffer = TestRender.Buffer(100, 30);
        window.Paint(buffer, viewport);
        Rect box = window.ComputeBox(viewport);
        int rightX = box.X + 2 + 19 + 2;

        await Assert.That((char)buffer.Get(box.X, box.Y).Rune).IsEqualTo('╭');
        await Assert.That((char)buffer.Get(box.Right - 1, box.Bottom - 1).Rune).IsEqualTo('╯');
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("SETTINGS");
        await Assert.That(art).Contains("General");

        // Group headers match the command palette header style (muted bold, no rule).
        CellStyle headerCell = buffer.Get(rightX, box.Y + 3).Style;
        await Assert.That(headerCell.Fg).IsEqualTo(ChatPalette.Muted);
        await Assert.That((int)(headerCell.Attrs & StyleAttr.Bold)).IsNotEqualTo(0);
        await Assert.That(art).Contains("Session");

        // Focused control uses the shared focus ring and editable values are not dim.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right));
        window.Paint(buffer, viewport);
        CellStyle focused = buffer.Get(rightX, box.Y + 3 + 1).Style;
        await Assert.That(focused.Fg).IsEqualTo(PanelChrome.FocusRingStyle.Fg);
        await Assert.That((int)(focused.Attrs & StyleAttr.Bold)).IsNotEqualTo(0);
        CellStyle providerStyle = buffer.Get(rightX + 2, box.Y + 3 + 2).Style;
        await Assert.That(providerStyle.Fg).IsEqualTo(ChatPalette.ToolArgs.Fg);
        await Assert.That((int)(providerStyle.Attrs & StyleAttr.Dim)).IsEqualTo(0);

        // Footer hints are right-aligned on the bottom inner row; controls show
        // the layered Esc back hint.
        await Assert.That(TestRender.Art(buffer).Split('\n')[box.Bottom - 2]).Contains("Esc back");
        await Assert.That((char)buffer.Get(box.Right - 3, box.Bottom - 2).Rune).IsEqualTo('k');
        await Assert.That(buffer.Get(box.Right - 3, box.Bottom - 2).Style.Fg).IsEqualTo(ChatPalette.Dim.Fg);

        // Controller save failures appear in the footer while the window stays open.
        store.FailNext = true;
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // provider
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // agent
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // resume
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter)); // toggle Resume working directory
        window.Paint(buffer, viewport);
        string errorArt = TestRender.Art(buffer);
        await Assert.That(errorArt).Contains("disk full");
        await Assert.That(controller.Current.ResumeCwd).IsFalse();
        await Assert.That(window.Visible).IsTrue();
        store.FailNext = false;

        // A scrolling list paints the shared scrollbar on the border column.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Tab));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // Appearance
        var smallViewport = new Rect(0, 0, 60, 14);
        var smallBuffer = TestRender.Buffer(60, 14);
        window.Paint(smallBuffer, smallViewport);
        Rect smallBox = window.ComputeBox(smallViewport);
        bool thumbPainted = false;
        for (int y = smallBox.Y + 3; y < smallBox.Bottom - 2; y++)
        {
            if (smallBuffer.Get(smallBox.Right - 1, y).Rune == '█')
            {
                thumbPainted = true;
                break;
            }
        }

        await Assert.That(thumbPainted).IsTrue();
    }

    private static void FocusAppearance(SettingsWindow window)
    {
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // Appearance
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // controls
    }

    [Test]
    public async Task SettingsWindow_EditableControlsAutosaveEscKeepsAndResetConfirms()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var window = new SettingsWindow(controller);
        window.Open();
        var viewport = new Rect(0, 0, 100, 34);
        var buffer = TestRender.Buffer(100, 34);
        window.Paint(buffer, viewport);

        // Navigation alone never writes config.
        await Assert.That(store.Saves).IsEqualTo(0);
        FocusAppearance(window);
        for (int i = 0; i < 2; i++)
        {
            _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // tokenDetail -> sidebarPreset
        }

        await Assert.That(store.Saves).IsEqualTo(0);
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // left -> right preset
        await Assert.That(controller.Current.ShellPreset).IsEqualTo("right");
        await Assert.That(controller.Current.SidebarSide).IsEqualTo(SidebarSide.Right);
        await Assert.That(controller.Current.Sessions).IsEqualTo(ShellSessionsStyle.List);
        await Assert.That(store.Saves).IsEqualTo(1);
        await Assert.That(window.Editor.SelectedIsModified).IsTrue();

        window.Paint(buffer, viewport);
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("● autosaved");
        await Assert.That(art).Contains("‹ right ›");
        await Assert.That(art).Contains("Sidebar position*");
        await Assert.That(art).Contains("Scope");
        await Assert.That(art).Contains("User");

        // r arms a reset confirmation; Esc cancels it without closing.
        _ = window.HandleKey(KeyEvent.Char(new Rune('r')));
        await Assert.That(window.Editor.IsResetPending).IsTrue();
        window.Paint(buffer, viewport);
        await Assert.That(TestRender.Art(buffer)).Contains("Reset Sidebar position to default");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(window.Editor.IsResetPending).IsFalse();
        await Assert.That(window.Visible).IsTrue();
        await Assert.That(controller.Current.ShellPreset).IsEqualTo("right");

        // second r confirms and resets the row to its default.
        _ = window.HandleKey(KeyEvent.Char(new Rune('r')));
        _ = window.HandleKey(KeyEvent.Char(new Rune('r')));
        await Assert.That(window.Editor.IsResetPending).IsFalse();
        await Assert.That(controller.Current.ShellPreset).IsEqualTo("left");
        await Assert.That(controller.Current.SidebarSide).IsEqualTo(SidebarSide.Left);
        await Assert.That(window.Editor.SelectedIsModified).IsFalse();

        // Esc closes and keeps committed authentication-free changes.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Up)); // tokenDetail
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter)); // compact -> detailed
        await Assert.That(controller.Current.TokenMode).IsEqualTo(TokenDetailMode.Detailed);
        window.Paint(buffer, viewport);
        string controlArt = TestRender.Art(buffer);
        await Assert.That(controlArt).Contains("SETTINGS › Appearance");
        await Assert.That(controlArt).Contains("Esc back");

        // First Esc leaves the controls for the category list; second closes.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(window.Visible).IsTrue();
        await Assert.That(window.Editor.FocusOnControls).IsFalse();
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(window.Visible).IsFalse();
        await Assert.That(controller.Current.TokenMode).IsEqualTo(TokenDetailMode.Detailed);
        await Assert.That(store.Value.TokenMode).IsEqualTo(TokenDetailMode.Detailed);
    }

    [Test]
    public async Task SettingsWindow_ThemeStagesPreviewAndCommitsOnEnterOnly()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var window = new SettingsWindow(controller);
        window.Open();
        var viewport = new Rect(0, 0, 100, 34);
        var buffer = TestRender.Buffer(100, 34);
        FocusAppearance(window);

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // preview harbor-dark
        await Assert.That(window.Editor.ThemePreview).IsEqualTo("harbor-dark");
        await Assert.That(controller.Current.Theme).IsEqualTo("system");
        await Assert.That(store.Saves).IsEqualTo(0);

        // Moving away discards an uncommitted preview.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down));
        await Assert.That(window.Editor.ThemePreview).IsEqualTo(string.Empty);
        await Assert.That(store.Saves).IsEqualTo(0);
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Up));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right));
        await Assert.That(window.Editor.ThemePreview).IsEqualTo("harbor-dark");
        window.Paint(buffer, viewport);
        await Assert.That(TestRender.Art(buffer)).Contains("preview harbor-dark");

        // Esc cancels only the staged preview first.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(window.Visible).IsTrue();
        await Assert.That(window.Editor.ThemePreview).IsEqualTo(string.Empty);
        await Assert.That(controller.Current.Theme).IsEqualTo("system");
        await Assert.That(store.Saves).IsEqualTo(0);
        // A second Esc returns to the category list; a third closes.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(window.Visible).IsTrue();
        await Assert.That(window.Editor.FocusOnControls).IsFalse();
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(window.Visible).IsFalse();
        await Assert.That(store.Saves).IsEqualTo(0);

        window.Open();
        FocusAppearance(window);
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(window.Editor.ThemePreview).IsEqualTo(string.Empty);
        await Assert.That(controller.Current.Theme).IsEqualTo("harbor-dark");
        await Assert.That(store.Saves).IsEqualTo(1);
        await Assert.That(store.Value.Theme).IsEqualTo("harbor-dark");
    }

    [Test]
    public async Task SettingsWindow_InlineNumberEditorValidatesAndEscCancels()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var window = new SettingsWindow(controller);
        window.Open();
        var viewport = new Rect(0, 0, 100, 34);
        var buffer = TestRender.Buffer(100, 34);
        FocusAppearance(window);
        for (int i = 0; i < 4; i++)
        {
            _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // sidebarWidth
        }

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(window.Editor.IsEditing).IsTrue();
        await Assert.That(window.Editor.EditDraft).IsEqualTo("28");
        TypeText(window, "5");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(window.Editor.IsEditing).IsTrue();
        await Assert.That(controller.Current.SidebarWidth).IsEqualTo(28);
        window.Paint(buffer, viewport);
        string invalidArt = TestRender.Art(buffer);
        await Assert.That(invalidArt).Contains("between 22 and 40");
        await Assert.That(invalidArt).Contains("28");

        Backspaces(window, 3);
        TypeText(window, "36");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(window.Editor.IsEditing).IsFalse();
        await Assert.That(controller.Current.SidebarWidth).IsEqualTo(36);
        await Assert.That(store.Value.SidebarWidth).IsEqualTo(36);
        window.Paint(buffer, viewport);
        await Assert.That(TestRender.Art(buffer)).Contains("‹ 36 ›");

        // Esc cancels only the inline edit, keeping the window and last value.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        TypeText(window, "9");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(window.Editor.IsEditing).IsFalse();
        await Assert.That(window.Visible).IsTrue();
        await Assert.That(controller.Current.SidebarWidth).IsEqualTo(36);
    }

    [Test]
    public async Task SettingsWindow_SearchFiltersAcrossCategoriesAndEscClears()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var window = new SettingsWindow(controller);
        window.Open();
        var viewport = new Rect(0, 0, 100, 34);
        var buffer = TestRender.Buffer(100, 34);

        _ = window.HandleKey(KeyEvent.Char(new Rune('/')));
        await Assert.That(window.Editor.IsSearching).IsTrue();
        TypeText(window, "sidebar");
        await Assert.That(window.Editor.SearchQuery).IsEqualTo("sidebar");
        window.Paint(buffer, viewport);
        string filtered = TestRender.Art(buffer);
        await Assert.That(filtered).Contains("Search: sidebar");
        await Assert.That(filtered).Contains("Sidebar position");
        await Assert.That(filtered).Contains("Sidebar width");
        await Assert.That(filtered).DoesNotContain("Agent");

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Up));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down));
        await Assert.That(window.Editor.IsSearching).IsTrue();
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(window.Editor.IsSearching).IsFalse();
        await Assert.That(window.Editor.SearchQuery).IsEqualTo(string.Empty);
        await Assert.That(window.Visible).IsTrue();
        window.Paint(buffer, viewport);
        string backToCategory = TestRender.Art(buffer);
        await Assert.That(backToCategory).Contains("Model");
        await Assert.That(backToCategory).Contains("General");

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Tab));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down));
        await Assert.That(window.Editor.CategoryTitle).IsEqualTo("Appearance");

        _ = window.HandleKey(KeyEvent.Char(new Rune('/')));
        TypeText(window, "zzzz");
        window.Paint(buffer, viewport);
        await Assert.That(TestRender.Art(buffer)).Contains("No settings match \"zzzz\"");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(window.Visible).IsTrue();
        await Assert.That(window.Editor.IsSearching).IsFalse();
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(window.Visible).IsTrue();
        await Assert.That(window.Editor.FocusOnControls).IsFalse();
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(window.Visible).IsFalse();
        await Assert.That(store.Saves).IsEqualTo(0);
    }

    [Test]
    public async Task SettingsWindow_SubPickerReturnsToSameRowAndProviderFiltersModels()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var state = new SessionState();
        var applied = new List<(string Id, string Value)>();
        var window = new SettingsWindow(controller, SessionContext(state, applied));
        window.Open();
        var viewport = new Rect(0, 0, 100, 34);
        var buffer = TestRender.Buffer(100, 34);
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter)); // focus model row

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(window.Editor.IsEditing).IsTrue();
        window.Paint(buffer, viewport);
        string modelOptions = TestRender.Art(buffer);
        await Assert.That(modelOptions).Contains("kilocode/hy3:free");
        await Assert.That(modelOptions).DoesNotContain("openai/gpt-4o");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(window.Editor.ControlIndex).IsEqualTo(0);

        // Change provider to openai; the model sub-picker now offers only its models.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // provider
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // openai
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(window.Editor.IsEditing).IsFalse();
        await Assert.That(window.Editor.ControlIndex).IsEqualTo(1);
        await Assert.That(state.Provider).IsEqualTo("openai");

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Up)); // model
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        window.Paint(buffer, viewport);
        string openaiOptions = TestRender.Art(buffer);
        await Assert.That(openaiOptions).Contains("openai/gpt-4o");
        await Assert.That(openaiOptions).DoesNotContain("kilocode/hy3:free");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // select suggestion
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(window.Editor.IsEditing).IsFalse();
        await Assert.That(window.Editor.ControlIndex).IsEqualTo(0);
        await Assert.That(state.Provider).IsEqualTo("openai");
        await Assert.That(state.Model).IsEqualTo("gpt-4o");
        window.Paint(buffer, viewport);
        await Assert.That(TestRender.Art(buffer)).Contains("gpt-4o ›");

        // Invalid model is refused while choices are known.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        Backspaces(window, window.Editor.EditDraft.Length);
        TypeText(window, "nope");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(window.Editor.IsEditing).IsTrue();
        window.Paint(buffer, viewport);
        await Assert.That(TestRender.Art(buffer)).Contains("Unknown model 'nope'");
    }

    [Test]
    public async Task SettingsWindow_HostHooksOpenModelProviderFlowsAndKeepRow()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        int modelCalls = 0;
        int providerCalls = 0;
        var context = new SettingsContext("hy3:free", "kilocode", "code")
        {
            ProviderChoices = ["kilocode", "openai"],
            AgentChoices = ["code"],
            OpenModelPicker = () =>
            {
                modelCalls++;
                return true;
            },
            OpenProviderAuth = () =>
            {
                providerCalls++;
                return true;
            },
        };
        var window = new SettingsWindow(controller, context);
        window.Open();
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter)); // focus model
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(modelCalls).IsEqualTo(1);
        await Assert.That(window.Editor.IsEditing).IsFalse();
        await Assert.That(window.Editor.ControlIndex).IsEqualTo(0);

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // provider
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(providerCalls).IsEqualTo(1);
        await Assert.That(window.Editor.IsEditing).IsFalse();
        await Assert.That(window.Editor.ControlIndex).IsEqualTo(1);

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Tab)); // category column
        for (int i = 0; i < 5; i++)
        {
            _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // General -> Keys
        }

        await Assert.That(window.Editor.CategoryTitle).IsEqualTo("Keys");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(providerCalls).IsEqualTo(2);
    }

    [Test]
    public async Task SettingsWindow_PromotesToFullPageAt80ColumnsAndKeepsSharedFrameAt96()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var window = new SettingsWindow(controller);
        window.Open();
        Rect narrow = window.ComputeBox(new Rect(0, 0, 80, 24));
        await Assert.That(narrow).IsEqualTo(new Rect(0, 0, 80, 24));
        var narrowBuffer = TestRender.Buffer(80, 24);
        window.Paint(narrowBuffer, new Rect(0, 0, 80, 24));
        string narrowArt = TestRender.Art(narrowBuffer);
        await Assert.That(narrowArt).Contains("SETTINGS");
        await Assert.That(narrowArt).Contains("● autosaved");
        await Assert.That(narrowArt).Contains("General");

        Rect wide = window.ComputeBox(new Rect(0, 0, 140, 40));
        await Assert.That(wide.Width).IsEqualTo(SettingsWindow.MaxWidth);
        await Assert.That(wide.Width).IsEqualTo(96);
        await Assert.That(wide.Height).IsLessThanOrEqualTo(SettingsWindow.MaxHeight);
    }

    private static SettingsContext PanelsContext() => new()
    {
        Panels =
        [
            new SettingsPanelOption("help", "Help"),
            new SettingsPanelOption("diff-preview", "Diff Preview"),
            new SettingsPanelOption("tools", "Tools"),
        ],
    };

    [Test]
    public async Task SettingsWindow_PanelsCategory_CyclesPlacementEnablesPanelsAndPreviewsLayoutLive()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var window = new SettingsWindow(controller, PanelsContext());
        window.Open();
        var viewport = new Rect(0, 0, 100, 34);
        var buffer = TestRender.Buffer(100, 34);
        window.Paint(buffer, viewport);

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // Appearance
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // Panels
        await Assert.That(window.Editor.CategoryTitle).IsEqualTo("Panels");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // focus controls: placement
        await Assert.That(window.Editor.FocusOnControls).IsTrue();

        window.Paint(buffer, viewport);
        string dockArt = TestRender.Art(buffer);
        await Assert.That(dockArt).Contains("Placement");
        await Assert.That(dockArt).Contains("‹ Right dock ›");
        await Assert.That(dockArt).Contains("Enable Help");
        await Assert.That(dockArt).Contains("Preview (active panel)");
        await Assert.That(dockArt).Contains("80x24 [HDR][CHAT 44][DOCK 36]");
        await Assert.That(dockArt).Contains("108x34 [SID 28][CHAT 44][DOCK 36]");
        await Assert.That(dockArt).Contains("140x40 [SID 28][CHAT 72][DOCK 40]");

        // Placement edit persists immediately and the preview updates on the same edit.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // Right dock -> Full page
        await Assert.That(controller.Current.Panels).IsEqualTo(ShellPanelsPlacement.Page);
        await Assert.That(store.Value.Panels).IsEqualTo(ShellPanelsPlacement.Page);
        await Assert.That(window.PanelPreviewLines[1]).IsEqualTo("108x34 [SID 28][PAGE 80]");
        window.Paint(buffer, viewport);
        string pageArt = TestRender.Art(buffer);
        await Assert.That(pageArt).Contains("‹ Full page ›");
        await Assert.That(pageArt).Contains("108x34 [SID 28][PAGE 80]");

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // Full page -> Right dock
        await Assert.That(controller.Current.Panels).IsEqualTo(ShellPanelsPlacement.Dock);
        await Assert.That(window.PanelPreviewLines[2]).IsEqualTo("140x40 [SID 28][CHAT 72][DOCK 40]");
        window.Paint(buffer, viewport);
        await Assert.That(TestRender.Art(buffer)).Contains("‹ Right dock ›");

        // Reset restores the explicit default after the confirmation press.
        _ = window.HandleKey(KeyEvent.Char(new Rune('r')));
        _ = window.HandleKey(KeyEvent.Char(new Rune('r')));
        await Assert.That(controller.Current.Panels).IsEqualTo(ShellPanelsPlacement.Dock);

        // Enable toggle: layout rows 0..2, then help 3 / diff 4 / tools 5.
        for (int i = 0; i < 5; i++)
        {
            _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down));
        }

        _ = window.HandleKey(KeyEvent.Char(new Rune(' ')));
        await Assert.That(controller.Current.IsPanelEnabled("tools")).IsFalse();
        await Assert.That(store.Value.DisabledPanels).IsEquivalentTo(new[] { "tools" });
        for (int i = 0; i < 3; i++)
        {
            _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // shortcut Tools
        }

        window.Paint(buffer, viewport);
        await Assert.That(TestRender.Art(buffer)).Contains("Alt+T (off)");
    }

    [Test]
    public async Task SettingsWindow_PanelPreview_ReflectsRightSidebarAndContextRail()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var window = new SettingsWindow(controller, PanelsContext());
        controller.Update(controller.Current.WithShellPreset("right"));

        await Assert.That(window.PanelPreviewLines[0]).IsEqualTo("80x24 [HDR][CHAT 44][DOCK 36]");
        await Assert.That(window.PanelPreviewLines[1]).IsEqualTo("108x34 [CHAT 44][DOCK 36][SID 28]");
        await Assert.That(window.PanelPreviewLines[2]).IsEqualTo("140x40 [CHAT 72][DOCK 40][SID 28]");
    }

    [Test]
    public async Task SettingsWindow_PanelsCategory_SetsDockSideAndWidthLive()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var window = new SettingsWindow(controller, PanelsContext());
        window.Open();
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // Appearance
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // Panels
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // placement
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // panel side
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // right -> left
        await Assert.That(controller.Current.PanelSide).IsEqualTo(SidebarSide.Left);
        await Assert.That(window.PanelPreviewLines[1]).IsEqualTo("108x34 [SID 28][DOCK 36][CHAT 44]");
        await Assert.That(window.PanelPreviewLines[2]).IsEqualTo("140x40 [SID 28][DOCK 40][CHAT 72]");

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // panel width
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter)); // edit number
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Backspace));
        _ = window.HandleKey(KeyEvent.Char(new Rune('4')));
        _ = window.HandleKey(KeyEvent.Char(new Rune('8')));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(controller.Current.PanelWidth).IsEqualTo(48);
        await Assert.That(store.Value.PanelWidth).IsEqualTo(48);
        await Assert.That(window.PanelPreviewLines[1]).IsEqualTo("108x34 [SID 28][DOCK 40][CHAT 40]");
        await Assert.That(window.PanelPreviewLines[2]).IsEqualTo("140x40 [SID 28][DOCK 48][CHAT 64]");

        // Out-of-range values are refused and leave the saved width intact.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Backspace));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Backspace));
        _ = window.HandleKey(KeyEvent.Char(new Rune('1')));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(controller.Current.PanelWidth).IsEqualTo(48);
        await Assert.That(window.Editor.IsEditing).IsTrue();
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Escape));
    }

    [Test]
    public async Task SettingsWindow_PanelsCategory_CapturesShortcutRefusesConflictsAndResets()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var window = new SettingsWindow(controller, PanelsContext());
        window.Open();
        var viewport = new Rect(0, 0, 100, 34);
        var buffer = TestRender.Buffer(100, 34);
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // Appearance
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // Panels
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Right)); // focus controls
        for (int i = 0; i < 8; i++)
        {
            _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // shortcut Tools
        }

        window.Paint(buffer, viewport);
        await Assert.That(TestRender.Art(buffer)).Contains("Alt+T");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(window.Editor.IsCapturingShortcut).IsTrue();
        window.Paint(buffer, viewport);
        await Assert.That(TestRender.Art(buffer)).Contains("press chord");

        // Conflict with another panel's default is refused with a clear reason.
        _ = window.HandleKey(KeyEvent.Char(new Rune('1'), KeyModifiers.Alt));
        await Assert.That(window.Editor.IsCapturingShortcut).IsTrue();
        await Assert.That(controller.Current.ShortcutForPanel("tools")).IsEqualTo("Alt+T");
        window.Paint(buffer, viewport);
        await Assert.That(TestRender.Art(buffer)).Contains("already used by Help");

        // Reserved shell chord is refused too.
        _ = window.HandleKey(KeyEvent.Char(new Rune('p'), KeyModifiers.Ctrl));
        await Assert.That(window.Editor.IsCapturingShortcut).IsTrue();
        window.Paint(buffer, viewport);
        await Assert.That(TestRender.Art(buffer)).Contains("reserved");

        // Valid chord persists immediately.
        _ = window.HandleKey(KeyEvent.Char(new Rune('h'), KeyModifiers.Ctrl | KeyModifiers.Shift));
        await Assert.That(window.Editor.IsCapturingShortcut).IsFalse();
        await Assert.That(controller.Current.ShortcutForPanel("tools")).IsEqualTo("Ctrl+Shift+H");
        await Assert.That(store.Value.PanelShortcuts!["tools"]).IsEqualTo("Ctrl+Shift+H");

        // Esc cancels a capture without changing the binding.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(window.Editor.IsCapturingShortcut).IsFalse();
        await Assert.That(controller.Current.ShortcutForPanel("tools")).IsEqualTo("Ctrl+Shift+H");
        await Assert.That(window.Visible).IsTrue();

        // Resetting the row restores the stable default.
        _ = window.HandleKey(KeyEvent.Char(new Rune('r')));
        _ = window.HandleKey(KeyEvent.Char(new Rune('r')));
        await Assert.That(controller.Current.ShortcutForPanel("tools")).IsEqualTo("Alt+T");
        await Assert.That(store.Value.PanelShortcuts).IsNull();
    }

    [Test]
    public async Task SettingsWindow_PanelsCategory_DisabledPanelRefusesShortcutCapture_AndMouseCycles()
    {
        var store = new MemorySettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var window = new SettingsWindow(controller, PanelsContext());
        window.Open();
        var viewport = new Rect(0, 0, 100, 34);
        var buffer = TestRender.Buffer(100, 34);
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down));
        window.Paint(buffer, viewport);
        Rect box = window.ComputeBox(viewport);
        int rightX = box.X + 2 + 19 + 2;
        int rightW = box.Right - 2 - rightX;
        int listTop = box.Y + 3;

        // Mouse right-half click on Placement cycles Right dock -> Full page.
        await Assert.That(window.TryHandleMouse(rightX + rightW - 3, listTop + 1)).IsTrue();
        await Assert.That(controller.Current.Panels).IsEqualTo(ShellPanelsPlacement.Page);

        // Mouse click on Enable Help toggles it off, then shortcut capture refuses.
        await Assert.That(window.TryHandleMouse(rightX + 4, listTop + 6)).IsTrue();
        await Assert.That(controller.Current.IsPanelEnabled("help")).IsFalse();
        for (int i = 0; i < 3; i++)
        {
            _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // shortcut Help (index 4)
        }

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(window.Editor.IsCapturingShortcut).IsFalse();
        window.Paint(buffer, viewport);
        await Assert.That(TestRender.Art(buffer)).Contains("Enable Help before assigning a shortcut");

        // Re-enabling restores the shortcut row.
        for (int i = 0; i < 3; i++)
        {
            _ = window.HandleKey(KeyEvent.Simple(KeyCode.Up)); // Enable Help
        }

        _ = window.HandleKey(KeyEvent.Char(new Rune(' ')));
        await Assert.That(controller.Current.IsPanelEnabled("help")).IsTrue();
        await Assert.That(controller.Current.ShortcutForPanel("help")).IsEqualTo("Alt+1");
    }
}
