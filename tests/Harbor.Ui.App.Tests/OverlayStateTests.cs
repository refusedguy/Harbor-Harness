using System.Collections.Immutable;
using Harbor.Ui.App.Auth;
using Harbor.Ui.App.Navigation;
using Harbor.Ui.App.Overlays;
using Harbor.Ui.App.Projection;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Services;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.Ui.App.Tests;

public sealed class OverlayStateTests
{
    [Test]
    public async Task Registry_IsOrderedUnique_AndExposesSeatSemantics()
    {
        ImmutableArray<OverlayDescriptor> all = OverlayRegistry.All;

        await Assert.That(all.IsDefaultOrEmpty).IsFalse();
        await Assert.That(all.Select(static d => d.Id).Distinct(StringComparer.Ordinal).Count())
            .IsEqualTo(all.Length);
        for (int i = 1; i < all.Length; i++)
        {
            await Assert.That(all[i].Order).IsGreaterThan(all[i - 1].Order);
        }

        await Assert.That(all.Any(static d => d.Id == OverlayIds.SetupChecklist)).IsTrue();
        await Assert.That(all.Any(static d => d.Id == OverlayIds.Dialog)).IsTrue();
        await Assert.That(all.Any(static d => d.Id == OverlayIds.Toast)).IsTrue();
        await Assert.That(OverlayRegistry.Get(OverlayIds.Toast)!.HitTransparent).IsTrue();
        await Assert.That(OverlayRegistry.Get(OverlayIds.Toast)!.Modal).IsFalse();
        await Assert.That(OverlayRegistry.Get(OverlayIds.Toast)!.BlocksInput).IsFalse();
        await Assert.That(OverlayRegistry.Get(OverlayIds.Dialog)!.BlocksInput).IsTrue();
        await Assert.That(OverlayRegistry.Get(OverlayIds.Dialog)!.CloseOnEscape).IsTrue();
        await Assert.That(OverlayRegistry.Get("missing-overlay")).IsNull();
    }

    [Test]
    public async Task Reducer_OrdersActiveByRegistry_FocusesAndClosesTopClosable()
    {
        OverlayUiState state = OverlayUiState.Empty;
        await Assert.That(state.IsEmpty).IsTrue();
        await Assert.That(state.HasInputBarrier).IsFalse();

        state = OverlayReducer.Reduce(state, new OverlayMsg.Open(OverlayIds.WhichKey));
        state = OverlayReducer.Reduce(state, new OverlayMsg.Open(OverlayIds.Dialog));
        state = OverlayReducer.Reduce(state, new OverlayMsg.Open(OverlayIds.Toast));
        await Assert.That(string.Join(",", state.Active))
            .IsEqualTo(string.Join(",", new[] { OverlayIds.Dialog, OverlayIds.Toast, OverlayIds.WhichKey }));
        await Assert.That(state.FocusedId).IsEqualTo(OverlayIds.Toast);
        await Assert.That(state.IsActive(OverlayIds.Dialog)).IsTrue();
        await Assert.That(state.TopModalId).IsEqualTo(OverlayIds.WhichKey);
        await Assert.That(state.TopClosableId).IsEqualTo(OverlayIds.WhichKey);
        await Assert.That(state.HasInputBarrier).IsTrue();

        state = OverlayReducer.Reduce(state, new OverlayMsg.Focus(OverlayIds.Dialog));
        await Assert.That(state.FocusedId).IsEqualTo(OverlayIds.Dialog);
        state = OverlayReducer.Reduce(state, new OverlayMsg.Focus("missing-overlay"));
        await Assert.That(state.FocusedId).IsEqualTo(OverlayIds.Dialog);

        state = OverlayReducer.Reduce(state, new OverlayMsg.CloseTop());
        await Assert.That(state.IsActive(OverlayIds.WhichKey)).IsFalse();
        await Assert.That(state.TopModalId).IsEqualTo(OverlayIds.Dialog);
        // Focus stays on an unrelated focused overlay; only closing the focused
        // overlay hands focus to the highest remaining seat.
        await Assert.That(state.FocusedId).IsEqualTo(OverlayIds.Dialog);

        state = OverlayReducer.Reduce(state, new OverlayMsg.Toggle(OverlayIds.Dialog));
        await Assert.That(state.IsActive(OverlayIds.Dialog)).IsFalse();
        state = OverlayReducer.Reduce(state, new OverlayMsg.Toggle(OverlayIds.Dialog));
        await Assert.That(state.IsActive(OverlayIds.Dialog)).IsTrue();

        state = OverlayReducer.Reduce(state, new OverlayMsg.Open("missing-overlay"));
        await Assert.That(state.Active.Length).IsEqualTo(2);
        state = OverlayReducer.Reduce(state, new OverlayMsg.Close(OverlayIds.Dialog));
        await Assert.That(state.IsActive(OverlayIds.Dialog)).IsFalse();
        state = OverlayReducer.Reduce(state, new OverlayMsg.Clear());
        await Assert.That(state.IsEmpty).IsTrue();
    }

    [Test]
    public async Task HarborReducer_FoldsOverlaySlice_AndResetClearsIt()
    {
        HarborUiStore store = HarborUiStore.Create();
        _ = store.Dispatch(new HarborAppMsg.Overlay(new OverlayMsg.Open(OverlayIds.FilePicker)));
        _ = store.Dispatch(new HarborAppMsg.Overlay(new OverlayMsg.Open(OverlayIds.ContextBreakdown)));

        await Assert.That(store.State.Overlays.Active.Length).IsEqualTo(2);
        await Assert.That(store.State.Overlays.FocusedId).IsEqualTo(OverlayIds.ContextBreakdown);

        _ = store.Dispatch(new HarborAppMsg.Reset());
        await Assert.That(store.State.Overlays.IsEmpty).IsTrue();
    }

    [Test]
    public async Task OverlayStates_DoNotLeakSecretBufferSentinel()
    {
        const string sentinel = "sk-OVERLAY-SENTINEL-DO-NOT-LEAK";
        var secrets = new ProviderAuthSecretBuffer();
        secrets.AppendSanitized(sentinel);

        HarborUiState state = new HarborUiState
        {
            OverlaySlices = new OverlaySlicesState
            {
                ContextBreakdown = new ContextBreakdownUiState(true, new ContextBreakdownData()),
                Toasts = ToastUiState.Empty,
                ImageViewer = ImageViewerUiState.Empty,
                FilePicker = FilePickerUiState.Empty,
                SetupChecklist = SetupChecklistUiState.Empty,
                WhichKey = WhichKeyUiState.Empty,
            },
        };

        await Assert.That(state.ToString().Contains(sentinel, StringComparison.Ordinal)).IsFalse();
        await Assert.That(secrets.ToString().Contains(sentinel, StringComparison.Ordinal)).IsFalse();
    }
}

public sealed class ToastStateTests
{
    private static ToastNotification Note(string message, ToastKind kind = ToastKind.Info, int index = 0) =>
        new(Guid.Parse($"{index + 1:D8}-0000-0000-0000-000000000000"), message, kind, DateTimeOffset.UnixEpoch);

    [Test]
    public async Task Queue_HoldsPendingUntilDrained_AndDrainsAtMostFour()
    {
        ToastUiState state = ToastUiState.Empty;
        await Assert.That(state.IsEmpty).IsTrue();

        for (int i = 0; i < 5; i++)
        {
            state = ToastReducer.Reduce(state, new ToastMsg.Show(Note("n" + i, index: i)));
        }

        await Assert.That(state.Count).IsEqualTo(5);
        await Assert.That(state.Active.Length).IsEqualTo(0);
        await Assert.That(state.Pending.Length).IsEqualTo(5);

        state = ToastReducer.Reduce(state, new ToastMsg.Drain());
        await Assert.That(state.Active.Length).IsEqualTo(ToastUiState.MaxVisible);
        await Assert.That(state.Pending.Length).IsEqualTo(1);
        await Assert.That(state.IsEmpty).IsFalse();
        await Assert.That(state.Active[0].Message).IsEqualTo("n0");
        await Assert.That(state.Active[0].Kind).IsEqualTo(ToastKind.Info);
    }

    [Test]
    public async Task Tick_DismissesOldestOnLifetimeBoundary_AndDrainsBacklog()
    {
        ToastUiState state = ToastUiState.Empty;
        for (int i = 0; i < 5; i++)
        {
            state = ToastReducer.Reduce(state, new ToastMsg.Show(Note("n" + i, index: i)));
        }

        state = ToastReducer.Reduce(state, new ToastMsg.Drain());
        for (int i = 0; i < ToastUiState.DismissAfterTicks - 1; i++)
        {
            state = ToastReducer.Reduce(state, new ToastMsg.Tick());
        }

        await Assert.That(state.Active.Length).IsEqualTo(4);
        await Assert.That(state.Active[0].Message).IsEqualTo("n0");

        state = ToastReducer.Reduce(state, new ToastMsg.Tick());
        await Assert.That(state.TickCount).IsEqualTo(ToastUiState.DismissAfterTicks);
        await Assert.That(state.Active.Length).IsEqualTo(4);
        await Assert.That(state.Active[0].Message).IsEqualTo("n1");
        await Assert.That(state.Active[3].Message).IsEqualTo("n4");
        await Assert.That(state.Pending.Length).IsEqualTo(0);
    }

    [Test]
    public async Task Dismiss_RemovesVisibleOnly_DrainsBacklog_AndIgnoresUnknownOrPending()
    {
        ToastNotification first = Note("first", ToastKind.Success, 0);
        ToastNotification second = Note("second", ToastKind.Warning, 1);
        ToastUiState state = ToastUiState.Empty;
        state = ToastReducer.Reduce(state, new ToastMsg.Show(first));
        state = ToastReducer.Reduce(state, new ToastMsg.Show(second));
        state = ToastReducer.Reduce(state, new ToastMsg.Drain());

        await Assert.That(state.HasActive(first.Id)).IsTrue();
        await Assert.That(state.HasActive(Guid.Empty)).IsFalse();

        state = ToastReducer.Reduce(state, new ToastMsg.Dismiss(Guid.Empty));
        await Assert.That(state.Active.Length).IsEqualTo(2);

        state = ToastReducer.Reduce(state, new ToastMsg.Dismiss(first.Id));
        await Assert.That(state.HasActive(first.Id)).IsFalse();
        await Assert.That(state.Active.Length).IsEqualTo(1);
        await Assert.That(state.Active[0].Id).IsEqualTo(second.Id);

        state = ToastReducer.Reduce(state, new ToastMsg.Dismiss(second.Id));
        await Assert.That(state.Active.Length).IsEqualTo(0);

        state = ToastReducer.Reduce(state, new ToastMsg.Clear());
        await Assert.That(state.IsEmpty).IsTrue();
        await Assert.That(ToastReducer.Reduce(state, new ToastMsg.Show(new ToastNotification("", ToastKind.Info))).IsEmpty).IsTrue();
    }

    [Test]
    public async Task HarborReducer_FoldsToastSlice()
    {
        HarborUiStore store = HarborUiStore.Create();
        _ = store.Dispatch(new HarborAppMsg.Toast(new ToastMsg.Show(Note("saved", ToastKind.Success))));
        _ = store.Dispatch(new HarborAppMsg.Toast(new ToastMsg.Drain()));
        await Assert.That(store.State.Toasts.Active.Length).IsEqualTo(1);
        await Assert.That(store.State.Toasts.Active[0].Message).IsEqualTo("saved");

        _ = store.Dispatch(new HarborAppMsg.Toast(new ToastMsg.Clear()));
        await Assert.That(store.State.Toasts.IsEmpty).IsTrue();
    }
}

public sealed class FilePickerStateTests
{
    private static readonly FilePickerItem[] Files =
    [
        new("src/Harbor.Core/AgentLoop.cs", "agent loop"),
        new("src/Harbor.Core/Config.cs", "config"),
        new("README.md", "docs"),
        new("docs/ROADMAP.md", "docs"),
        new("src/tools", "folder", IsDirectory: true),
    ];

    private static IReadOnlyList<FilePickerItem> EngineFilter(
        string query,
        IReadOnlyList<FilePickerItem> files) =>
        FilePickerCatalog.Filter(query, files);

    [Test]
    public async Task Filter_FiltersByQuery_AndEmptyQueryPreservesOrder()
    {
        await Assert.That(FilePickerCatalog.Filter(string.Empty, Files).Count).IsEqualTo(Files.Length);
        await Assert.That(FilePickerCatalog.Filter("road", Files).Single().Path).IsEqualTo("docs/ROADMAP.md");
        await Assert.That(FilePickerCatalog.Filter("ROAD", Files).Single().Path).IsEqualTo("docs/ROADMAP.md");
        await Assert.That(FilePickerCatalog.Filter("zzzz", Files).Count).IsEqualTo(0);
        await Assert.That(FilePickerCatalog.Filter("config", []).Count).IsEqualTo(0);
    }

    [Test]
    public async Task Reducer_ShowQueryMoveScrollAndHide()
    {
        FilePickerUiState state = FilePickerReducer.Reduce(
            FilePickerUiState.Empty,
            new FilePickerMsg.Show([.. Files]),
            EngineFilter);
        await Assert.That(state.Visible).IsTrue();
        await Assert.That(state.Results.Length).IsEqualTo(Files.Length);
        await Assert.That(state.SelectedIndex).IsEqualTo(0);
        await Assert.That(state.SelectedItem.HasValue).IsTrue();
        await Assert.That(state.SelectedItem.Value.Path).IsEqualTo(Files[0].Path);

        state = FilePickerReducer.Reduce(state, new FilePickerMsg.Append("road"), EngineFilter);
        await Assert.That(state.Query).IsEqualTo("road");
        await Assert.That(state.Results.Length).IsEqualTo(1);
        await Assert.That(state.SelectedIndex).IsEqualTo(0);

        state = FilePickerReducer.Reduce(state, new FilePickerMsg.Backspace(), EngineFilter);
        await Assert.That(state.Query).IsEqualTo("roa");
        state = FilePickerReducer.Reduce(state, new FilePickerMsg.Backspace(), EngineFilter);
        state = FilePickerReducer.Reduce(state, new FilePickerMsg.Backspace(), EngineFilter);
        state = FilePickerReducer.Reduce(state, new FilePickerMsg.Backspace(), EngineFilter);
        await Assert.That(state.Query).IsEqualTo(string.Empty);
        await Assert.That(state.Results.Length).IsEqualTo(Files.Length);

        state = FilePickerReducer.Reduce(state, new FilePickerMsg.Move(99), EngineFilter);
        await Assert.That(state.SelectedIndex).IsEqualTo(Files.Length - 1);
        state = FilePickerReducer.Reduce(state, new FilePickerMsg.MoveTo(-5), EngineFilter);
        await Assert.That(state.SelectedIndex).IsEqualTo(0);
        state = FilePickerReducer.Reduce(state, new FilePickerMsg.MoveTo(4), EngineFilter);
        state = FilePickerReducer.Reduce(state, new FilePickerMsg.EnsureVisible(2), EngineFilter);
        await Assert.That(state.ScrollOffset).IsEqualTo(3);

        state = FilePickerReducer.Reduce(state, new FilePickerMsg.Hide(), EngineFilter);
        await Assert.That(state.Visible).IsFalse();
        await Assert.That(state.Query).IsEqualTo(string.Empty);
        await Assert.That(state.Results.Length).IsEqualTo(0);
        await Assert.That(state.SelectedIndex).IsEqualTo(0);
        await Assert.That(state.ScrollOffset).IsEqualTo(0);
        await Assert.That(state.SelectedItem.HasNoValue).IsTrue();
    }

    [Test]
    public async Task Controller_CommitPreviewAndDispatch()
    {
        FilePickerItem? committed = null;
        var controller = new FilePickerController(
            commit: item => committed = item,
            preview: static item => item.Path.EndsWith("ROADMAP.md", StringComparison.Ordinal) ? ["# Roadmap"] : null,
            filter: EngineFilter);

        controller.Show(Files);
        await Assert.That(controller.Visible).IsTrue();
        // Selected item preview is empty: AgentLoop has no preview lines and
        // only ROADMAP has a host fallback.
        await Assert.That(controller.SelectedPreview.Count).IsEqualTo(0);

        controller.MoveTo(3, rows: 4);
        await Assert.That(controller.SelectedItem.Value.Path).IsEqualTo("docs/ROADMAP.md");
        await Assert.That(controller.SelectedPreview[0]).IsEqualTo("# Roadmap");

        controller.Move(1, rows: 4);
        await Assert.That(controller.SelectedItem.Value.IsDirectory).IsTrue();
        await Assert.That(controller.SelectedPreview[0]).IsEqualTo("(directory)");

        controller.MoveTo(1, rows: 4);
        await Assert.That(controller.CommitSelected()).IsTrue();
        await Assert.That(controller.Visible).IsFalse();
        await Assert.That(committed).IsNotNull();
        await Assert.That(committed!.Path).IsEqualTo(Files[1].Path);

        controller.Dispatch(new FilePickerMsg.Show([.. Files]));
        controller.Dispatch(new FilePickerMsg.Append("config"));
        await Assert.That(controller.Results.Count).IsEqualTo(1);
        controller.Dispatch(new FilePickerMsg.Hide());
        await Assert.That(controller.Visible).IsFalse();
        await Assert.That(controller.CommitSelected()).IsFalse();
    }

    [Test]
    public async Task ClipPreview_CapsLongPreview()
    {
        string[] lines = Enumerable.Range(0, FilePickerUiState.MaxPreviewLines + 5).Select(i => "l" + i).ToArray();
        IReadOnlyList<string> clipped = FilePickerReducer.ClipPreview(lines);
        await Assert.That(clipped.Count).IsEqualTo(FilePickerUiState.MaxPreviewLines);
        await Assert.That(FilePickerReducer.ClipPreview(null).Count).IsEqualTo(0);
    }

    [Test]
    public async Task HarborReducer_FoldsFilePickerSlice()
    {
        HarborUiStore store = HarborUiStore.Create();
        _ = store.Dispatch(new HarborAppMsg.FilePicker(new FilePickerMsg.Show([.. Files])));
        _ = store.Dispatch(new HarborAppMsg.FilePicker(new FilePickerMsg.Append("road")));
        await Assert.That(store.State.FilePicker.Visible).IsTrue();
        await Assert.That(store.State.FilePicker.Results.Length).IsEqualTo(1);

        _ = store.Dispatch(new HarborAppMsg.FilePicker(new FilePickerMsg.Hide()));
        await Assert.That(store.State.FilePicker.Visible).IsFalse();
    }
}

public sealed class OverlayWidgetStateTests
{
    [Test]
    public async Task ContextBreakdown_ReducerAndStore()
    {
        ContextBreakdownUiState state = ContextBreakdownReducer.Reduce(
            ContextBreakdownUiState.Empty,
            new ContextBreakdownMsg.Show(new ContextBreakdownData(ContextTokensUsed: 42, ContextWindow: 100)));
        await Assert.That(state.Visible).IsTrue();
        await Assert.That(state.Data.ContextTokensUsed).IsEqualTo(42);
        state = ContextBreakdownReducer.Reduce(state, new ContextBreakdownMsg.Hide());
        await Assert.That(state.Visible).IsFalse();
        await Assert.That(state.Data.ContextWindow).IsEqualTo(100);

        HarborUiStore store = HarborUiStore.Create();
        _ = store.Dispatch(new HarborAppMsg.ContextBreakdown(new ContextBreakdownMsg.Show(new ContextBreakdownData())));
        await Assert.That(store.State.ContextBreakdown.Visible).IsTrue();
    }

    [Test]
    public async Task ImageViewer_ReducerClampsZoom_AndStore()
    {
        ImageViewerUiState state = ImageViewerReducer.Reduce(ImageViewerUiState.Empty, new ImageViewerMsg.Open());
        await Assert.That(state.IsOpen).IsTrue();
        await Assert.That(state.Zoom).IsEqualTo(100);
        for (int i = 0; i < 20; i++)
        {
            state = ImageViewerReducer.Reduce(state, new ImageViewerMsg.ZoomIn());
        }

        await Assert.That(state.Zoom).IsEqualTo(ImageViewerUiState.MaxZoom);
        for (int i = 0; i < 40; i++)
        {
            state = ImageViewerReducer.Reduce(state, new ImageViewerMsg.ZoomOut());
        }

        await Assert.That(state.Zoom).IsEqualTo(ImageViewerUiState.MinZoom);
        state = ImageViewerReducer.Reduce(state, new ImageViewerMsg.Open());
        await Assert.That(state.Zoom).IsEqualTo(100);
        state = ImageViewerReducer.Reduce(state, new ImageViewerMsg.Close());
        await Assert.That(state.IsOpen).IsFalse();
        await Assert.That(state.Zoom).IsEqualTo(100);

        HarborUiStore store = HarborUiStore.Create();
        _ = store.Dispatch(new HarborAppMsg.ImageViewer(new ImageViewerMsg.Open()));
        _ = store.Dispatch(new HarborAppMsg.ImageViewer(new ImageViewerMsg.ZoomIn()));
        await Assert.That(store.State.ImageViewer.IsOpen).IsTrue();
        await Assert.That(store.State.ImageViewer.Zoom).IsEqualTo(125);
    }

    [Test]
    public async Task SetupChecklist_Controller_GateAndTaskUpdates()
    {
        var controller = new SetupChecklistController();
        await Assert.That(controller.Visible).IsFalse();
        await Assert.That(controller.GateArmed).IsFalse();

        await Assert.That(controller.SetTask(SetupTaskIds.ConfigFile, true)).IsTrue();
        await Assert.That(controller.SetTask(SetupTaskIds.ConfigFile, true)).IsFalse();
        await Assert.That(controller.SetTask(" ", true)).IsFalse();
        await Assert.That(controller.Model.CompletedCount).IsEqualTo(1);
        await Assert.That(controller.Visible).IsFalse();

        controller.ArmGate();
        controller.Show();
        await Assert.That(controller.Visible).IsTrue();
        await Assert.That(controller.GateArmed).IsTrue();

        await Assert.That(controller.SetTask(SetupTaskIds.FirstPrompt, true)).IsTrue();
        await Assert.That(controller.Visible).IsTrue();
        await Assert.That(controller.Model.CompletedCount).IsEqualTo(2);
        await Assert.That(controller.CompletionSnapshot()[SetupTaskIds.FirstPrompt]).IsTrue();

        controller.Hide();
        await Assert.That(controller.Visible).IsFalse();
        await Assert.That(controller.GateArmed).IsFalse();
        await Assert.That(controller.SetTask(SetupTaskIds.Workspace, true)).IsTrue();
        await Assert.That(controller.Visible).IsFalse();

        controller.SetModel(null);
        await Assert.That(controller.Model.CompletedCount).IsEqualTo(0);
        controller.SetModel(SetupChecklistModel.Empty);
        await Assert.That(controller.Model.ProgressText).IsEqualTo("0/5");

        HarborUiStore store = HarborUiStore.Create();
        _ = store.Dispatch(new HarborAppMsg.SetupChecklist(new SetupChecklistMsg.Show()));
        await Assert.That(store.State.SetupChecklist.Visible).IsTrue();
        _ = store.Dispatch(new HarborAppMsg.SetupChecklist(new SetupChecklistMsg.SetModel(null)));
        await Assert.That(store.State.SetupChecklist.Model.CompletedCount).IsEqualTo(0);
        _ = store.Dispatch(new HarborAppMsg.SetupChecklist(new SetupChecklistMsg.Hide()));
        await Assert.That(store.State.SetupChecklist.Visible).IsFalse();
    }

    [Test]
    public async Task WhichKey_Reducer_ShowsContextLeaderAndPending()
    {
        WhichKeyUiState state = WhichKeyReducer.Reduce(WhichKeyUiState.Empty, new WhichKeyMsg.Show(null));
        await Assert.That(state.IsShown).IsTrue();
        await Assert.That(state.HasContext).IsFalse();

        state = WhichKeyReducer.Reduce(state, new WhichKeyMsg.Show(new WhichKeyContext("timeline", "palette")));
        await Assert.That(state.HasContext).IsTrue();
        await Assert.That(state.Context.Value.FocusedPanelId).IsEqualTo("timeline");

        state = WhichKeyReducer.Reduce(state, new WhichKeyMsg.SetLeaderBindings(
            [new LeaderEntry("session", 'n', "new session")]));
        await Assert.That(state.LeaderBindings.Length).IsEqualTo(1);
        await Assert.That(state.LeaderBindings[0].Chord).IsEqualTo('n');

        state = WhichKeyReducer.Reduce(state, new WhichKeyMsg.SetPending('N'));
        await Assert.That(state.PendingChord.HasValue).IsTrue();
        await Assert.That(state.PendingChord.Value).IsEqualTo('n');
        state = WhichKeyReducer.Reduce(state, new WhichKeyMsg.SetPending(null));
        await Assert.That(state.PendingChord.HasNoValue).IsTrue();

        state = WhichKeyReducer.Reduce(state, new WhichKeyMsg.Hide());
        await Assert.That(state.IsShown).IsFalse();
        await Assert.That(state.Context.HasValue).IsTrue();
        state = WhichKeyReducer.Reduce(state, new WhichKeyMsg.SetContext(null));
        await Assert.That(state.Context.HasNoValue).IsTrue();

        HarborUiStore store = HarborUiStore.Create();
        _ = store.Dispatch(new HarborAppMsg.WhichKey(new WhichKeyMsg.Show(new WhichKeyContext("p", null))));
        await Assert.That(store.State.WhichKey.IsShown).IsTrue();
    }

    [Test]
    public async Task LeaderKey_ReducerStateMachine()
    {
        LeaderKeyUiState state = LeaderKeyUiState.Empty;
        await Assert.That(state.IsPending).IsFalse();
        await Assert.That(state.PendingMessage).IsNull();

        state = LeaderKeyReducer.Arm(state, 1000);
        await Assert.That(state.IsPending).IsTrue();
        await Assert.That(LeaderKeyReducer.Arm(state, 1500)).IsEqualTo(state);
        await Assert.That(state.IsWithinWindow(1000 + LeaderKeyUiState.TimeoutMs)).IsTrue();
        await Assert.That(LeaderKeyReducer.ExpireIfNeeded(state, 1000 + LeaderKeyUiState.TimeoutMs + 1).IsPending).IsFalse();

        (LeaderKeyUiState resolved, bool within) = LeaderKeyReducer.Resolve(state, 1200);
        await Assert.That(within).IsTrue();
        await Assert.That(resolved.IsPending).IsFalse();
        (LeaderKeyUiState expired, bool expiredWithin) = LeaderKeyReducer.Resolve(
            LeaderKeyReducer.Arm(LeaderKeyUiState.Empty, 0),
            LeaderKeyUiState.TimeoutMs + 1);
        await Assert.That(expiredWithin).IsFalse();
        await Assert.That(expired.IsPending).IsFalse();

        (LeaderKeyUiState cancelled, bool wasArmed) = LeaderKeyReducer.Cancel(state);
        await Assert.That(wasArmed).IsTrue();
        await Assert.That(cancelled.IsPending).IsFalse();
        (LeaderKeyUiState notArmed, bool cancelledAgain) = LeaderKeyReducer.Cancel(cancelled);
        await Assert.That(cancelledAgain).IsFalse();
        await Assert.That(notArmed.IsPending).IsFalse();

        var message = new HarborAppMsg.Quit();
        state = LeaderKeyReducer.Stage(cancelled, message);
        await Assert.That(state.PendingMessage).IsSameReferenceAs(message);
        (LeaderKeyUiState drained, HarborAppMsg? taken) = LeaderKeyReducer.Take(state);
        await Assert.That(taken).IsSameReferenceAs(message);
        await Assert.That(drained.PendingMessage).IsNull();
        (LeaderKeyUiState emptyTake, HarborAppMsg? nothing) = LeaderKeyReducer.Take(drained);
        await Assert.That(nothing).IsNull();
        await Assert.That(emptyTake.PendingMessage).IsNull();

        state = LeaderKeyReducer.Stage(LeaderKeyReducer.Arm(LeaderKeyUiState.Empty, 10), message);
        state = LeaderKeyReducer.Clear(state);
        await Assert.That(state.IsPending).IsFalse();
        await Assert.That(state.PendingMessage).IsNull();
    }
}
