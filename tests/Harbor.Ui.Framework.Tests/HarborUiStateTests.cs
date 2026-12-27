using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;

namespace Harbor.Ui.Framework.Tests;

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
        await Assert.That(store.State.Ui.Input.Text).IsEqualTo("hello");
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
}
