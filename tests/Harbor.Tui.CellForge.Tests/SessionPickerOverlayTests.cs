using System.Text;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Overlays;
using Harbor.Ui.App.SessionPicker;
using TUnit.Assertions;

namespace Harbor.Tui.CellForge.Tests;

public class SessionPickerOverlayTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 5, 12, 0, 0, TimeSpan.Zero);

    private sealed class RecordingActions : ISessionPickerActions
    {
        public List<string> Previews { get; } = [];
        public List<(string Id, string Title)> Renames { get; } = [];
        public List<string> Deletes { get; } = [];
        public List<string> Opens { get; } = [];
        public List<string> Pins { get; } = [];
        public int NewCalls { get; private set; }
        public int RetryCalls { get; private set; }

        public void Open(SessionPickerEntry entry) => Opens.Add(entry.SessionId);
        public void Rename(SessionPickerEntry entry, string title) => Renames.Add((entry.SessionId, title));
        public void Delete(SessionPickerEntry entry) => Deletes.Add(entry.SessionId);
        public void New() => NewCalls++;
        public void Retry() => RetryCalls++;
        public void Pin(SessionPickerEntry entry) => Pins.Add(entry.SessionId);
        public void PreviewRequested(SessionPickerEntry entry) => Previews.Add(entry.SessionId);
    }

    private static SessionPickerEntry Entry(
        string id,
        string title,
        string directory = "/repo/a",
        bool active = false,
        DateTimeOffset? at = null,
        bool pinned = false,
        bool busy = false,
        SessionPickerStatus status = SessionPickerStatus.None,
        string model = "kilocode/hy3",
        int messages = 0) =>
        new(
            id,
            title,
            directory,
            id,
            active,
            at ?? Now.AddMinutes(-5),
            messages,
            model,
            pinned,
            busy,
            status,
            "code",
            false,
            "main",
            string.Empty,
            0);

    private static SessionPickerOverlay Picker(
        DateTimeOffset? now = null,
        string? directory = null,
        SessionListScope? scope = null,
        ISessionPickerActions? actions = null)
    {
        var state = new SessionPickerUiState(actions)
        {
            Clock = () => now ?? Now,
        };
        var picker = new SessionPickerOverlay(state);
        if (directory is not null)
        {
            state.CurrentProjectDirectory = directory;
        }

        if (scope is not null)
        {
            state.Scope = scope.Value;
        }

        return picker;
    }

    private static string Paint(SessionPickerOverlay picker, int width = 100, int height = 24)
    {
        var buffer = TestRender.Buffer(width, height);
        picker.Paint(buffer, new Rect(0, 0, width, height));
        return TestRender.Art(buffer);
    }

    private static KeyEvent Ctrl(char c) => KeyEvent.Char(new Rune(c), KeyModifiers.Ctrl);

    [Test]
    public async Task Search_MatchesTitleAndMetadata_AndResetsSelection()
    {
        var picker = Picker();
        picker.Show([
            Entry("alpha", "Fix widget", "/repo/alpha", model: "kilocode/hy3"),
            Entry("beta", "Write docs", "/repo/beta", model: "openai/gpt"),
        ]);

        picker.State.SetQuery("openai");
        await Assert.That(picker.State.VisibleEntries.Count).IsEqualTo(1);
        await Assert.That(picker.State.VisibleEntries[0].SessionId).IsEqualTo("beta");

        picker.State.SetQuery("/repo/alpha");
        await Assert.That(picker.State.VisibleEntries.Count).IsEqualTo(1);
        await Assert.That(picker.State.VisibleEntries[0].SessionId).IsEqualTo("alpha");

        picker.State.SetQuery("main");
        await Assert.That(picker.State.VisibleEntries.Count).IsEqualTo(2);

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Backspace));
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Backspace));
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Backspace));
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Backspace));
        foreach (char c in "docs")
        {
            _ = picker.HandleKey(KeyEvent.Char(new Rune(c)));
        }

        await Assert.That(picker.State.Query).IsEqualTo("docs");
        await Assert.That(picker.State.VisibleEntries.Count).IsEqualTo(1);
        await Assert.That(picker.State.VisibleEntries[0].SessionId).IsEqualTo("beta");

        picker.State.SetQuery("nothing-matches");
        await Assert.That(picker.State.VisibleEntries.Count).IsEqualTo(0);
        await Assert.That(Paint(picker)).Contains("No sessions matching \"nothing-matches\"");
    }

    [Test]
    public async Task ScopeToggle_FiltersCurrentProject_AndCtrlAToggles()
    {
        var picker = Picker(directory: "/repo/a");
        picker.Show([
            Entry("a", "Alpha", "/repo/a"),
            Entry("b", "Beta", "/repo/b"),
        ]);

        await Assert.That(picker.State.Scope).IsEqualTo(SessionListScope.Cwd);
        await Assert.That(picker.State.VisibleEntries.Count).IsEqualTo(1);
        await Assert.That(picker.State.VisibleEntries[0].SessionId).IsEqualTo("a");
        await Assert.That(Paint(picker)).Contains("Current project");

        _ = picker.HandleKey(Ctrl('a'));
        await Assert.That(picker.State.Scope).IsEqualTo(SessionListScope.AllProjects);
        await Assert.That(picker.State.VisibleEntries.Count).IsEqualTo(2);
        await Assert.That(Paint(picker)).Contains("All projects");

        _ = picker.HandleKey(Ctrl('a'));
        await Assert.That(picker.State.Scope).IsEqualTo(SessionListScope.Cwd);
        await Assert.That(picker.State.VisibleEntries.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Preview_SpaceRequestsDataAndShowsMetadataAndRecentPrompt()
    {
        var actions = new RecordingActions();
        var picker = Picker(actions: actions);
        picker.Show([
            Entry("s1", "Fix login", "/repo/alpha", active: true, at: Now.AddMinutes(-1), status: SessionPickerStatus.Running, messages: 12),
            Entry("s2", "Write docs", "/repo/beta", at: Now.AddMinutes(-2)),
        ]);

        _ = picker.HandleKey(KeyEvent.Char(new Rune(' ')));
        await Assert.That(picker.State.PreviewVisible).IsTrue();
        await Assert.That(actions.Previews.Count).IsEqualTo(1);
        await Assert.That(actions.Previews[0]).IsEqualTo("s1");

        string withoutPrompt = Paint(picker);
        await Assert.That(withoutPrompt).Contains("kilocode/hy3");
        await Assert.That(withoutPrompt).Contains("/repo/alpha");
        await Assert.That(withoutPrompt).Contains("(no messages yet)");

        picker.State.UpdateEntryPreview("s1", 4, "Fix the login flow");
        string withPrompt = Paint(picker);
        await Assert.That(withPrompt).Contains("Fix the login flow");
        await Assert.That(withPrompt).Contains("messages  4");

        _ = picker.HandleKey(KeyEvent.Char(new Rune(' ')));
        await Assert.That(picker.State.PreviewVisible).IsFalse();
        await Assert.That(Paint(picker)).DoesNotContain("recent prompt");
    }

    [Test]
    public async Task Rename_CtrlR_CommitsInline_AndEscCancels()
    {
        var actions = new RecordingActions();
        var picker = Picker(actions: actions);
        picker.Show([Entry("s1", "Old")]);

        _ = picker.HandleKey(Ctrl('r'));
        await Assert.That(picker.State.IsRenaming).IsTrue();
        await Assert.That(picker.State.RenameDraft.HasValue).IsTrue();
        await Assert.That(picker.State.RenameDraft.Value).IsEqualTo("Old");
        await Assert.That(Paint(picker)).Contains("Old▏");

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        await Assert.That(picker.State.IsRenaming).IsFalse();
        await Assert.That(picker.Visible).IsTrue();

        _ = picker.HandleKey(Ctrl('r'));
        for (int i = 0; i < 3; i++)
        {
            _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Backspace));
        }

        foreach (char c in "New")
        {
            _ = picker.HandleKey(KeyEvent.Char(new Rune(c)));
        }

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(picker.State.IsRenaming).IsFalse();
        await Assert.That(actions.Renames.Count).IsEqualTo(1);
        await Assert.That(actions.Renames[0].Id).IsEqualTo("s1");
        await Assert.That(actions.Renames[0].Title).IsEqualTo("New");
        await Assert.That(picker.State.Entries[0].Title).IsEqualTo("New");
        await Assert.That(Paint(picker)).Contains("New");

        _ = picker.HandleKey(Ctrl('r'));
        for (int i = 0; i < 3; i++)
        {
            _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Backspace));
        }

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(picker.State.IsRenaming).IsTrue();
        await Assert.That(picker.State.Notice).Contains("empty");
        await Assert.That(actions.Renames.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Delete_TwoStepConfirm_MovingSelectionResetsConfirm()
    {
        var actions = new RecordingActions();
        var picker = Picker(actions: actions);
        picker.Show([
            Entry("s1", "First", at: Now.AddMinutes(-1)),
            Entry("s2", "Second", at: Now.AddMinutes(-2)),
        ]);

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Delete));
        await Assert.That(picker.State.DeleteArmedId.HasValue).IsTrue();
        await Assert.That(picker.State.DeleteArmedId.Value).IsEqualTo("s1");
        await Assert.That(Paint(picker)).Contains("Press Del again");
        await Assert.That(actions.Deletes.Count).IsEqualTo(0);

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Down));
        await Assert.That(picker.State.DeleteArmedId.HasNoValue).IsTrue();

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Delete));
        await Assert.That(picker.State.DeleteArmedId.HasValue).IsTrue();
        await Assert.That(picker.State.DeleteArmedId.Value).IsEqualTo("s2");
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Delete));
        await Assert.That(actions.Deletes.Count).IsEqualTo(1);
        await Assert.That(actions.Deletes[0]).IsEqualTo("s2");
        await Assert.That(picker.State.Entries.Count).IsEqualTo(1);
        await Assert.That(picker.State.Entries[0].SessionId).IsEqualTo("s1");
    }

    [Test]
    public async Task BusyAndCurrentGuard_BlocksDeleteAndRename()
    {
        var actions = new RecordingActions();
        var picker = Picker(actions: actions);
        picker.Show([
            Entry("current", "Current running", active: true, status: SessionPickerStatus.Running, at: Now.AddMinutes(-1)),
            Entry("busy", "Busy other", busy: true, at: Now.AddMinutes(-2)),
            Entry("free", "Free", at: Now.AddMinutes(-3)),
        ]);

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Delete));
        await Assert.That(picker.State.Notice).Contains("busy");
        await Assert.That(picker.State.DeleteArmedId.HasNoValue).IsTrue();
        _ = picker.HandleKey(Ctrl('r'));
        await Assert.That(picker.State.IsRenaming).IsFalse();
        await Assert.That(picker.State.Notice).Contains("busy");

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Down));
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Delete));
        await Assert.That(picker.State.Notice).Contains("busy");
        _ = picker.HandleKey(Ctrl('r'));
        await Assert.That(picker.State.IsRenaming).IsFalse();

        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Down));
        _ = picker.HandleKey(Ctrl('r'));
        await Assert.That(picker.State.IsRenaming).IsTrue();
        await Assert.That(actions.Deletes.Count).IsEqualTo(0);
        await Assert.That(actions.Renames.Count).IsEqualTo(0);
    }

    [Test]
    public async Task New_CtrlN_RespectsBusyGuard()
    {
        var actions = new RecordingActions();
        var picker = Picker(actions: actions);
        picker.Show([Entry("s1", "First")]);

        picker.State.AgentBusy = true;
        _ = picker.HandleKey(Ctrl('n'));
        await Assert.That(actions.NewCalls).IsEqualTo(0);
        await Assert.That(picker.State.Notice).Contains("busy");

        picker.State.AgentBusy = false;
        _ = picker.HandleKey(Ctrl('n'));
        await Assert.That(actions.NewCalls).IsEqualTo(1);
    }

    [Test]
    public async Task States_Loading_Searching_Empty_AndErrorRetry()
    {
        var actions = new RecordingActions();
        var picker = Picker(actions: actions);
        picker.ShowLoading();
        await Assert.That(Paint(picker)).Contains("Loading sessions");

        picker.ShowError("disk gone");
        string errorArt = Paint(picker);
        await Assert.That(errorArt).Contains("Could not load sessions: disk gone");
        await Assert.That(errorArt).Contains("Enter retry");
        _ = picker.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(actions.RetryCalls).IsEqualTo(1);

        picker.State.SetQuery("");
        picker.Show(Array.Empty<SessionPickerEntry>());
        await Assert.That(Paint(picker)).Contains("No sessions available");

        picker.Show([Entry("s1", "First")]);
        picker.State.SetSearching(true);
        await Assert.That(Paint(picker)).Contains("Searching sessions");
        picker.State.SetSearching(false);
    }

    [Test]
    public async Task BoxPromotion_FullPageAt80_AndCenteredAt108()
    {
        var picker = Picker();
        picker.Show([Entry("s1", "First")]);

        Rect narrow = picker.ComputeBox(new Rect(0, 0, 80, 24));
        await Assert.That(narrow.X).IsEqualTo(0);
        await Assert.That(narrow.Y).IsEqualTo(0);
        await Assert.That(narrow.Width).IsEqualTo(80);
        await Assert.That(narrow.Height).IsEqualTo(24);

        Rect wide = picker.ComputeBox(new Rect(0, 0, 108, 34));
        await Assert.That(wide.Width).IsEqualTo(98);
        await Assert.That(wide.X).IsEqualTo(5);
        await Assert.That(wide.Y).IsGreaterThan(0);
    }

    [Test]
    public async Task Mouse_SelectsRowAndTogglesScope()
    {
        var picker = Picker(directory: "/repo/a", scope: SessionListScope.AllProjects);
        picker.Show([
            Entry("s1", "First", "/repo/a", at: Now.AddMinutes(-1)),
            Entry("s2", "Second", "/repo/a", at: Now.AddMinutes(-2)),
        ]);
        _ = Paint(picker, 100, 24);
        Rect box = picker.ComputeBox(new Rect(0, 0, 100, 24));
        await Assert.That(picker.TryHandleMouse(box.X + 8, box.Y + 5)).IsTrue();
        await Assert.That(picker.State.SelectedIndex).IsEqualTo(1);
    }
}
