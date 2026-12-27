using TUnit.Assertions;
using TUnit.Assertions.Extensions;

using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
namespace Harbor.Ui.App.Tests;

/// <summary>
///     Reducer acceptance for issue #400 slice 1/2: the markup overlay opens
///     on an image row, edits fold through the store, and Esc closes it —
///     with the scroll snapshot intact for the host to restore.
/// </summary>
public class MarkupReducerTests
{
    private static HarborUiState Open() =>
        HarborChatReducer.Update(new HarborUiState(), new HarborAppMsg.OpenMarkup(
            "/shots/broken.png", "broken.png", 800, 600, ScrollOffset: 12)).State;

    [Test]
    public async Task Open_SnapshotsScroll_AndStartsEmpty()
    {
        var state = Open();
        var markup = state.Chat.Markup;

        await Assert.That(markup.IsOpen).IsTrue();
        await Assert.That(markup.SourceName).IsEqualTo("broken.png");
        await Assert.That(markup.SavedScrollOffset).IsEqualTo(12);
        await Assert.That(markup.Model.Items.Length).IsEqualTo(0);
        await Assert.That(markup.Cursor).IsEqualTo(NormalizedPoint.Create(0.5, 0.5));
    }

    [Test]
    public async Task Close_DiscardsSession()
    {
        var state = HarborChatReducer.Update(Open(), new HarborAppMsg.CloseMarkup()).State;

        await Assert.That(state.Chat.Markup.IsOpen).IsFalse();
        await Assert.That(state.Chat.Markup).IsEqualTo(MarkupOverlayState.Closed);
    }

    [Test]
    public async Task Close_RestoresSavedScrollOffset()
    {
        var opened = HarborChatReducer.Update(
            new HarborUiState
            {
                Ui = FrameworkUiState.Empty with { ViewportLines = 10, TotalLines = 50, ScrollOffset = 12 }
            },
            new HarborAppMsg.OpenMarkup("/shots/broken.png", "broken.png", 800, 600, ScrollOffset: 12)).State;
        var drifted = opened with { Ui = opened.Ui.SetScroll(30) };

        var closed = HarborChatReducer.Update(drifted, new HarborAppMsg.CloseMarkup()).State;

        await Assert.That(closed.Ui.ScrollOffset).IsEqualTo(12);
    }

    [Test]
    public async Task Place_AddsActiveTool_AtCursor()
    {
        var state = HarborChatReducer.Update(Open(), new HarborAppMsg.MarkupPlace()).State;

        await Assert.That(state.Chat.Markup.Model.Items.Length).IsEqualTo(1);
        await Assert.That(state.Chat.Markup.Model.Items[0].Kind).IsEqualTo(MarkupKind.Arrow);
        await Assert.That(state.Chat.Markup.Model.SelectedId).IsEqualTo(1);
    }

    [Test]
    public async Task TextPlace_NeedsPendingText_AndClearsIt()
    {
        var tooEarly = HarborChatReducer.Update(Open(), new HarborAppMsg.MarkupSelectTool(MarkupKind.Text)).State;
        tooEarly = HarborChatReducer.Update(tooEarly, new HarborAppMsg.MarkupPlace()).State;
        await Assert.That(tooEarly.Chat.Markup.Model.Items.Length).IsEqualTo(0);

        var typed = HarborChatReducer.Update(tooEarly, new HarborAppMsg.MarkupSetPendingText("here")).State;
        var placed = HarborChatReducer.Update(typed, new HarborAppMsg.MarkupPlace()).State;
        await Assert.That(placed.Chat.Markup.Model.Items.Length).IsEqualTo(1);
        await Assert.That(placed.Chat.Markup.Model.Items[0].Text).IsEqualTo("here");
        await Assert.That(placed.Chat.Markup.PendingText).IsEmpty();
    }

    [Test]
    public async Task Nudge_Undo_Redo_RoundTrip()
    {
        var state = Open();
        state = HarborChatReducer.Update(state, new HarborAppMsg.MarkupPlace()).State;
        double before = state.Chat.Markup.Model.Items[0].From.X;

        state = HarborChatReducer.Update(state, new HarborAppMsg.MarkupNudge(0.1, 0)).State;
        await Assert.That(state.Chat.Markup.Model.Items[0].From.X).IsEqualTo(before + 0.1);

        state = HarborChatReducer.Update(state, new HarborAppMsg.MarkupUndo()).State;
        await Assert.That(state.Chat.Markup.Model.Items[0].From.X).IsEqualTo(before);

        state = HarborChatReducer.Update(state, new HarborAppMsg.MarkupRedo()).State;
        await Assert.That(state.Chat.Markup.Model.Items[0].From.X).IsEqualTo(before + 0.1);
    }

    [Test]
    public async Task MouseDrag_PlacesRectangle_ThroughDraft()
    {
        var state = Open();
        state = HarborChatReducer.Update(state, new HarborAppMsg.MarkupSelectTool(MarkupKind.Rectangle)).State;
        state = HarborChatReducer.Update(state, new HarborAppMsg.MarkupPressAt(0.2, 0.2)).State;
        await Assert.That(state.Chat.Markup.Draft is not null).IsTrue();

        state = HarborChatReducer.Update(state, new HarborAppMsg.MarkupDragTo(0.4, 0.5)).State;
        state = HarborChatReducer.Update(state, new HarborAppMsg.MarkupReleaseAt(0.4, 0.5)).State;

        var markup = state.Chat.Markup;
        await Assert.That(markup.Draft is null).IsTrue();
        await Assert.That(markup.Model.Items.Length).IsEqualTo(1);
        await Assert.That(markup.Model.Items[0].From).IsEqualTo(NormalizedPoint.Create(0.2, 0.2));
        await Assert.That(markup.Model.Items[0].To).IsEqualTo(NormalizedPoint.Create(0.4, 0.5));
    }

    [Test]
    public async Task Click_SelectsHit_OrMovesCursor()
    {
        var state = Open();
        state = HarborChatReducer.Update(state, new HarborAppMsg.MarkupPlace()).State;
        var first = state.Chat.Markup.Model.Items[0];
        state = HarborChatReducer.Update(state, new HarborAppMsg.MarkupSelectTool(MarkupKind.Rectangle)).State;
        state = HarborChatReducer.Update(state, new HarborAppMsg.MarkupPlace()).State;
        await Assert.That(state.Chat.Markup.Model.SelectedId).IsEqualTo(2);

        // Click on the first arrow selects it…
        state = HarborChatReducer.Update(state, new HarborAppMsg.MarkupSelectAt(first.From.X, first.From.Y)).State;
        await Assert.That(state.Chat.Markup.Model.SelectedId).IsEqualTo(first.Id);

        // …click on empty space moves the cursor instead.
        state = HarborChatReducer.Update(state, new HarborAppMsg.MarkupSelectAt(0.95, 0.95)).State;
        await Assert.That(state.Chat.Markup.Cursor).IsEqualTo(NormalizedPoint.Create(0.95, 0.95));
        await Assert.That(state.Chat.Markup.Model.SelectedId).IsEqualTo(first.Id);
    }

    [Test]
    public async Task Failed_SetsInlineError_Saved_ClearsIt()
    {
        var state = Open();
        state = HarborChatReducer.Update(state, new HarborAppMsg.MarkupFailed("unreadable PNG")).State;
        await Assert.That(state.Chat.Markup.Error).IsEqualTo("unreadable PNG");

        state = HarborChatReducer.Update(state, new HarborAppMsg.MarkupSaved("/shots/broken.annotated.png")).State;
        await Assert.That(state.Chat.Markup.Error).IsEmpty();
        await Assert.That(state.Chat.Markup.SavedPath).IsEqualTo("/shots/broken.annotated.png");
    }

    [Test]
    public async Task Arms_NoOp_WhenClosed()
    {
        var closed = new HarborUiState();
        var result = HarborChatReducer.Update(closed, new HarborAppMsg.MarkupPlace());

        await Assert.That(result.State).IsSameReferenceAs(closed);
    }
}
