using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Tui.CellForge;
using Harbor.Tui.CellForge.Widgets;

namespace Harbor.Tui.CellForge.Tests;

[NotInParallel]
public class SettingsWindowEditingTests
{
    private sealed class MemorySettingsStore : ISettingsStore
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
        await Assert.That(window.FocusOnControls).IsTrue();

        // Provider: Enter opens the selector, Down picks the next registered provider.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // provider
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(window.IsEditing).IsTrue();
        await Assert.That(window.EditDraft).IsEqualTo("kilocode");
        window.Paint(buffer, viewport);
        await Assert.That(TestRender.Art(buffer)).Contains("Edit Provider");
        await Assert.That(TestRender.Art(buffer)).Contains("Providers");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down));
        await Assert.That(window.EditDraft).IsEqualTo("openai");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(window.IsEditing).IsFalse();
        await Assert.That(state.Provider).IsEqualTo("openai");
        await Assert.That(applied.Count).IsEqualTo(1);
        await Assert.That(applied[0].Id).IsEqualTo("provider");
        await Assert.That(applied[0].Value).IsEqualTo("openai");

        // Model: type to filter the model list, pick a suggestion, and commit.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Up)); // model
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(window.IsEditing).IsTrue();
        Backspaces(window, window.EditDraft.Length);
        TypeText(window, "gpt");
        window.Paint(buffer, viewport);
        string filtered = TestRender.Art(buffer);
        await Assert.That(filtered).Contains("openai/gpt-4o");
        await Assert.That(filtered).DoesNotContain("kilocode/hy3:free");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down));
        await Assert.That(window.EditDraft).IsEqualTo("openai/gpt-4o");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(state.Provider).IsEqualTo("openai");
        await Assert.That(state.Model).IsEqualTo("gpt-4o");
        await Assert.That(applied[^1].Id).IsEqualTo("model");
        await Assert.That(applied[^1].Value).IsEqualTo("openai/gpt-4o");

        window.Paint(buffer, viewport);
        string committedArt = TestRender.Art(buffer);
        await Assert.That(committedArt).Contains("Model: < gpt-4o >");
        await Assert.That(committedArt).Contains("Provider: < openai >");

        // Agent: invalid value keeps the editor open and reports the error in the footer.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // provider
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Down)); // agent
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        Backspaces(window, window.EditDraft.Length);
        TypeText(window, "bad");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(window.IsEditing).IsTrue();
        await Assert.That(state.Agent).IsEqualTo("code");
        window.Paint(buffer, viewport);
        string errorArt = TestRender.Art(buffer);
        await Assert.That(errorArt).Contains("Unknown agent 'bad'");
        await Assert.That(errorArt).Contains("Esc cancel");

        // Esc cancels the editor without closing the settings window.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(window.IsEditing).IsFalse();
        await Assert.That(window.Visible).IsTrue();

        // A valid agent commits immediately.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        Backspaces(window, window.EditDraft.Length);
        TypeText(window, "plan");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(window.IsEditing).IsFalse();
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
        await Assert.That(window.IsEditing).IsTrue();
        await Assert.That(window.EditDraft).IsEqualTo("kilocode");

        window.Paint(buffer, viewport);
        // Editor suggestions start at box.Y + 4; second row is openai.
        await Assert.That(window.TryHandleMouse(rightX + 6, box.Y + 5)).IsTrue();
        await Assert.That(window.IsEditing).IsFalse();
        await Assert.That(state.Provider).IsEqualTo("openai");
        await Assert.That(applied.Count).IsEqualTo(1);
        await Assert.That(applied[0].Id).IsEqualTo("provider");
        await Assert.That(applied[0].Value).IsEqualTo("openai");

        // Clicking a category while editing cancels the editor and switches category.
        window.Paint(buffer, viewport);
        await Assert.That(window.TryHandleMouse(rightX + 4, box.Y + 3 + 1)).IsTrue();
        await Assert.That(window.IsEditing).IsTrue();
        await Assert.That(window.TryHandleMouse(box.X + 4, box.Y + 3)).IsTrue();
        await Assert.That(window.IsEditing).IsFalse();
        await Assert.That(window.CategoryTitle).IsEqualTo("Appearance");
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
        await Assert.That(window.TryHandleMouse(rightX + 30, box.Y + 3 + 1)).IsTrue(); // theme >>
        await Assert.That(controller.Current.Theme).IsEqualTo("harbor-dark");
        await Assert.That(window.TryHandleMouse(rightX + 1, box.Y + 3 + 1)).IsTrue(); // theme <<
        await Assert.That(controller.Current.Theme).IsEqualTo("system");

        // Sidebar width is row 7 in Appearance.
        await Assert.That(window.TryHandleMouse(rightX + 30, box.Y + 3 + 7)).IsTrue();
        await Assert.That(controller.Current.SidebarWidth).IsEqualTo(ShellChromeConfig.DefaultWidth + SideBarLayout.ResizeStep);
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Left));
        await Assert.That(controller.Current.SidebarWidth).IsEqualTo(ShellChromeConfig.DefaultWidth);

        // Value row via mouse opens the editor; editor Esc cancels.
        await Assert.That(window.TryHandleMouse(box.X + 4, box.Y + 2)).IsTrue(); // General
        window.Paint(buffer, viewport);
        box = window.ComputeBox(viewport);
        rightX = box.X + 2 + 19 + 2;
        await Assert.That(window.TryHandleMouse(rightX + 4, box.Y + 3 + 3)).IsTrue(); // agent
        await Assert.That(window.IsEditing).IsTrue();
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(window.IsEditing).IsFalse();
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
        Backspaces(window, window.EditDraft.Length);
        TypeText(window, "bad provider");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(window.IsEditing).IsTrue();

        var buffer = TestRender.Buffer(100, 30);
        window.Paint(buffer, new Rect(0, 0, 100, 30));
        await Assert.That(TestRender.Art(buffer)).Contains("Provider ID");

        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Up)); // model
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        Backspaces(window, window.EditDraft.Length);
        TypeText(window, "next-model");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(window.IsEditing).IsFalse();
        window.Paint(buffer, new Rect(0, 0, 100, 30));
        await Assert.That(TestRender.Art(buffer)).Contains("Model: < next-model >");

        // Explicit reference to a known provider switches both fields.
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        Backspaces(window, window.EditDraft.Length);
        TypeText(window, "openai/gpt-4o");
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(window.IsEditing).IsFalse();
        window.Paint(buffer, new Rect(0, 0, 100, 30));
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("Provider: < openai >");
        await Assert.That(art).Contains("Model: < gpt-4o >");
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

        // Footer hints are right-aligned on the bottom inner row.
        await Assert.That(TestRender.Art(buffer).Split('\n')[box.Bottom - 2]).Contains("Esc close");
        await Assert.That((char)buffer.Get(box.Right - 3, box.Bottom - 2).Rune).IsEqualTo('e');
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
}
