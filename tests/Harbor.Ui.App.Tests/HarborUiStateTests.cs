using System.Collections.Immutable;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.State;

namespace Harbor.Ui.App.Tests;

/// <summary>
///     Acceptance for the ADR-088 F5b Harbor TEA types: one typed root store over
///     the generic engine, the composed Harbor reducer, and the Harbor effect union.
/// </summary>
public class HarborUiStateTests
{
    [Test]
    public async Task HarborUiStore_IsTheSingleTypedRootOverTheGenericStore()
    {
        HarborUiStore store = HarborAppReducer.CreateStore();

        await Assert.That(store).IsTypeOf<HarborUiStore>();
        UiStore<HarborUiState, HarborAppMsg, HarborEffect> rootStore = store;
        await Assert.That(ReferenceEquals(rootStore, store)).IsTrue();
        await Assert.That(store.State).IsTypeOf<HarborUiState>();

        HarborEffect effect = store.Dispatch(new HarborAppMsg.InputText("hello"));
        await Assert.That(effect).IsTypeOf<HarborEffect.None>();
        await Assert.That(store.State.Workspace.Input.Text).IsEqualTo("hello");
        await Assert.That(store.Revision).IsEqualTo(1L);
    }

    [Test]
    public async Task HarborUiStore_ComposedReducerFoldsChatArmsThroughThePlugin()
    {
        HarborUiStore store = HarborUiStore.Create();

        _ = store.Dispatch(new HarborAppMsg.AgentStarted());
        await Assert.That(store.State.Chat.IsAgentRunning).IsTrue();

        _ = store.Dispatch(new HarborAppMsg.AgentEnded("idle"));
        await Assert.That(store.State.Chat.IsAgentRunning).IsFalse();
    }

    [Test]
    public async Task HarborAppReducer_NoOpFoldReturnsTheSameSnapshotReference()
    {
        var state = new HarborUiState();

        ReduceResult<HarborUiState, HarborEffect> noop =
            HarborAppReducer.Update(state, new HarborAppMsg.TogglePanel("missing"));
        await Assert.That(noop.State).IsSameReferenceAs(state);

        ReduceResult<HarborUiState, HarborEffect> viewport =
            HarborAppReducer.Update(state, new HarborAppMsg.Viewport(24));
        await Assert.That(viewport.State.Ui.ViewportLines).IsEqualTo(24);
        await Assert.That(viewport.Effect).IsTypeOf<HarborEffect.None>();
    }

    [Test]
    public async Task HarborUiState_ComposesGenericShell_AndSeparateWorkspaceSlice()
    {
        var state = new HarborUiState();

        await Assert.That(state.Ui).IsTypeOf<FrameworkUiState>();
        await Assert.That(state.Workspace).IsTypeOf<HarborWorkspaceState>();
        await Assert.That(state.Ui).IsSameReferenceAs(FrameworkUiState.Empty);
        await Assert.That(state.Workspace).IsSameReferenceAs(HarborWorkspaceState.Empty);

        var viewport = HarborAppReducer.Update(state, new HarborAppMsg.Viewport(12)).State;
        await Assert.That(viewport.Ui.ViewportLines).IsEqualTo(12);
        await Assert.That(viewport.Workspace).IsSameReferenceAs(state.Workspace);

        var input = HarborAppReducer.Update(state, new HarborAppMsg.InputText("hello")).State;
        await Assert.That(input.Workspace.Input.Text).IsEqualTo("hello");
        await Assert.That(input.Ui).IsSameReferenceAs(state.Ui);
    }

    [Test]
    public async Task PanelRuntimeAndWorkspaceData_StayInHarborWorkspaceState()
    {
        var state = HarborAppReducer.SeedPanels(
            new HarborUiState(),
            new HarborAppMsg.SeedPanels(
                ["file-tree"],
                ImmutableDictionary<string, TuiPanelState>.Empty.Add("file-tree", TuiPanelState.Visible),
                ImmutableDictionary<string, int>.Empty.Add("file-tree", 32)));

        await Assert.That(state.Ui.PanelOrder.SequenceEqual(new[] { "file-tree" })).IsTrue();
        await Assert.That(state.Ui.PanelSizes["file-tree"]).IsEqualTo(32);
        await Assert.That(state.Ui.PanelStates["file-tree"]).IsEqualTo(TuiPanelState.Visible);

        string dir = Path.Combine(Path.GetTempPath(), "f5d-workspace");
        state = HarborAppReducer.SetPanelDirectory(state, "file-tree", dir);
        await Assert.That(state.Workspace.ResolvePanelDirectory("file-tree")).IsEqualTo(dir);
        state = HarborAppReducer.SetPanelCursor(state, "file-tree", 4);
        await Assert.That(state.Workspace.PanelCursors["file-tree"]).IsEqualTo(4);

        var entries = ImmutableArray.Create(new FileTreeEntry("a.txt", dir + "/a.txt", false, false));
        var snapshot = FileTreeSnapshot.Completed(dir, entries, false, 1);
        state = HarborAppReducer.SetFileTree(state, "file-tree", snapshot);
        await Assert.That(state.Workspace.FileTreeFor("file-tree", dir)).IsEqualTo(snapshot);
        state = HarborAppReducer.ToggleFileTreeExpansion(state, "file-tree", dir);
        await Assert.That(state.Workspace.IsFileTreeNodeExpanded("file-tree", dir)).IsTrue();

        var cards = ImmutableArray.Create(
            new PrCommentCard("reviewer", "a.txt", 1, "nit", ImmutableArray<string>.Empty));
        state = HarborAppReducer.Update(state, new HarborAppMsg.SetPrComments("pr-comment-cards", cards)).State;
        await Assert.That(state.Workspace.PrCommentsFor("pr-comment-cards").SequenceEqual(cards)).IsTrue();
    }
}
