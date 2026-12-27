using System.Collections.Immutable;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Ui.App.Auth;
using Harbor.Ui.App.SessionPicker;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.Shell;
using Harbor.Ui.App.State;

namespace Harbor.Ui.App.Tests;

public sealed class ShellStateTests
{
    private static readonly DateTimeOffset Epoch = DateTimeOffset.UnixEpoch;

    private static ShellUiState Step(ShellUiState state, ShellMsg msg) => ShellReducer.Reduce(state, msg);

    private static Session MakeSession(
        string id,
        string title,
        DateTimeOffset updated,
        SessionStatus status = SessionStatus.Idle,
        bool dirty = false) =>
        new(
            id,
            "project",
            "/repo",
            title,
            "code",
            "model",
            "provider",
            updated,
            updated,
            SessionMetadata.Empty,
            Status: status,
            GitIsDirty: dirty);

    [Test]
    public async Task ApplySettings_StartupAndModeChangeTrackCollapse()
    {
        ShellUiState state = ShellUiState.Empty;
        ShellChromeConfig always = ShellChromeConfig.Default with { Mode = SidebarMode.Always };
        state = Step(state, new ShellMsg.ApplySettings(always, Startup: true));
        await Assert.That(state.Config).IsEqualTo(always);
        await Assert.That(state.LastMode).IsEqualTo(SidebarMode.Always);
        await Assert.That(state.Collapsed).IsFalse();

        ShellChromeConfig rail = always with { Mode = SidebarMode.Rail };
        state = Step(state, new ShellMsg.ApplySettings(rail, Startup: false));
        await Assert.That(state.LastMode).IsEqualTo(SidebarMode.Rail);
        await Assert.That(state.Collapsed).IsTrue();

        // Same-mode width edits keep the live collapse toggle untouched.
        state = Step(state, new ShellMsg.SetCollapsed(false));
        ShellChromeConfig wider = rail with { Width = 32 };
        state = Step(state, new ShellMsg.SyncConfig(wider));
        await Assert.That(state.Collapsed).IsFalse();
        await Assert.That(state.Config.Width).IsEqualTo(32);
    }

    [Test]
    public async Task PreviewWidths_ClampIntoEffectiveConfig()
    {
        ShellUiState state = new()
        {
            Config = ShellChromeConfig.Default,
        };
        state = Step(state, new ShellMsg.SetPreviewWidths(999, 1, 999));
        await Assert.That(state.EffectiveConfig.Width).IsEqualTo(ShellChromeConfig.MaxWidth);
        await Assert.That(state.EffectiveConfig.ContextWidth).IsEqualTo(ShellChromeConfig.MinWidth);
        await Assert.That(state.EffectiveConfig.PanelWidth).IsEqualTo(ShellChromeConfig.MaxPanelWidth);

        state = Step(state, new ShellMsg.SetPreviewWidths(0, 0, 0));
        await Assert.That(state.EffectiveConfig).IsEqualTo(ShellChromeConfig.Default);
    }

    [Test]
    public async Task FocusSearchAndSelection_FoldThroughReducer()
    {
        ShellUiState state = Step(ShellUiState.Empty, new ShellMsg.FocusSidebar());
        await Assert.That(state.SidebarFocused).IsTrue();
        await Assert.That(state.Hint).IsEqualTo(ShellReducer.SidebarHint);

        state = Step(state, new ShellMsg.BeginSearch());
        await Assert.That(state.SearchFocused).IsTrue();
        await Assert.That(state.ActiveIcon).IsEqualTo("search");
        await Assert.That(state.Hint).IsEqualTo(ShellReducer.SearchHint);

        state = Step(state, new ShellMsg.AppendQuery('a'));
        state = Step(state, new ShellMsg.AppendQuery('b'));
        await Assert.That(state.Query).IsEqualTo("ab");
        await Assert.That(state.SelectedIndex).IsEqualTo(2);

        state = Step(state, new ShellMsg.BackspaceQuery());
        await Assert.That(state.Query).IsEqualTo("a");
        await Assert.That(state.SelectedIndex).IsEqualTo(0);

        state = Step(state, new ShellMsg.SetSelection(3, 4));
        await Assert.That(state.SelectedIndex).IsEqualTo(3);
        state = Step(state, new ShellMsg.SetSelection(4, 4));
        await Assert.That(state.SelectedIndex).IsEqualTo(-1);

        state = Step(state, new ShellMsg.MoveSelection(1, 3));
        await Assert.That(state.SelectedIndex).IsEqualTo(0);
        state = Step(state, new ShellMsg.MoveSelection(-1, 3));
        await Assert.That(state.SelectedIndex).IsEqualTo(2);

        state = Step(state, new ShellMsg.ExitFocus());
        await Assert.That(state.SidebarFocused).IsFalse();
        await Assert.That(state.SearchFocused).IsFalse();
        await Assert.That(state.Query).IsEmpty();
        await Assert.That(state.SelectedIndex).IsEqualTo(-1);
        await Assert.That(state.Hint).IsEmpty();
        await Assert.That(state.ActiveIcon).IsEqualTo("sessions");
    }

    [Test]
    public async Task RenameAndDeleteArming_RespectLimitsAndResetOnCancel()
    {
        ShellUiState state = Step(ShellUiState.Empty, new ShellMsg.BeginRename("s1", "Title"));
        await Assert.That(state.RenameSessionId).IsEqualTo("s1");
        await Assert.That(state.RenameDraft).IsEqualTo("Title");
        await Assert.That(state.IsSessionRenaming).IsTrue();
        await Assert.That(state.Hint).IsEqualTo(ShellReducer.RenameHint);

        state = Step(state, new ShellMsg.RenameAppend('x'));
        await Assert.That(state.RenameDraft).IsEqualTo("Titlex");
        state = Step(state, new ShellMsg.RenameBackspace());
        await Assert.That(state.RenameDraft).IsEqualTo("Title");
        state = Step(state, new ShellMsg.RenameBackspace());
        await Assert.That(state.RenameDraft).IsEqualTo("Titl");

        state = Step(state, new ShellMsg.ArmDelete("s2", "Delete?"));
        await Assert.That(state.DeleteArmedSessionId).IsEqualTo("s2");
        await Assert.That(state.IsSessionRenaming).IsFalse();
        await Assert.That(state.RenameDraft).IsEmpty();

        state = Step(state, new ShellMsg.CancelSessionInteraction());
        await Assert.That(state.HasArmedSessionDelete).IsFalse();
        await Assert.That(state.Hint).IsEqualTo(ShellReducer.SidebarHint);
    }

    [Test]
    public async Task Reducer_IsNoOpForUnchangedState()
    {
        ShellUiState state = ShellUiState.Empty with
        {
            Config = ShellChromeConfig.Default,
            LastMode = SidebarMode.Always,
        };
        ShellUiState same = Step(state, new ShellMsg.SyncConfig(ShellChromeConfig.Default));
        await Assert.That(ReferenceEquals(same, state)).IsTrue();

        ShellUiState hinted = Step(state, new ShellMsg.SetHint("hint"));
        ShellUiState sameHint = Step(hinted, new ShellMsg.SetHint("hint"));
        await Assert.That(ReferenceEquals(sameHint, hinted)).IsTrue();

        ShellUiState viewport = Step(state, new ShellMsg.SetViewport(108, 34, 10));
        await Assert.That(viewport.Cols).IsEqualTo(108);
        await Assert.That(viewport.Rows).IsEqualTo(34);
        await Assert.That(viewport.ClockBucket).IsEqualTo(10);
        ShellUiState sameViewport = Step(viewport, new ShellMsg.SetViewport(108, 34, 10));
        await Assert.That(ReferenceEquals(sameViewport, viewport)).IsTrue();
    }

    [Test]
    public async Task Project_SidebarRowsFilterSortAndKeepHeaderTabs()
    {
        DateTimeOffset now = Epoch.AddMinutes(12);
        int clockBucket = (int)ShellClock.BucketOf(now);
        Session first = MakeSession("s1", "First", now.AddMinutes(-2), dirty: true);
        Session second = MakeSession("s2", "Second", now.AddMinutes(-12));
        var picker = new SessionPickerUiState();
        _ = picker.TogglePinned("s2");

        ShellUiState shell = new()
        {
            Config = ShellChromeConfig.Default,
            Query = string.Empty,
            SidebarFocused = true,
            SelectedIndex = 3,
            ClockBucket = clockBucket,
        };
        var strip = new TabStripState
        {
            Tabs = ImmutableArray.Create(
                new SessionTab(SessionId.Create("s1"), "First"),
                new SessionTab(SessionId.Create("s2"), "Second")),
            ActiveTabId = SessionId.Create("s1"),
        };
        var inputs = new ShellProjectionInputs(
            Revision: 1,
            Cols: 108,
            Rows: 34,
            Config: shell.Config,
            ClockBucket: clockBucket,
            Now: now,
            ListedSessions: [first, second],
            ActiveSessionId: SessionId.Create("s1"),
            SidebarSessionTitle: "Second",
            TabStrip: strip,
            AgentRunning: true,
            AwaitingApproval: false,
            SessionPicker: picker,
            UpdateVersion: "1.2.3");

        ShellProjection projection = ShellRowProjection.Project(shell, inputs);
        await Assert.That(projection.Sidebar.SessionRows.Count).IsEqualTo(2);
        await Assert.That(projection.Sidebar.SessionRows[0].Id).IsEqualTo("s2");
        await Assert.That(projection.Sidebar.SessionRows[0].IsPinned).IsTrue();
        await Assert.That(projection.Sidebar.SessionRows[1].Id).IsEqualTo("s1");
        await Assert.That(projection.Sidebar.SessionRows[1].IsActive).IsTrue();
        await Assert.That(projection.Sidebar.SessionRows[1].IsDirty).IsTrue();
        await Assert.That(projection.Sidebar.SessionRows[1].StatusKind).IsEqualTo(SessionPickerStatus.Running);
        await Assert.That(projection.Sidebar.SessionRows[1].RelativeTime).IsEqualTo("2m");
        await Assert.That(projection.Sidebar.SelectedIndex).IsEqualTo(3);
        await Assert.That(projection.Sidebar.UpdateVersion).IsEqualTo("1.2.3");
        await Assert.That(projection.Header.Title).IsEqualTo("Second");
        await Assert.That(projection.Header.Tabs.Count).IsEqualTo(2);
        await Assert.That(projection.Header.IsCompact).IsFalse();

        // Query filtering matches metadata and keeps only matching rows.
        shell = shell with { Query = "Second" };
        ShellProjection filtered = ShellRowProjection.Project(shell, inputs);
        await Assert.That(filtered.Sidebar.SessionRows.Count).IsEqualTo(1);
        await Assert.That(filtered.Sidebar.SessionRows[0].Id).IsEqualTo("s2");
        await Assert.That(filtered.Sidebar.Query).IsEqualTo("Second");
    }

    [Test]
    public async Task Project_StoredSessionsFallbackRowAndRenameState()
    {
        DateTimeOffset now = Epoch.AddMinutes(30);
        int clockBucket = (int)ShellClock.BucketOf(now);
        ShellUiState shell = new()
        {
            Config = ShellChromeConfig.Default,
            SidebarFocused = true,
            SelectedIndex = 2,
            RenameSessionId = "s1",
            RenameDraft = "New title",
            DeleteArmedSessionId = "s2",
            ActiveIcon = "panels",
            Hint = "hint",
        };
        ShellProjectionInputs inputs = new(
            Revision: 2,
            Cols: 80,
            Rows: 24,
            Config: shell.Config,
            ClockBucket: clockBucket,
            Now: now,
            StoreSessions: ImmutableArray.Create(
                new SessionInfo(SessionId.Create("s1"), "Stored", now.AddDays(-1), now.AddMinutes(-5), "idle"),
                new SessionInfo(SessionId.Create("s2"), "", now.AddDays(-1), now.AddMinutes(-30), "unread"),
                new SessionInfo(SessionId.Create("sub"), "Subagent", now, now, "idle", IsSubagent: true)),
            ActiveSessionId: SessionId.Create("s1"),
            SidebarSessionTitle: "Stored",
            TabStrip: new TabStripState
            {
                Tabs = ImmutableArray.Create(new SessionTab(SessionId.Create("s2"), "Stored two")),
                ActiveTabId = SessionId.Create("s2"),
            },
            AgentRunning: false,
            AwaitingApproval: true);

        ShellProjection projection = ShellRowProjection.Project(shell, inputs);
        await Assert.That(projection.Sidebar.SessionRows.Count).IsEqualTo(2);
        await Assert.That(projection.Sidebar.SessionRows[0].Title).IsEqualTo("Stored");
        await Assert.That(projection.Sidebar.SessionRows[0].StatusKind).IsEqualTo(SessionPickerStatus.Permission);
        await Assert.That(projection.Sidebar.SessionRows[1].Title).IsEqualTo("(untitled)");
        await Assert.That(projection.Sidebar.RenamingSessionId).IsEqualTo("s1");
        await Assert.That(projection.Sidebar.RenameDraft).IsEqualTo("New title");
        await Assert.That(projection.Sidebar.DeleteArmedSessionId).IsEqualTo("s2");
        await Assert.That(projection.Sidebar.ActiveIcon).IsEqualTo("panels");
        await Assert.That(projection.Sidebar.Hint).IsEqualTo("hint");
        await Assert.That(projection.Header.Title).IsEqualTo("Stored");
        await Assert.That(projection.Header.IsCompact).IsTrue();

        // Empty store falls back to the active session row.
        ShellProjection fallback = ShellRowProjection.Project(
            shell,
            inputs with
            {
                StoreSessions = ImmutableArray<SessionInfo>.Empty,
                SidebarSessions = null,
                ActiveSessionId = null,
                SidebarSessionId = null,
                SidebarSessionTitle = "Sidebar title",
                FallbackSessionId = "active",
                FallbackSessionTitle = "Fallback title",
            });
        await Assert.That(fallback.Sidebar.SessionRows.Count).IsEqualTo(1);
        await Assert.That(fallback.Sidebar.SessionRows[0].Id).IsEqualTo("active");
        await Assert.That(fallback.Sidebar.SessionRows[0].Title).IsEqualTo("Sidebar title");
        await Assert.That(fallback.Sidebar.SessionRows[0].RelativeTime).IsEqualTo("now");
    }

    [Test]
    public async Task ProjectionCache_KeysOnRevisionGeometrySettingsClockAndPins()
    {
        DateTimeOffset now = Epoch.AddMinutes(20);
        var shell = new ShellUiState
        {
            Config = ShellChromeConfig.Default,
            Cols = 108,
            Rows = 34,
            ClockBucket = ShellClock.BucketOf(now),
        };
        var picker = new SessionPickerUiState();
        Session[] listed = [MakeSession("s1", "First", now), MakeSession("s2", "Second", now)];
        ShellProjectionInputs Inputs(long revision, int cols = 108, int rows = 34, long? bucket = null, DateTimeOffset? at = null) =>
            new(
                Revision: revision,
                Cols: cols,
                Rows: rows,
                Config: shell.Config,
                ClockBucket: bucket ?? ShellClock.BucketOf(now),
                Now: at ?? now,
                ListedSessions: listed,
                ActiveSessionId: SessionId.Create("s1"),
                SessionPicker: picker);

        var cache = new ShellProjectionCache();
        ShellProjectionInputs inputs = Inputs(1);
        ShellProjection first = ShellRowProjection.Project(shell, inputs);
        cache.Store(shell, inputs, first);
        await Assert.That(cache.TryGet(shell, inputs, out ShellProjection hit)).IsTrue();
        await Assert.That(ReferenceEquals(hit, first)).IsTrue();
        await Assert.That(cache.MissCount).IsEqualTo(1);

        // Revision, geometry, settings and clock bucket each invalidate.
        await Assert.That(cache.TryGet(shell, Inputs(2), out _)).IsFalse();
        await Assert.That(cache.TryGet(shell, Inputs(1, cols: 80), out _)).IsFalse();
        await Assert.That(cache.TryGet(shell, Inputs(1, rows: 24), out _)).IsFalse();
        await Assert.That(cache.TryGet(
                shell with { Config = shell.Config with { Width = 32 } },
                Inputs(1, bucket: ShellClock.BucketOf(now) + 1),
                out _))
            .IsFalse();
        await Assert.That(cache.TryGet(shell, Inputs(1, bucket: ShellClock.BucketOf(now) + 1), out _)).IsFalse();
        await Assert.That(cache.TryGet(shell, Inputs(1, at: now.AddSeconds(1)), out _)).IsTrue()
            .Because("within one clock bucket the cached row projection stays valid");

        // Pin toggles invalidate through the pin validation probe.
        _ = picker.TogglePinned("s2");
        await Assert.That(cache.TryGet(shell, inputs, out _)).IsFalse();

        // Shell semantic changes invalidate.
        await Assert.That(cache.TryGet(shell with { Hint = "changed" }, inputs, out _)).IsFalse();
    }

    [Test]
    public async Task ShellState_AndProjection_DoNotLeakSecretSentinel()
    {
        const string sentinel = "sk-SHELL-SENTINEL-DO-NOT-LEAK";
        var secrets = new ProviderAuthSecretBuffer();
        secrets.AppendSanitized(sentinel);

        var shell = new ShellUiState { Config = ShellChromeConfig.Default, Hint = "ready" };
        ShellProjectionInputs inputs = new(
            Revision: 1,
            Cols: 108,
            Rows: 34,
            Config: shell.Config,
            ClockBucket: 0,
            Now: Epoch,
            ListedSessions: [MakeSession("s1", "Safe title", Epoch)],
            ActiveSessionId: SessionId.Create("s1"));
        ShellProjection projection = ShellRowProjection.Project(shell, inputs);

        await Assert.That(shell.ToString().Contains(sentinel, StringComparison.Ordinal)).IsFalse();
        await Assert.That(projection.ToString().Contains(sentinel, StringComparison.Ordinal)).IsFalse();
        await Assert.That(projection.Sidebar.ToString().Contains(sentinel, StringComparison.Ordinal)).IsFalse();
        await Assert.That(secrets.ToString().Contains(sentinel, StringComparison.Ordinal)).IsFalse();
    }
}
