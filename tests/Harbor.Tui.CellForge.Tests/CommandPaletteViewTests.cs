using System.Text;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// Command palette (ctrl+p pattern): open/close, fuzzy filtering, keyboard
/// navigation, commit contract, and painted content. Deterministic — pure
/// state transitions plus one-off buffer paints.
/// </summary>
// #58: serialized vs theme tests — rendering reads global TerminalColorPalette.
[NotInParallel("pty")]
public class CommandPaletteViewTests
{
    private static readonly CommandItem[] Commands =
    [
        new("clear", "Clear session", "wipe the visible transcript"),
        new("fork", "Fork session", "branch from a message"),
        new("model", "Switch model", "pick another provider model", "ctrl+m"),
        new("quit", "Quit", "leave harbor"),
        new("help", "Help", "list commands"),
    ];

    private static CommandPaletteView Open() 
    {
        var palette = new CommandPaletteView();
        palette.Controller.Show(Commands);
        return palette;
    }

    private static KeyEvent Key(KeyCode code, KeyModifiers mods = KeyModifiers.None) =>
        KeyEvent.Simple(code, mods);

    [Test]
    public async Task Show_EmptyQuery_ListsAllSuggestions()
    {
        var palette = Open();

        await Assert.That(palette.State.Visible).IsTrue();
        await Assert.That(palette.State.Results).Count().IsEqualTo(Commands.Length);
        await Assert.That(palette.State.SelectedIndex).IsEqualTo(0);
    }

    [Test]
    public async Task HandleKey_QueryFilters_AndResetsSelection()
    {
        var palette = Open();
        _ = palette.HandleKey(KeyEvent.Char(new Rune('f')));
        _ = palette.HandleKey(KeyEvent.Char(new Rune('o')));
        _ = palette.HandleKey(KeyEvent.Char(new Rune('r')));

        await Assert.That(palette.State.Query).IsEqualTo("for");
        await Assert.That(palette.State.Results).Count().IsEqualTo(1);
        await Assert.That(palette.State.Results[0].Id).IsEqualTo("fork");
    }

    [Test]
    public async Task HandleKey_Escape_Hides()
    {
        var palette = Open();
        _ = palette.HandleKey(Key(KeyCode.Escape));

        await Assert.That(palette.State.Visible).IsFalse();
        await Assert.That(palette.State.Results).Count().IsEqualTo(0);
    }

    [Test]
    public async Task HandleKey_Arrows_MoveSelection_WithClamp()
    {
        var palette = Open();
        _ = palette.HandleKey(Key(KeyCode.Up)); // clamped at 0
        await Assert.That(palette.State.SelectedIndex).IsEqualTo(0);

        _ = palette.HandleKey(Key(KeyCode.Down));
        _ = palette.HandleKey(Key(KeyCode.Down));
        await Assert.That(palette.State.SelectedIndex).IsEqualTo(2);

        _ = palette.HandleKey(Key(KeyCode.PageUp));
        await Assert.That(palette.State.SelectedIndex).IsEqualTo(0); // clamped again
    }

    [Test]
    public async Task HandleKey_Enter_CommitsSelected_AndHides()
    {
        var palette = new CommandPaletteView();
        CommandItem? committed = null;
        palette.Controller.PushFrame(
            new PaletteFrame("Commands", "", Commands, ActionId: CommandPaletteActions.ExecuteItem),
            onCommitAsync: (item, _) =>
            {
                committed = item;
                palette.Controller.Hide();
                return Task.CompletedTask;
            });

        _ = palette.HandleKey(Key(KeyCode.Down));
        _ = palette.HandleKey(Key(KeyCode.Enter));
        _ = await palette.Controller.ExecutePendingAsync(CancellationToken.None);

        await Assert.That(committed).IsNotNull();
        await Assert.That(committed!.Id).IsEqualTo("fork");
        await Assert.That(palette.State.Visible).IsFalse();
    }

    [Test]
    public async Task HandleKey_Enter_OnEmptyResults_StaysOpenWithoutCommit()
    {
        var palette = new CommandPaletteView();
        bool committed = false;
        palette.Controller.PushFrame(
            new PaletteFrame("Commands", "", Commands, ActionId: CommandPaletteActions.ExecuteItem),
            onCommitAsync: (_, _) =>
            {
                committed = true;
                return Task.CompletedTask;
            });
        _ = palette.HandleKey(KeyEvent.Char(new Rune('ж'))); // no match
        _ = palette.HandleKey(Key(KeyCode.Enter));
        _ = await palette.Controller.ExecutePendingAsync(CancellationToken.None);

        await Assert.That(committed).IsFalse();
        await Assert.That(palette.State.Visible).IsTrue(); // nothing to run — stay open until Esc
    }

    [Test]
    public async Task HandleKey_Invisible_IsNotConsumed()
    {
        var palette = new CommandPaletteView();

        await Assert.That(palette.HandleKey(Key(KeyCode.Escape))).IsFalse();
        await Assert.That(palette.HandleKey(Key(KeyCode.Enter))).IsFalse();
    }

    [Test]
    public async Task HandleKey_Backspace_TrimsQuery()
    {
        var palette = Open();
        _ = palette.HandleKey(KeyEvent.Char(new Rune('m')));
        _ = palette.HandleKey(KeyEvent.Char(new Rune('o')));
        _ = palette.HandleKey(Key(KeyCode.Backspace));

        await Assert.That(palette.State.Query).IsEqualTo("m");
    }

    [Test]
    public async Task Paint_DrawsQueryListAndHints()
    {
        var palette = Open();
        _ = palette.HandleKey(KeyEvent.Char(new Rune('m')));

        var buffer = TestRender.Buffer(50, 10);
        palette.Paint(buffer, new Rect(2, 1, 46, 8));
        string art = TestRender.Art(buffer);

        await Assert.That(art).Contains("m");
        await Assert.That(art).Contains("Switch model");
        await Assert.That(art).Contains("esc close");
    }

    [Test]
    public async Task Paint_SelectedRow_IsHighlighted()
    {
        var palette = Open();
        var buffer = TestRender.Buffer(50, 10);
        palette.Paint(buffer, new Rect(2, 1, 46, 8));

        // Row 0 selected → accent bold title style.
        var cell = buffer.Get(3, 3); // first list row, first text column
        await Assert.That(cell.Style.Fg).IsEqualTo(ChatPalette.Accent);
    }

    [Test]
    public async Task Paint_Invisible_NothingDrawn()
    {
        var palette = new CommandPaletteView();
        var buffer = TestRender.Buffer(20, 6);
        palette.Paint(buffer, new Rect(0, 0, 20, 6));
        string art = TestRender.Art(buffer);

        await Assert.That(art.Trim()).IsEqualTo(string.Empty);
    }

    // #3628: HandleKey dispatches through the modal "palette" KeyContext.
    // These tests assert the behavior that dispatch produces: nav actions
    // drive both the legacy selection and GenericNavState, and only bound
    // gestures (plus typed runes) are consumed.

    [Test]
    public async Task HandleKey_ContextNavigation_DrivesBothSelections()
    {
        var palette = Open();
        _ = palette.HandleKey(Key(KeyCode.Down));
        _ = palette.HandleKey(Key(KeyCode.Down));

        await Assert.That(palette.State.SelectedIndex).IsEqualTo(2);
        await Assert.That(palette.State.VisualRowForSelectable(palette.State.SelectedIndex)).IsEqualTo(2);

        _ = palette.HandleKey(Key(KeyCode.Up));
        await Assert.That(palette.State.SelectedIndex).IsEqualTo(1);
        await Assert.That(palette.State.VisualRowForSelectable(palette.State.SelectedIndex)).IsEqualTo(1);
    }

    [Test]
    public async Task HandleKey_Page_MovesByPageAndDrivesState()
    {
        var palette = PaletteFixtures.OpenMany(12);
        _ = palette.HandleKey(Key(KeyCode.PageDown));
        await Assert.That(palette.State.SelectedIndex).IsEqualTo(5);
        await Assert.That(palette.State.VisualRowForSelectable(palette.State.SelectedIndex)).IsEqualTo(5);

        _ = palette.HandleKey(Key(KeyCode.PageUp));
        await Assert.That(palette.State.SelectedIndex).IsEqualTo(0);
        await Assert.That(palette.State.VisualRowForSelectable(palette.State.SelectedIndex)).IsEqualTo(0);
    }

    [Test]
    public async Task HandleKey_UnboundKey_NotConsumed()
    {
        var palette = Open();

        await Assert.That(palette.HandleKey(Key(KeyCode.F1))).IsFalse();
        await Assert.That(palette.HandleKey(KeyEvent.Char(new Rune('a'), KeyModifiers.Ctrl))).IsFalse();
    }

    [Test]
    public async Task HandleKey_Escape_PopsDrillDownFrame()
    {
        var palette = Open();
        palette.Controller.PushFrame(new PaletteFrame("Child", "root/child", [new("leaf", "Leaf")]));

        _ = palette.HandleKey(Key(KeyCode.Escape));

        await Assert.That(palette.State.CurrentBreadcrumb).IsEqualTo(string.Empty);
        await Assert.That(palette.State.Visible).IsTrue();
    }

    [Test]
    public async Task HandleKey_Backspace_OnEmptyQuery_PopsDrillDownFrame()
    {
        var palette = Open();
        palette.Controller.PushFrame(new PaletteFrame("Child", "root/child", [new("leaf", "Leaf")]));

        _ = palette.HandleKey(Key(KeyCode.Backspace));

        await Assert.That(palette.State.CurrentBreadcrumb).IsEqualTo(string.Empty);
        await Assert.That(palette.State.Visible).IsTrue();
    }

    [Test]
    public async Task HandleKey_TypedChar_AppendsToQuery()
    {
        var palette = Open();
        foreach (char c in "quit")
        {
            _ = palette.HandleKey(KeyEvent.Char(new Rune(c)));
        }

        await Assert.That(palette.State.Query).IsEqualTo("quit");
        await Assert.That(palette.State.Results).Count().IsEqualTo(1);
        await Assert.That(palette.State.Results[0].Id).IsEqualTo("quit");
    }

    [Test]
    public async Task HandleKey_Enter_StagesFrameCarriedCommit_AndEscapeDropsIt()
    {
        var palette = Open();
        CommandItem? committed = null;
        palette.Controller.PushFrame(
            new PaletteFrame("Child", "root/child", [new("leaf", "Leaf")]),
            onCommitAsync: (item, _) =>
            {
                committed = item;
                return Task.CompletedTask;
            });

        _ = palette.HandleKey(Key(KeyCode.Enter));
        var pending = palette.Controller.TakePendingCommit();
        await Assert.That(pending).IsNotNull();
        await Assert.That(pending!.Item.Id).IsEqualTo("leaf");
        await Assert.That(committed).IsNull(); // host runs the continuation, not the widget

        _ = palette.HandleKey(Key(KeyCode.Escape));
        await Assert.That(palette.Controller.TakePendingCommit()).IsNull(); // dropped with the frame
    }

    [Test]
    public async Task Paint_AfterTypedQuery_ShowsFilterAndHint()
    {
        var palette = Open();
        foreach (char c in "quit")
        {
            _ = palette.HandleKey(KeyEvent.Char(new Rune(c)));
        }

        var buffer = TestRender.Buffer(50, 10);
        palette.Paint(buffer, new Rect(2, 1, 46, 8));
        string art = TestRender.Art(buffer);

        await Assert.That(art).Contains("quit");
        await Assert.That(art).Contains("Quit");
        await Assert.That(art).Contains("esc close");
    }
}
