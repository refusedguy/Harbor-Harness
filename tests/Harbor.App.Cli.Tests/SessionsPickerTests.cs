using System.Text;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Harbor.Tui.CellForge.Host.Commands;
using Harbor.Storage.Memory;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Input;
using TUnit.Assertions;
using RenderKeyEvent = Harbor.Ui.Framework.Rendering.Input.KeyEvent;
using RenderKeyEventType = Harbor.Ui.Framework.Rendering.Input.KeyEventType;
using RenderKeyModifiers = Harbor.Ui.Framework.Rendering.Input.KeyModifiers;

using Harbor.Ui.App.State;
using Harbor.Ui.App.SessionPicker;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.Shell;
namespace Harbor.App.Cli.Tests;

public class SessionsPickerTests
{
    private static RenderKeyEvent CtrlKey(char c) =>
        new(KeyCode.Char, new Rune(c), RenderKeyModifiers.Ctrl, RenderKeyEventType.Press, false);

    private static string PaintSidebar(ShellSidebarState state, int width = 30, int height = 18)
    {
        var buffer = new ScreenBuffer(width, height);
        var rect = new Rect(0, 0, width, height);
        ShellSidebarView.Paint(
            buffer,
            rect,
            ShellSidebarDisplayMode.Expanded,
            state,
            ShellHeaderState.Empty,
            ShellChromeConfig.Default);
        return Art(buffer);
    }

    private static string Art(ScreenBuffer buffer)
    {
        var sb = new StringBuilder();
        for (int y = 0; y < buffer.Rows; y++)
        {
            for (int x = 0; x < buffer.Cols; x++)
            {
                Cell cell = buffer.Get(x, y);
                if (cell.Width == Cell.WSkip)
                {
                    continue;
                }

                sb.Append(cell.Rune is >= 0x20 and <= 0x7E or >= 0xA0 and <= 0xFFFD
                    && !char.IsSurrogate((char)cell.Rune)
                    ? (char)cell.Rune
                    : '?');
            }

            sb.Append('\n');
        }

        return sb.ToString();
    }

    [Test]
    public async Task SessionsCommand_OpensSharedPicker_WithStoreEntries()
    {
        var store = new MemorySessionStore();
        Session current = (await store.CreateAsync("/repo/alpha", "code", "test", "test-model")).Value with
        {
            Title = "Fix widget test",
            UpdatedAt = DateTimeOffset.UtcNow.AddMinutes(-12),
        };
        await store.UpdateAsync(current);
        using var rig = ReplTestRig.Create(
            sessionStore: store,
            session: current,
            cols: 108,
            rows: 34,
            shell: ShellChromeConfig.Default);

        var catalog = ReplCommandCatalog.CreateDefault();
        await Assert.That(catalog.TryResolve("sessions", out IReplCommand? sessions)).IsTrue();
        await sessions!.ExecuteAsync(
            new TuiCommandContext(rig.Runner, "sessions"),
            CancellationToken.None);

        await Assert.That(rig.Runner.Overlays.SessionPicker.Overlay.Visible).IsTrue();
        await Assert.That(rig.Runner._palette.State.Visible).IsFalse();
        await Assert.That(rig.Runner.Overlays.SessionPicker.Overlay.State.Entries.Count).IsEqualTo(1);
        SessionPickerEntry entry = rig.Runner.Overlays.SessionPicker.Overlay.State.Entries[0];
        await Assert.That(entry.SessionId).IsEqualTo(current.Id);
        await Assert.That(entry.Title).IsEqualTo("Fix widget test");
        await Assert.That(entry.IsActive).IsTrue();
        await Assert.That(entry.ProjectDirectory).IsEqualTo("/repo/alpha");
    }

    [Test]
    public async Task SlashSessions_AndCtrlS_OpenSharedPicker()
    {
        var store = new MemorySessionStore();
        Session current = (await store.CreateAsync(Directory.GetCurrentDirectory(), "code", "test", "test-model")).Value with
        {
            Title = "Current work",
        };
        await store.UpdateAsync(current);
        using var rig = ReplTestRig.Create(
            sessionStore: store,
            session: current,
            cols: 108,
            rows: 34,
            shell: ShellChromeConfig.Default);

        await rig.Runner.Pipeline.SubmitSlashAsync("/sessions", CancellationToken.None);
        await Assert.That(rig.Runner.Overlays.SessionPicker.Overlay.Visible).IsTrue();
        rig.Runner.Overlays.SessionPicker.Overlay.Hide();

        await rig.Runner.Input.HandleKeyAsync(CtrlKey('s'), CancellationToken.None);
        await Assert.That(rig.Runner.Overlays.SessionPicker.Overlay.Visible).IsTrue();
    }

    [Test]
    public async Task RenameSession_PersistsAndUpdatesCurrentTitleAndSidebar()
    {
        var store = new MemorySessionStore();
        Session current = (await store.CreateAsync("/repo/alpha", "code", "test", "test-model")).Value with
        {
            Title = "Old current",
        };
        await store.UpdateAsync(current);
        Session other = (await store.CreateAsync("/repo/alpha", "code", "test", "test-model")).Value with
        {
            Title = "Other",
        };
        await store.UpdateAsync(other);
        using var rig = ReplTestRig.Create(
            sessionStore: store,
            session: current,
            cols: 108,
            rows: 34,
            shell: ShellChromeConfig.Default);
        await rig.Runner.Sessions.SyncSessionsToStoreAsync(CancellationToken.None);
        await rig.Runner.Sessions.TryOpenSessionPickerAsync(CancellationToken.None);

        bool renamedCurrent = await rig.Runner.Sessions.RenameSessionAsync(
            current.Id,
            "Renamed current",
            CancellationToken.None);
        await Assert.That(renamedCurrent).IsTrue();
        await Assert.That(rig.Runner.SessionModel.Title).IsEqualTo("Renamed current");
        await Assert.That(rig.Screen.Sidebar!.State.SessionTitle).IsEqualTo("Renamed current");
        var storedCurrent = await store.GetAsync(current.Id);
        await Assert.That(storedCurrent.IsSuccess).IsTrue();
        await Assert.That(storedCurrent.Value.Title).IsEqualTo("Renamed current");
        await Assert.That(rig.Runner.Overlays.SessionPicker.Overlay.State.Entries.Any(e => e.SessionId == current.Id && e.Title == "Renamed current")).IsTrue();

        bool renamedOther = await rig.Runner.Sessions.RenameSessionAsync(other.Id, "Renamed other", CancellationToken.None);
        await Assert.That(renamedOther).IsTrue();
        var storedOther = await store.GetAsync(other.Id);
        await Assert.That(storedOther.IsSuccess).IsTrue();
        await Assert.That(storedOther.Value.Title).IsEqualTo("Renamed other");
    }

    [Test]
    public async Task DeleteSession_RefusesCurrentAndDeletesOther()
    {
        var store = new MemorySessionStore();
        Session current = (await store.CreateAsync("/repo/alpha", "code", "test", "test-model")).Value with
        {
            Title = "Current",
        };
        await store.UpdateAsync(current);
        Session other = (await store.CreateAsync("/repo/alpha", "code", "test", "test-model")).Value with
        {
            Title = "Other",
        };
        await store.UpdateAsync(other);
        using var rig = ReplTestRig.Create(
            sessionStore: store,
            session: current,
            cols: 108,
            rows: 34,
            shell: ShellChromeConfig.Default);
        await rig.Runner.Sessions.TryOpenSessionPickerAsync(CancellationToken.None);

        SessionPickerEntry currentEntry = rig.Runner.Overlays.SessionPicker.Overlay.State.Entries.Single(e => e.SessionId == current.Id);
        bool refused = await rig.Runner.Sessions.DeleteSessionAsync(currentEntry, CancellationToken.None);
        await Assert.That(refused).IsFalse();
        await Assert.That(rig.Runner.Overlays.SessionPicker.Overlay.State.Notice).Contains("current");
        await Assert.That(rig.Runner.Overlays.SessionPicker.Overlay.State.Entries.Any(e => e.SessionId == current.Id)).IsTrue();

        SessionPickerEntry otherEntry = rig.Runner.Overlays.SessionPicker.Overlay.State.Entries.Single(e => e.SessionId == other.Id);
        bool deleted = await rig.Runner.Sessions.DeleteSessionAsync(otherEntry, CancellationToken.None);
        await Assert.That(deleted).IsTrue();
        var fetched = await store.GetAsync(other.Id);
        await Assert.That(fetched.IsFailure).IsTrue();
        await Assert.That(rig.Runner.Overlays.SessionPicker.Overlay.State.Entries.Any(e => e.SessionId == other.Id)).IsFalse();
    }

    [Test]
    public async Task BusySession_BlocksRenameAndDelete()
    {
        var store = new MemorySessionStore();
        Session current = (await store.CreateAsync("/repo/alpha", "code", "test", "test-model")).Value with
        {
            Title = "Running",
        };
        await store.UpdateAsync(current);
        using var rig = ReplTestRig.Create(
            sessionStore: store,
            session: current,
            cols: 108,
            rows: 34,
            shell: ShellChromeConfig.Default);
        rig.TestAgent!.SetRunning(true);
        rig.Runner._replStore.Dispatch(new HarborAppMsg.AgentStarted());
        await rig.Runner.Sessions.TryOpenSessionPickerAsync(CancellationToken.None);

        SessionPickerEntry entry = rig.Runner.Overlays.SessionPicker.Overlay.State.Entries.Single(e => e.SessionId == current.Id);
        await Assert.That(entry.IsBusy).IsTrue();
        await Assert.That(entry.Status).IsEqualTo(SessionPickerStatus.Running);
        bool renamed = await rig.Runner.Sessions.RenameSessionAsync(current.Id, "Nope", CancellationToken.None);
        await Assert.That(renamed).IsFalse();
        await Assert.That(rig.Runner.Overlays.SessionPicker.Overlay.State.Notice).Contains("busy");
        bool deleted = await rig.Runner.Sessions.DeleteSessionAsync(entry, CancellationToken.None);
        await Assert.That(deleted).IsFalse();
        await Assert.That(rig.Runner.Overlays.SessionPicker.Overlay.State.Notice).Contains("busy");
    }

    [Test]
    public async Task NewSessionFromPicker_CreatesAndHides_AndRespectsBusy()
    {
        var store = new MemorySessionStore();
        Session current = (await store.CreateAsync(Directory.GetCurrentDirectory(), "code", "test", "test-model")).Value with
        {
            Title = "Current",
        };
        await store.UpdateAsync(current);
        using var rig = ReplTestRig.Create(
            sessionStore: store,
            session: current,
            cols: 108,
            rows: 34,
            shell: ShellChromeConfig.Default);
        await rig.Runner.Sessions.TryOpenSessionPickerAsync(CancellationToken.None);

        rig.TestAgent!.SetRunning(true);
        bool blocked = await rig.Runner.Sessions.CreateSessionFromPickerAsync(CancellationToken.None);
        await Assert.That(blocked).IsFalse();
        await Assert.That(rig.Runner.SessionModel.Id).IsEqualTo(current.Id);
        await Assert.That(rig.Runner.Overlays.SessionPicker.Overlay.State.Notice).Contains("busy");

        rig.TestAgent.SetRunning(false);
        bool created = await rig.Runner.Sessions.CreateSessionFromPickerAsync(CancellationToken.None);
        await Assert.That(created).IsTrue();
        await Assert.That(rig.Runner.SessionModel.Id).IsNotEqualTo(current.Id);
        await Assert.That(rig.Runner.Overlays.SessionPicker.Overlay.Visible).IsFalse();
        var listed = await store.ListAsync();
        await Assert.That(listed.IsSuccess).IsTrue();
        await Assert.That(listed.Value.Count).IsEqualTo(2);
    }

    [Test]
    public async Task PreviewLoad_PopulatesRecentPromptAndCount()
    {
        var store = new MemorySessionStore();
        Session current = (await store.CreateAsync("/repo/alpha", "code", "test", "test-model")).Value with
        {
            Title = "Preview session",
        };
        await store.UpdateAsync(current);
        _ = await store.AppendMessageAsync(current.Id, TestMessages.User("Fix the login flow", sessionId: current.Id));
        using var rig = ReplTestRig.Create(
            sessionStore: store,
            session: current,
            cols: 108,
            rows: 34,
            shell: ShellChromeConfig.Default);
        await rig.Runner.Sessions.TryOpenSessionPickerAsync(CancellationToken.None);
        SessionPickerEntry entry = rig.Runner.Overlays.SessionPicker.Overlay.State.Entries.Single(e => e.SessionId == current.Id);
        await rig.Runner.Sessions.LoadSessionPreviewAsync(entry, CancellationToken.None);

        SessionPickerEntry updated = rig.Runner.Overlays.SessionPicker.Overlay.State.Entries.Single(e => e.SessionId == current.Id);
        await Assert.That(updated.RecentPrompt).IsEqualTo("Fix the login flow");
        await Assert.That(updated.MessageCount).IsEqualTo(1);
    }

    [Test]
    public async Task ShellSidebarRows_UseSharedMarkersAndMetadataSearch()
    {
        string dir = Directory.GetCurrentDirectory();
        var store = new MemorySessionStore();
        Session current = (await store.CreateAsync(dir, "code", "test", "test-model")).Value with
        {
            Title = "Fix widget test",
            UpdatedAt = DateTimeOffset.UtcNow.AddMinutes(-12),
            GitIsDirty = true,
        };
        await store.UpdateAsync(current);
        Session other = (await store.CreateAsync("/repo/other", "code", "test", "special-model")).Value with
        {
            Title = "Panel layout",
            UpdatedAt = DateTimeOffset.UtcNow.AddHours(-1),
        };
        await store.UpdateAsync(other);
        using var rig = ReplTestRig.Create(
            sessionStore: store,
            session: current,
            cols: 108,
            rows: 34,
            shell: ShellChromeConfig.Default);
        rig.Runner.Overlays.SessionPicker.TogglePin(current.Id);
        rig.Runner._replStore.Dispatch(new HarborAppMsg.OpenTab(new SessionTab(SessionId.Create(other.Id), other.Title)));
        rig.Runner._replStore.Dispatch(new HarborAppMsg.OpenTab(new SessionTab(SessionId.Create(current.Id), current.Title)));
        rig.Runner._replStore.Dispatch(new HarborAppMsg.MarkTabUnread(SessionId.Create(other.Id)));
        await rig.Runner.Sessions.SyncSessionsToStoreAsync(CancellationToken.None);
        rig.Runner.Shell.Sync(108, 34);

        ShellSidebarState state = rig.Screen.ShellSidebar!.ShellState;
        ShellSessionRow currentRow = state.SessionRows.Single(r => r.Id == current.Id);
        await Assert.That(currentRow.IsActive).IsTrue();
        await Assert.That(currentRow.IsPinned).IsTrue();
        await Assert.That(currentRow.IsDirty).IsTrue();
        await Assert.That(currentRow.RelativeTime).IsEqualTo("12m");
        ShellSessionRow otherRow = state.SessionRows.Single(r => r.Id == other.Id);
        await Assert.That(otherRow.StatusKind).IsEqualTo(SessionPickerStatus.Unread);

        string art = PaintSidebar(state);
        await Assert.That(art).Contains("Fix widget test");
        await Assert.That(art).Contains("12m");
        await Assert.That(art).Contains("*");
        await Assert.That(art).Contains("~");
        await Assert.That(art).Contains("•");

        rig.TestAgent!.SetRunning(true);
        rig.Runner._replStore.Dispatch(new HarborAppMsg.AgentStarted());
        rig.Runner.Shell.Sync(108, 34);
        ShellSessionRow runningRow = rig.Screen.ShellSidebar.ShellState.SessionRows.Single(r => r.Id == current.Id);
        await Assert.That(runningRow.StatusKind).IsEqualTo(SessionPickerStatus.Running);

        rig.Runner.Shell.BeginSearch();
        foreach (char c in "special-model")
        {
            rig.Runner.Shell.SearchAppend(c);
        }

        rig.Runner.Shell.Sync(108, 34);
        ShellSidebarState filtered = rig.Screen.ShellSidebar.ShellState;
        await Assert.That(filtered.SessionRows.Count).IsEqualTo(1);
        await Assert.That(filtered.SessionRows[0].Title).IsEqualTo("Panel layout");
    }
}
