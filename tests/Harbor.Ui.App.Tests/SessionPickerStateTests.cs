using System.Text;
using Harbor.Ui.App.Overlays;
using Harbor.Ui.App.SessionPicker;

namespace Harbor.Ui.App.Tests;

public sealed class SessionPickerStateTests
{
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
    private static readonly DateTimeOffset Now = new(2026, 1, 5, 12, 0, 0, TimeSpan.Zero);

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
        string detail = "",
        string agent = "code",
        string branch = "main",
        string recentPrompt = "",
        int messages = 0,
        int tokens = 0) =>
        new(
            id,
            title,
            directory,
            detail.Length > 0 ? detail : id,
            active,
            at ?? Now.AddMinutes(-5),
            messages,
            model,
            pinned,
            busy,
            status,
            agent,
            false,
            branch,
            recentPrompt,
            tokens);

    private static SessionPickerUiState NewState(ISessionPickerActions? actions = null)
    {
        var state = new SessionPickerUiState(actions);
        state.Clock = () => Now;
        return state;
    }

    [Test]
    public async Task Show_GroupsPinnedTodayEarlier_SortsGroupsAndSkipsNullEntries()
    {
        var state = NewState();
        state.Show([
            Entry("p-old", "Pinned old", at: Now.AddDays(-3), pinned: true),
            Entry("e1", "Earlier", at: Now.AddDays(-4)),
            Entry("t-old", "Today older", at: Now.AddMinutes(-9)),
            Entry("t-new", "Today newer", at: Now.AddMinutes(-2)),
            null!,
            Entry("p-new", "Pinned new", at: Now.AddHours(-1), pinned: true),
        ]);

        await Assert.That(state.Entries.Count).IsEqualTo(5);
        await Assert.That(state.Groups.ToArray()).IsEquivalentTo(new[] { "Pinned", "Today", "Earlier" });
        await Assert.That(state.VisibleEntries.Select(static e => e.SessionId).ToArray())
            .IsEquivalentTo(new[] { "p-new", "p-old", "t-new", "t-old", "e1" });
        await Assert.That(state.Rows.Count).IsEqualTo(8);
        await Assert.That(state.SelectedIndex).IsEqualTo(0);
        await Assert.That(state.SelectedRow).IsEqualTo(1);
        await Assert.That(state.TryGetSelected(out SessionPickerEntry selected)).IsTrue();
        await Assert.That(selected.SessionId).IsEqualTo("p-new");
    }

    [Test]
    public async Task Show_ResetsTransientState_AndClearsPreviewRequests()
    {
        var actions = new RecordingActions();
        var state = NewState(actions);
        state.Show([Entry("s1", "First")]);
        state.TogglePreview();
        state.SetQuery("first");
        state.TryBeginRename();
        state.SetNotice("warning");
        await Assert.That(actions.Previews.Count).IsEqualTo(1);

        state.Show([Entry("s1", "First"), Entry("s2", "Second")]);

        await Assert.That(state.Query).IsEqualTo(string.Empty);
        await Assert.That(state.Notice).IsEqualTo(string.Empty);
        await Assert.That(state.IsRenaming).IsFalse();
        await Assert.That(state.DeleteArmedId.HasNoValue).IsTrue();
        await Assert.That(state.PreviewVisible).IsFalse();
        await Assert.That(state.IsLoading).IsFalse();
        await Assert.That(state.IsSearching).IsFalse();
        await Assert.That(state.IsError).IsFalse();
        await Assert.That(state.ScrollRow).IsEqualTo(0);
        await Assert.That(state.SelectedIndex).IsEqualTo(0);

        state.TogglePreview();
        await Assert.That(actions.Previews.Count).IsEqualTo(2);
        await Assert.That(actions.Previews[1]).IsEqualTo("s1");
    }

    [Test]
    public async Task Scope_SetterRebuildsOnlyWhenOpen_AndToggleScopeResetsInteraction()
    {
        var state = NewState();
        state.CurrentProjectDirectory = "/repo/a";
        state.Scope = SessionListScope.AllProjects;
        await Assert.That(state.Scope).IsEqualTo(SessionListScope.AllProjects);

        state.Show([
            Entry("a", "Alpha", "/repo/a"),
            Entry("b", "Beta", "/repo/b"),
        ]);
        await Assert.That(state.VisibleEntries.Count).IsEqualTo(2);

        state.MoveSelection(1);
        state.TryDeleteSelected();
        state.TryBeginRename();
        state.Scope = SessionListScope.Cwd;
        await Assert.That(state.VisibleEntries.Count).IsEqualTo(1);
        await Assert.That(state.SelectedIndex).IsEqualTo(0);
        await Assert.That(state.DeleteArmedId.HasNoValue).IsTrue();
        await Assert.That(state.IsRenaming).IsFalse();
        await Assert.That(state.Notice).IsEqualTo(string.Empty);

        state.MoveSelectionTo(0);
        state.ToggleScope();
        await Assert.That(state.Scope).IsEqualTo(SessionListScope.AllProjects);
        await Assert.That(state.VisibleEntries.Count).IsEqualTo(2);
        await Assert.That(state.ScrollRow).IsEqualTo(0);
    }

    [Test]
    public async Task Query_FiltersMetadata_TrimsLeadingWhitespace_Truncates_AndResetsSelection()
    {
        var state = NewState();
        state.Show([
            Entry("alpha", "Fix widget", "/repo/alpha", model: "kilocode/hy3", detail: "d-alpha"),
            Entry("beta", "Write docs", "/repo/beta", model: "openai/gpt", detail: "d-beta", agent: "plan", branch: "docs"),
        ]);
        state.MoveSelection(1);
        state.TryBeginRename();
        state.SetNotice("stale");

        state.SetQuery("  gpt");
        await Assert.That(state.Query).IsEqualTo("gpt");
        await Assert.That(state.VisibleEntries.Count).IsEqualTo(1);
        await Assert.That(state.VisibleEntries[0].SessionId).IsEqualTo("beta");
        await Assert.That(state.SelectedIndex).IsEqualTo(0);
        await Assert.That(state.IsRenaming).IsFalse();
        await Assert.That(state.Notice).IsEqualTo(string.Empty);

        state.SetQuery("/repo/alpha");
        await Assert.That(state.VisibleEntries.Single().SessionId).IsEqualTo("alpha");
        state.SetQuery("plan");
        await Assert.That(state.VisibleEntries.Single().SessionId).IsEqualTo("beta");
        state.SetQuery("d-alpha");
        await Assert.That(state.VisibleEntries.Single().SessionId).IsEqualTo("alpha");

        string longQuery = new('x', SessionPickerUiState.MaxQueryLength + 20);
        state.SetQuery(longQuery);
        await Assert.That(state.Query.Length).IsEqualTo(SessionPickerUiState.MaxQueryLength);

        state.SetQuery("ab");
        state.RemoveLastQueryChar();
        await Assert.That(state.Query).IsEqualTo("a");
        state.AppendQueryChar(new Rune('b'));
        await Assert.That(state.Query).IsEqualTo("ab");
        state.SetQuery(new string('q', SessionPickerUiState.MaxQueryLength));
        state.AppendQueryChar(new Rune('z'));
        await Assert.That(state.Query.Length).IsEqualTo(SessionPickerUiState.MaxQueryLength);
        state.SetQuery(string.Empty);
        state.RemoveLastQueryChar();
        await Assert.That(state.Query).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Selection_MovesClampAndClearTransientState()
    {
        var state = NewState();
        state.Show([
            Entry("s1", "First", at: Now.AddMinutes(-1)),
            Entry("s2", "Second", at: Now.AddMinutes(-2)),
            Entry("s3", "Third", at: Now.AddMinutes(-3)),
        ]);

        state.MoveSelection(1);
        await Assert.That(state.SelectedIndex).IsEqualTo(1);
        state.TryDeleteSelected();
        state.TryBeginRename();
        state.SetNotice("stale");
        state.MoveSelectionTo(99);
        await Assert.That(state.SelectedIndex).IsEqualTo(2);
        await Assert.That(state.DeleteArmedId.HasNoValue).IsTrue();
        await Assert.That(state.IsRenaming).IsFalse();
        await Assert.That(state.Notice).IsEqualTo(string.Empty);

        state.MoveSelectionTo(-10);
        await Assert.That(state.SelectedIndex).IsEqualTo(0);
        state.MoveSelection(-1);
        await Assert.That(state.SelectedIndex).IsEqualTo(0);
        state.MoveSelection(999);
        await Assert.That(state.SelectedIndex).IsEqualTo(2);

        state.SetQuery("missing");
        await Assert.That(state.VisibleEntries.Count).IsEqualTo(0);
        state.MoveSelection(1);
        await Assert.That(state.SelectedIndex).IsEqualTo(0);
        await Assert.That(state.TryGetSelected(out _)).IsFalse();
        state.MoveSelectionTo(5);
        await Assert.That(state.SelectedIndex).IsEqualTo(0);
    }

    [Test]
    public async Task ScrollWindow_KeepsSelectionVisible_AndPullsGroupHeader()
    {
        var entries = new List<SessionPickerEntry>
        {
            Entry("active", "Active older", "/repo/zeta", active: true, at: Now.AddDays(-5)),
            Entry("newest", "Newest elsewhere", "/repo/alpha", at: Now.AddDays(-1)),
        };
        for (int i = 0; i < 18; i++)
        {
            entries.Add(Entry($"m{i:00}", $"Many {i:00}", "/repo/many", at: Now.AddMinutes(-(i + 1))));
        }

        var state = NewState();
        state.Scope = SessionListScope.AllProjects;
        state.Show(entries);

        await Assert.That(state.Rows.Count).IsEqualTo(22);
        await Assert.That(state.UpdateScrollWindow(8)).IsEqualTo(0);
        await Assert.That(state.FooterStatusText(8)).IsEqualTo("1-8 / 22 · 20 sessions");

        state.MoveSelectionTo(19);
        await Assert.That(state.SelectedIndex).IsEqualTo(19);
        await Assert.That(state.UpdateScrollWindow(8)).IsEqualTo(14);
        await Assert.That(state.FooterStatusText(8)).IsEqualTo("15-22 / 22 · 20 sessions");

        state.MoveSelectionTo(0);
        await Assert.That(state.UpdateScrollWindow(8)).IsEqualTo(0);
        await Assert.That(state.ScrollRow).IsEqualTo(0);
        await Assert.That(state.UpdateScrollWindow(100)).IsEqualTo(0);
        await Assert.That(state.FooterStatusText(100)).IsEqualTo("20 sessions · 3 projects");
    }

    [Test]
    public async Task FooterStatus_HidesWhileBusyAndCountsDistinctTrimmedProjects()
    {
        var state = NewState();
        state.Show([
            Entry("a", "Alpha", " /repo/a "),
            Entry("b", "Beta", "/repo/b"),
            Entry("c", "Gamma", "/repo/a"),
            Entry("d", "Delta", " "),
            Entry("e", "Epsilon", ""),
        ]);
        await Assert.That(state.ProjectCount).IsEqualTo(2);
        await Assert.That(state.FooterStatusText(100)).IsEqualTo("5 sessions · 2 projects");

        state.SetQuery("a");
        await Assert.That(state.FooterStatusText(100)).Contains("sessions");
        state.SetQuery("no-match");
        await Assert.That(state.FooterStatusText(100)).IsEqualTo(string.Empty);
        state.SetQuery(string.Empty);
        state.SetSearching(true);
        await Assert.That(state.FooterStatusText(100)).IsEqualTo(string.Empty);
        state.SetSearching(false);
        state.ShowLoading();
        await Assert.That(state.FooterStatusText(100)).IsEqualTo(string.Empty);
        state.ShowError("disk");
        await Assert.That(state.FooterStatusText(100)).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task Rename_StartsEditsValidatesAndCommitsTitle()
    {
        var state = NewState();
        state.Show([Entry("s1", "Old")]);

        state.TryBeginRename();
        await Assert.That(state.IsRenaming).IsTrue();
        await Assert.That(state.RenameDraft.Value).IsEqualTo("Old");
        state.AppendRenameChar(new Rune('x'));
        await Assert.That(state.RenameDraft.Value).IsEqualTo("Oldx");
        state.RemoveRenameChar();
        await Assert.That(state.RenameDraft.Value).IsEqualTo("Old");

        state.CancelRename();
        await Assert.That(state.IsRenaming).IsFalse();
        await Assert.That(state.Notice).IsEqualTo(string.Empty);

        state.TryBeginRename();
        for (int i = 0; i < 3; i++)
        {
            state.RemoveRenameChar();
        }

        await Assert.That(state.TryCommitRename(out _, out _)).IsFalse();
        await Assert.That(state.IsRenaming).IsTrue();
        await Assert.That(state.Notice).IsEqualTo("Title cannot be empty");

        state.CancelRename();
        state.TryBeginRename();
        state.AppendRenameChar(new Rune('x'));
        await Assert.That(state.TryCommitRename(out SessionPickerEntry updated, out string title)).IsTrue();
        await Assert.That(title).IsEqualTo("Oldx");
        await Assert.That(updated.Title).IsEqualTo("Oldx");
        await Assert.That(state.IsRenaming).IsFalse();
        await Assert.That(state.Notice).IsEqualTo(string.Empty);
        await Assert.That(state.Entries[0].Title).IsEqualTo("Oldx");
        await Assert.That(state.SelectedIndex).IsEqualTo(0);

        int max = SessionListSearchModel.MaxTitleLength;
        state.Show([Entry("s1", new string('a', max))]);
        state.TryBeginRename();
        state.AppendRenameChar(new Rune('b'));
        await Assert.That(state.RenameDraft.Value.Length).IsEqualTo(max);
        await Assert.That(state.TryCommitRename(out _, out _)).IsTrue();

        state.Show([Entry("s1", new string('a', max + 2))]);
        state.TryBeginRename();
        await Assert.That(state.TryCommitRename(out _, out _)).IsFalse();
        await Assert.That(state.IsRenaming).IsTrue();
        await Assert.That(state.Notice).IsEqualTo($"Title is too long (max {max})");
    }

    [Test]
    public async Task Rename_AndDelete_RespectBusyAndCurrentGuards()
    {
        var state = NewState();
        state.Show([
            Entry("current", "Current running", active: true, status: SessionPickerStatus.Running, at: Now.AddMinutes(-1)),
            Entry("busy", "Busy other", busy: true, at: Now.AddMinutes(-2)),
            Entry("free", "Free", at: Now.AddMinutes(-3)),
        ]);

        state.TryBeginRename();
        await Assert.That(state.IsRenaming).IsFalse();
        await Assert.That(state.Notice).Contains("busy");
        await Assert.That(state.DeleteArmedId.HasNoValue).IsTrue();

        await Assert.That(state.TryDeleteSelected()).IsNull();
        await Assert.That(state.Notice).Contains("busy");

        state.MoveSelection(1);
        state.TryBeginRename();
        await Assert.That(state.IsRenaming).IsFalse();
        await Assert.That(state.Notice).Contains("busy");
        await Assert.That(state.TryDeleteSelected()).IsNull();
        await Assert.That(state.Notice).Contains("busy");

        state.MoveSelection(1);
        state.TryBeginRename();
        await Assert.That(state.IsRenaming).IsTrue();
    }

    [Test]
    public async Task Delete_TwoStepConfirm_ClampsSelectionAndRequestsPreview()
    {
        var actions = new RecordingActions();
        var state = NewState(actions);
        state.Show([
            Entry("current", "Current", active: true, at: Now.AddMinutes(-1)),
            Entry("free1", "Free one", at: Now.AddMinutes(-2)),
            Entry("free2", "Free two", at: Now.AddMinutes(-3)),
            Entry("free3", "Free three", at: Now.AddMinutes(-4)),
        ]);
        state.TogglePreview();
        state.MoveSelection(1);
        state.MoveSelectionTo(1);
        actions.Previews.Clear();

        await Assert.That(state.TryDeleteSelected()).IsNull();
        await Assert.That(state.DeleteArmedId.Value).IsEqualTo("free1");
        await Assert.That(state.Notice).IsEqualTo(string.Empty);
        await Assert.That(state.IsDeleteArmed("free1")).IsTrue();

        await Assert.That(state.ClearDeleteArmed()).IsTrue();
        await Assert.That(state.ClearDeleteArmed()).IsFalse();
        await Assert.That(state.IsDeleteArmed("free1")).IsFalse();

        state.MoveSelection(-1);
        await Assert.That(state.TryDeleteSelected()).IsNull();
        await Assert.That(state.Notice).Contains("Cannot delete the current session");
        await Assert.That(state.DeleteArmedId.HasNoValue).IsTrue();

        state.MoveSelection(1);
        await Assert.That(state.TryDeleteSelected()).IsNull();
        await Assert.That(state.DeleteArmedId.Value).IsEqualTo("free1");
        state.MoveSelection(1);
        await Assert.That(state.DeleteArmedId.HasNoValue).IsTrue();

        state.MoveSelection(-1);
        await Assert.That(state.TryDeleteSelected()).IsNull();
        SessionPickerEntry? deleted = state.TryDeleteSelected();
        await Assert.That(deleted).IsNotNull();
        await Assert.That(deleted!.SessionId).IsEqualTo("free1");
        await Assert.That(state.Entries.Select(static e => e.SessionId).ToArray())
            .IsEquivalentTo(new[] { "current", "free2", "free3" });
        await Assert.That(state.Notice).IsEqualTo(string.Empty);
        await Assert.That(state.DeleteArmedId.HasNoValue).IsTrue();
        await Assert.That(state.SelectedIndex).IsEqualTo(1);
        await Assert.That(state.TryGetSelected(out SessionPickerEntry selected)).IsTrue();
        await Assert.That(selected.SessionId).IsEqualTo("free2");
        await Assert.That(actions.Previews).IsEquivalentTo(new[] { "free2" });

        state.Show([Entry("only", "Only")]);
        state.MoveSelectionTo(0);
        await Assert.That(state.TryDeleteSelected()).IsNull();
        await Assert.That(state.TryDeleteSelected()).IsNotNull();
        await Assert.That(state.Entries.Count).IsEqualTo(0);
        await Assert.That(state.SelectedIndex).IsEqualTo(0);
        await Assert.That(state.TryGetSelected(out _)).IsFalse();
        await Assert.That(state.TryDeleteSelected()).IsNull();
    }

    [Test]
    public async Task Preview_DeduplicatesPerSession_AndRefreshesFromSelectionQueryScope()
    {
        var actions = new RecordingActions();
        var state = NewState(actions);
        state.Show([
            Entry("a", "Alpha", "/repo/a", at: Now.AddMinutes(-1)),
            Entry("b", "Beta", "/repo/b", at: Now.AddMinutes(-2), recentPrompt: "cached"),
            Entry("c", "Gamma", "/repo/a", at: Now.AddMinutes(-3)),
        ]);

        state.TogglePreview();
        await Assert.That(state.PreviewVisible).IsTrue();
        await Assert.That(actions.Previews).IsEquivalentTo(new[] { "a" });
        state.TogglePreview();
        await Assert.That(state.PreviewVisible).IsFalse();
        state.TogglePreview();
        await Assert.That(actions.Previews).IsEquivalentTo(new[] { "a" });

        state.MoveSelection(1);
        await Assert.That(actions.Previews).IsEquivalentTo(new[] { "a" });
        state.MoveSelection(1);
        await Assert.That(actions.Previews).IsEquivalentTo(new[] { "a", "c" });
        state.MoveSelection(-2);
        await Assert.That(actions.Previews).IsEquivalentTo(new[] { "a", "c" });

        state.SetQuery("gamma");
        await Assert.That(state.SelectedIndex).IsEqualTo(0);
        await Assert.That(actions.Previews).IsEquivalentTo(new[] { "a", "c" });
        state.SetQuery(string.Empty);
        state.ToggleScope();
        await Assert.That(actions.Previews).IsEquivalentTo(new[] { "a", "c" });

        state.Show([
            Entry("fresh", "Fresh", "/repo/a", at: Now.AddMinutes(-1)),
            Entry("cached", "Cached", "/repo/a", at: Now.AddMinutes(-2), recentPrompt: "prompt"),
        ]);
        state.TogglePreview();
        await Assert.That(actions.Previews).IsEquivalentTo(new[] { "a", "c", "fresh" });
        state.MoveSelectionTo(1);
        await Assert.That(state.SelectedIndex).IsEqualTo(1);

        state.UpdateEntryPreview("cached", 0, null!);
        await Assert.That(state.Entries.Single(e => e.SessionId == "cached").MessageCount).IsEqualTo(0);
        await Assert.That(state.Entries.Single(e => e.SessionId == "cached").RecentPrompt).IsEqualTo(string.Empty);
        state.UpdateEntryPreview("cached", 7, "new prompt");
        await Assert.That(state.Entries.Single(e => e.SessionId == "cached").MessageCount).IsEqualTo(7);
        await Assert.That(state.Entries.Single(e => e.SessionId == "cached").RecentPrompt).IsEqualTo("new prompt");
        await Assert.That(state.SelectedIndex).IsEqualTo(1);
    }

    [Test]
    public async Task New_RespectsBusyGuard_AndNoticesTrim()
    {
        var state = NewState();
        state.Show([Entry("s1", "First")]);
        state.SetNotice("  disk warning  ");
        await Assert.That(state.Notice).IsEqualTo("disk warning");
        state.SetNotice("   ");
        await Assert.That(state.Notice).IsEqualTo(string.Empty);

        state.AgentBusy = true;
        await Assert.That(state.TryNew()).IsFalse();
        await Assert.That(state.Notice).Contains("busy");
        state.AgentBusy = false;
        await Assert.That(state.TryNew()).IsTrue();
        await Assert.That(state.Notice).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task PinToggle_ReordersIntoPinnedGroup_AndPreservesSelection()
    {
        var state = NewState();
        state.Show([
            Entry("a", "Alpha", at: Now.AddMinutes(-1)),
            Entry("b", "Beta", at: Now.AddMinutes(-2)),
        ]);
        state.MoveSelection(1);
        await Assert.That(state.TryTogglePin(out SessionPickerEntry updated)).IsTrue();
        await Assert.That(updated.SessionId).IsEqualTo("b");
        await Assert.That(updated.IsPinned).IsTrue();
        await Assert.That(state.Entries.Single(e => e.SessionId == "b").IsPinned).IsTrue();
        await Assert.That(state.Groups[0]).IsEqualTo("Pinned");
        await Assert.That(state.SelectedIndex).IsEqualTo(0);
        await Assert.That(state.TryGetSelected(out SessionPickerEntry selected)).IsTrue();
        await Assert.That(selected.SessionId).IsEqualTo("b");

        await Assert.That(state.TryTogglePin(out SessionPickerEntry unpinned)).IsTrue();
        await Assert.That(unpinned.IsPinned).IsFalse();
        await Assert.That(state.Groups[0]).IsEqualTo("Today");
        await Assert.That(state.TryGetSelected(out selected)).IsTrue();
        await Assert.That(selected.SessionId).IsEqualTo("b");

        state.SetQuery("missing");
        await Assert.That(state.TryTogglePin(out _)).IsFalse();
    }

    [Test]
    public async Task UpdateEntries_PreservesQueryScopeSelection_AndClearsTransientFlags()
    {
        var state = NewState();
        state.CurrentProjectDirectory = "/repo/a";
        state.SetQuery("match");
        state.Show([
            Entry("m1", "Match one", "/repo/a", at: Now.AddMinutes(-1)),
            Entry("m2", "Match two", "/repo/a", at: Now.AddMinutes(-2)),
        ]);
        state.MoveSelection(1);
        state.SetQuery("match");
        state.MoveSelection(1);
        state.TryDeleteSelected();
        state.SetNotice("stale");

        state.UpdateEntries([
            Entry("m1", "Match one", "/repo/a", at: Now.AddMinutes(-5)),
            Entry("m2", "Match two", "/repo/a", at: Now.AddMinutes(-1)),
        ]);
        await Assert.That(state.Query).IsEqualTo("match");
        await Assert.That(state.Scope).IsEqualTo(SessionListScope.Cwd);
        await Assert.That(state.SelectedIndex).IsEqualTo(0);
        await Assert.That(state.TryGetSelected(out SessionPickerEntry selected)).IsTrue();
        await Assert.That(selected.SessionId).IsEqualTo("m2");
        await Assert.That(state.DeleteArmedId.HasNoValue).IsTrue();
        await Assert.That(state.IsLoading).IsFalse();
        await Assert.That(state.IsSearching).IsFalse();
        await Assert.That(state.IsError).IsFalse();

        state.ShowLoading();
        state.UpdateEntries([Entry("m1", "Match one", "/repo/a")]);
        await Assert.That(state.IsLoading).IsFalse();
        await Assert.That(state.VisibleEntries.Count).IsEqualTo(1);

        state.ShowError("broken");
        state.UpdateEntries([Entry("m1", "Match one", "/repo/a")]);
        await Assert.That(state.IsError).IsFalse();
        await Assert.That(state.SelectedIndex).IsEqualTo(0);

        state.Show([Entry("m1", "Match one", "/repo/a")]);
        state.SetQuery("match");
        state.MoveSelectionTo(0);
        state.UpdateEntries([Entry("other", "Other", "/repo/a", at: Now.AddMinutes(-1))]);
        await Assert.That(state.VisibleEntries.Count).IsEqualTo(0);
        await Assert.That(state.SelectedIndex).IsEqualTo(0);
    }

    [Test]
    public async Task CurrentProjectDirectory_TrimsSeparators_RebuildsOnlyWhenVisibleAndSettled()
    {
        var state = NewState();
        state.Show([
            Entry("a", "Alpha", "/repo/a/"),
            Entry("b", "Beta", "/repo/b"),
        ]);
        state.MoveSelection(1);
        await Assert.That(state.VisibleEntries.Select(static e => e.SessionId).ToArray())
            .IsEquivalentTo(new[] { "a", "b" });

        state.CurrentProjectDirectory = "/repo/a";
        await Assert.That(state.VisibleEntries.Select(static e => e.SessionId).ToArray())
            .IsEquivalentTo(new[] { "a" });
        await Assert.That(state.SelectedIndex).IsEqualTo(0);

        state.Show([
            Entry("a", "Alpha", "/repo/a/"),
            Entry("b", "Beta", "/repo/b"),
        ]);
        state.MoveSelection(1);
        state.CurrentProjectDirectory = "/repo/b";
        await Assert.That(state.VisibleEntries.Single().SessionId).IsEqualTo("b");

        state.ShowLoading();
        state.CurrentProjectDirectory = "/repo/a";
        await Assert.That(state.Entries.Count).IsEqualTo(0);
        state.ShowError("gone");
        state.CurrentProjectDirectory = "/repo/z";
        await Assert.That(state.Entries.Count).IsEqualTo(0);

        state.Show([Entry("a", "Alpha", "/repo/a")]);
        state.CurrentProjectDirectory = null!;
        await Assert.That(state.CurrentProjectDirectory).IsEqualTo(string.Empty);
        await Assert.That(state.VisibleEntries.Single().SessionId).IsEqualTo("a");

        state.CurrentProjectDirectory = "/repo/a";
        state.SetQuery("no-match");
        await Assert.That(state.EmptyStateMessage).IsEqualTo("No sessions matching \"no-match\"");
        state.SetQuery(string.Empty);
        state.Show([Entry("a", "Alpha", "/repo/b")]);
        state.CurrentProjectDirectory = "/repo/a";
        await Assert.That(state.EmptyStateMessage).IsEqualTo("No sessions in this project");
        state.ToggleScope();
        await Assert.That(state.VisibleEntries.Count).IsEqualTo(1);
    }

    [Test]
    public async Task EmptyStateMessage_CoversQueryProjectAndDefaultBranches()
    {
        var state = NewState();
        state.Show(Array.Empty<SessionPickerEntry>());
        await Assert.That(state.EmptyStateMessage).IsEqualTo("No sessions available");

        state.CurrentProjectDirectory = "/repo/a";
        await Assert.That(state.EmptyStateMessage).IsEqualTo("No sessions in this project");

        state.SetQuery("no-match");
        await Assert.That(state.EmptyStateMessage).IsEqualTo("No sessions matching \"no-match\"");

        state.SetQuery(string.Empty);
        state.ToggleScope();
        await Assert.That(state.EmptyStateMessage).IsEqualTo("No sessions available");
    }

    [Test]
    public async Task States_LoadingErrorSearchingHide_AndClearsTransientState()
    {
        var actions = new RecordingActions();
        var state = NewState(actions);
        state.Show([Entry("s1", "First")]);
        state.TogglePreview();
        state.TryBeginRename();
        state.SetNotice("note");

        state.ShowLoading();
        await Assert.That(state.IsLoading).IsTrue();
        await Assert.That(state.IsSearching).IsFalse();
        await Assert.That(state.IsError).IsFalse();
        await Assert.That(state.Entries.Count).IsEqualTo(0);
        await Assert.That(state.VisibleEntries.Count).IsEqualTo(0);
        await Assert.That(state.Rows.Count).IsEqualTo(0);
        await Assert.That(state.PreviewVisible).IsFalse();
        await Assert.That(state.IsRenaming).IsFalse();
        await Assert.That(state.DeleteArmedId.HasNoValue).IsTrue();
        await Assert.That(state.Notice).IsEqualTo(string.Empty);
        await Assert.That(state.ScrollRow).IsEqualTo(0);

        state.SetSearching(true);
        await Assert.That(state.IsSearching).IsTrue();
        state.SetSearching(false);
        await Assert.That(state.IsSearching).IsFalse();

        state.ShowError("  disk gone  ");
        await Assert.That(state.IsError).IsTrue();
        await Assert.That(state.Error).IsEqualTo("disk gone");
        await Assert.That(state.IsLoading).IsFalse();
        await Assert.That(state.Entries.Count).IsEqualTo(0);

        state.ShowError("   ");
        await Assert.That(state.Error).IsEqualTo("unknown error");

        state.ShowError("gone");
        state.Show([Entry("s1", "First")]);
        state.TogglePreview();
        state.SetNotice("note");
        state.SetQuery("first");
        state.Scope = SessionListScope.AllProjects;
        state.AgentBusy = true;
        state.Hide();
        await Assert.That(state.Entries.Count).IsEqualTo(0);
        await Assert.That(state.Rows.Count).IsEqualTo(0);
        await Assert.That(state.Query).IsEqualTo(string.Empty);
        await Assert.That(state.SelectedIndex).IsEqualTo(0);
        await Assert.That(state.ScrollRow).IsEqualTo(0);
        await Assert.That(state.PreviewVisible).IsFalse();
        await Assert.That(state.IsLoading).IsFalse();
        await Assert.That(state.IsSearching).IsFalse();
        await Assert.That(state.IsError).IsFalse();
        await Assert.That(state.Notice).IsEqualTo(string.Empty);
        await Assert.That(state.IsRenaming).IsFalse();
        await Assert.That(state.DeleteArmedId.HasNoValue).IsTrue();
        await Assert.That(state.Scope).IsEqualTo(SessionListScope.AllProjects);
        await Assert.That(state.AgentBusy).IsTrue();
    }

    [Test]
    public async Task Formatting_RowMeta_AndPreviewStatus()
    {
        await Assert.That(SessionPickerFormat.RowMeta(
            Entry("s1", "First", at: Now.AddMinutes(-5), status: SessionPickerStatus.Running), Now))
            .IsEqualTo("5m run");
        await Assert.That(SessionPickerFormat.RowMeta(
            Entry("s1", "First", at: Now.AddMinutes(-5), status: SessionPickerStatus.Permission), Now))
            .IsEqualTo("5m !");
        await Assert.That(SessionPickerFormat.RowMeta(
            Entry("s1", "First", at: Now.AddDays(-2), status: SessionPickerStatus.Unread), Now))
            .IsEqualTo("2d unread");
        await Assert.That(SessionPickerFormat.RowMeta(
            Entry("s1", "First", at: DateTimeOffset.MinValue, status: SessionPickerStatus.Running), Now))
            .IsEqualTo("run");
        await Assert.That(SessionPickerFormat.RowMeta(
            Entry("s1", "First", at: DateTimeOffset.MinValue, status: SessionPickerStatus.None), Now))
            .IsEqualTo(string.Empty);

        await Assert.That(SessionPickerFormat.PreviewStatus(Entry("s1", "First", status: SessionPickerStatus.Running)))
            .IsEqualTo("running");
        await Assert.That(SessionPickerFormat.PreviewStatus(Entry("s1", "First", status: SessionPickerStatus.Permission)))
            .IsEqualTo("awaiting permission");
        await Assert.That(SessionPickerFormat.PreviewStatus(Entry("s1", "First", status: SessionPickerStatus.Unread)))
            .IsEqualTo("unread");
        await Assert.That(SessionPickerFormat.PreviewStatus(Entry("s1", "First", active: true)))
            .IsEqualTo("active");
        await Assert.That(SessionPickerFormat.PreviewStatus(Entry("s1", "First")))
            .IsEqualTo("idle");
    }

    [Test]
    public async Task Show_AndUpdateEntries_RejectNullLists()
    {
        var state = NewState();
        await Assert.That(() => state.Show(null!)).Throws<ArgumentNullException>();
        await Assert.That(() => state.UpdateEntries(null!)).Throws<ArgumentNullException>();
    }
}
