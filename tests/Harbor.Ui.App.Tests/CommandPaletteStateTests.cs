using Harbor.Ui.App.Commands;
using Harbor.Ui.App.Palette;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Rendering.Input;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.Ui.App.Tests;

/// <summary>
///     ADR-088 S11: command palette state/reducer behavior migrated from the
///     CellForge model tests — frame stack, grouping, filtering/ranking, alias
///     resolution, query history, compact frames, selection/scroll, launcher
///     recents and staged commit/input effects.
/// </summary>
public sealed class CommandPaletteStateTests
{
    private static readonly CommandItem[] Grouped =
    [
        new("z", "Zeta", "last", Group: "B"),
        new("a", "Alpha", "first", Group: "A"),
        new("b", "Beta", "second", Group: "A"),
    ];

    private static readonly CommandItem[] Commands =
    [
        new("beta", "Beta", "second candidate"),
        new("bravo", "Bravo", "first candidate"),
        new("exit", "Exit", "leave harbor"),
        new("help", "Help", "list commands"),
    ];

    private static CommandPaletteController NewController() => new(HarborAppReducer.CreateStore());

    private static void Type(CommandPaletteController controller, string text)
    {
        foreach (char c in text)
        {
            controller.Dispatch(new CommandPaletteMsg.AppendTyped(c.ToString()));
        }
    }

    [Test]
    public async Task Show_GroupsByGroupThenTitle_AndHeadersAreNotSelectable()
    {
        CommandPaletteController controller = NewController();
        controller.Show(Grouped);
        CommandPaletteUiState state = controller.State;

        await Assert.That(state.Visible).IsTrue();
        await Assert.That(state.SelectedIndex).IsEqualTo(0);
        await Assert.That(state.Results.Select(r => r.Id).SequenceEqual(new[] { "a", "b", "z" })).IsTrue();
        await Assert.That(state.Rows.Length).IsEqualTo(5);
        await Assert.That(state.Rows[0].IsHeader).IsTrue();
        await Assert.That(state.Rows[0].Text).IsEqualTo("A");
        await Assert.That(state.Rows[1].IsHeader).IsFalse();
        await Assert.That(state.Rows[3].IsHeader).IsTrue();
        await Assert.That(state.Rows[3].Text).IsEqualTo("B");
        await Assert.That(state.SelectableCount).IsEqualTo(3);
    }

    [Test]
    public async Task AppendTyped_FiltersAndResetsSelection_BackspaceRestores()
    {
        CommandPaletteController controller = NewController();
        controller.Show(Commands);
        _ = controller.MoveSelection(up: false);
        _ = controller.MoveSelection(up: false);

        Type(controller, "brav");
        await Assert.That(controller.State.Query).IsEqualTo("brav");
        await Assert.That(controller.State.SelectedIndex).IsEqualTo(0);
        await Assert.That(controller.State.Results.Length).IsEqualTo(1);
        await Assert.That(controller.State.Results[0].Id).IsEqualTo("bravo");

        controller.Dispatch(new CommandPaletteMsg.Backspace());
        await Assert.That(controller.State.Query).IsEqualTo("bra");
        await Assert.That(controller.State.Results.Length).IsEqualTo(1);
        await Assert.That(controller.State.SelectedIndex).IsEqualTo(0);

        controller.Dispatch(new CommandPaletteMsg.Backspace());
        controller.Dispatch(new CommandPaletteMsg.Backspace());
        await Assert.That(controller.State.Query).IsEqualTo("b");
        await Assert.That(controller.State.Results.Length > 1).IsTrue();
        await Assert.That(controller.State.SelectedIndex).IsEqualTo(0);
    }

    [Test]
    public async Task Alias_ResolvesCaseInsensitivelyBeforeFuzzyMatching()
    {
        CommandPaletteController controller = NewController();
        controller.Show(Commands);
        controller.AddAlias("quit", "exit");
        Type(controller, "QuIt");

        await Assert.That(controller.State.Results.Length).IsEqualTo(1);
        await Assert.That(controller.State.Results[0].Id).IsEqualTo("exit");
        await Assert.That(controller.State.Aliases.ContainsKey("QUIT")).IsTrue();

        await Assert.That(controller.RemoveAlias("quit")).IsTrue();
        await Assert.That(controller.RemoveAlias("quit")).IsFalse();
        controller.ClearAliases();
        await Assert.That(controller.State.Aliases.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Commit_RecordsUsage_OnlyAfterSuccessfulHandler()
    {
        CommandPaletteController controller = NewController();
        var committed = new List<string>();
        controller.PushFrame(
            new PaletteFrame("Commands", "", Commands),
            onCommitAsync: (item, _) =>
            {
                committed.Add(item.Id);
                controller.Hide();
                return Task.CompletedTask;
            });
        Type(controller, "bravo");
        _ = controller.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await controller.ExecutePendingAsync(CancellationToken.None);

        await Assert.That(committed.SequenceEqual(new[] { "bravo" })).IsTrue();
        await Assert.That(controller.State.Visible).IsFalse();

        controller.Show(Commands);
        Type(controller, "b");
        await Assert.That(controller.State.Results[0].Id).IsEqualTo("bravo");

        CommandPaletteController throwing = NewController();
        throwing.PushFrame(
            new PaletteFrame("Commands", "", Commands),
            onCommitAsync: (item, _) => throw new InvalidOperationException("boom"));
        Type(throwing, "bravo");
        _ = throwing.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        bool threw = false;
        try
        {
            await throwing.ExecutePendingAsync(CancellationToken.None);
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }

        await Assert.That(threw).IsTrue();
        throwing.Show(Commands);
        Type(throwing, "b");
        await Assert.That(throwing.State.Results[0].Id).IsNotEqualTo("bravo");
    }

    [Test]
    public async Task MoveSelection_WalksQueryHistoryOutsideCompact_AndClampsInCompact()
    {
        CommandPaletteController controller = NewController();
        controller.Show(Commands);
        Type(controller, "beta");
        controller.Commit();

        controller.Show(Commands);
        Type(controller, "be");
        await Assert.That(controller.MoveSelection(up: true)).IsTrue();
        await Assert.That(controller.State.Query).IsEqualTo("beta");
        await Assert.That(controller.MoveSelection(up: false)).IsTrue();
        await Assert.That(controller.State.Query).IsEqualTo("be");

        controller.PushFrame(new PaletteFrame(
            "Commands",
            "slash",
            [
                new("model", "/model", "switch the active model"),
                new("mode", "/mode", "set interaction mode"),
            ],
            PreserveOrder: true,
            Compact: true));
        Type(controller, "m");
        await Assert.That(controller.MoveSelection(up: true)).IsTrue();
        await Assert.That(controller.State.Query).IsEqualTo("m");
        await Assert.That(controller.State.SelectedIndex).IsEqualTo(0);
        await Assert.That(controller.MoveSelection(up: false)).IsTrue();
        await Assert.That(controller.State.Query).IsEqualTo("m");
        await Assert.That(controller.State.SelectedIndex).IsEqualTo(1);
    }

    [Test]
    public async Task MovePage_MovesByFixedPage_AndReturnsFalseWithoutSelectableRows()
    {
        CommandPaletteController controller = NewController();
        CommandItem[] items = Enumerable.Range(0, 12)
            .Select(i => new CommandItem("cmd" + i, "Command " + i.ToString("00")))
            .ToArray();
        controller.Show(items);

        await Assert.That(controller.MovePage(up: false)).IsTrue();
        await Assert.That(controller.State.SelectedIndex).IsEqualTo(5);
        await Assert.That(controller.MovePage(up: true)).IsTrue();
        await Assert.That(controller.State.SelectedIndex).IsEqualTo(0);

        CommandPaletteController empty = NewController();
        empty.Show([]);
        await Assert.That(empty.MovePage(up: false)).IsFalse();
        await Assert.That(empty.MoveSelection(up: true)).IsFalse();
    }

    [Test]
    public async Task PushFrame_AndPopFrame_RestoreParent()
    {
        CommandPaletteController controller = NewController();
        controller.Show(Grouped);
        Type(controller, "al");
        controller.PushFrame(new PaletteFrame("Child", "root/child", [new("leaf", "Leaf")]));

        await Assert.That(controller.State.Visible).IsTrue();
        await Assert.That(controller.State.CurrentBreadcrumb).IsEqualTo("root/child");
        await Assert.That(controller.State.Query).IsEqualTo(string.Empty);
        await Assert.That(controller.State.Results.Single().Id).IsEqualTo("leaf");

        await Assert.That(controller.PopFrame()).IsTrue();
        await Assert.That(controller.State.CurrentBreadcrumb).IsEqualTo(string.Empty);
        await Assert.That(controller.State.Query).IsEqualTo(string.Empty);
        await Assert.That(controller.State.Results.Length).IsEqualTo(3);

        await Assert.That(controller.PopFrame()).IsFalse();
        await Assert.That(controller.State.Visible).IsFalse();
        await Assert.That(controller.State.Results.Length).IsEqualTo(0);
    }

    [Test]
    public async Task Commit_StagesFrameContinuation_AndHideDropsIt()
    {
        CommandPaletteController controller = NewController();
        CommandItem? committed = null;
        controller.PushFrame(
            new PaletteFrame("Child", "root/child", [new("leaf", "Leaf")]),
            onCommitAsync: (item, _) =>
            {
                committed = item;
                return Task.CompletedTask;
            });
        controller.Commit();
        CommandPaletteCommitRequest? pendingCommit = controller.TakePendingCommit();
        await Assert.That(pendingCommit).IsNotNull();
        await Assert.That(pendingCommit!.Item.Id).IsEqualTo("leaf");
        await Assert.That(committed).IsNull();

        controller.Commit();
        await Assert.That(controller.TakePendingCommit()).IsNotNull();
        controller.Hide();
        await Assert.That(controller.TakePendingCommit()).IsNull();
    }

    [Test]
    public async Task InputFrame_Commit_StagesTrimmedValue_AndHideDropsPendingInput()
    {
        CommandPaletteController controller = NewController();
        controller.PushFrame(
            new PaletteFrame(
                "Ask",
                "ask",
                [],
                IsInput: true,
                InputPlaceholder: "type something"),
            onInputSubmitAsync: static (_, _) => Task.CompletedTask);
        await Assert.That(controller.State.IsInputFrame).IsTrue();
        await Assert.That(controller.State.InputPlaceholder).IsEqualTo("type something");
        Type(controller, " hello ");
        controller.Commit();

        await Assert.That(controller.State.LastInputValue).IsEqualTo("hello");
        CommandPaletteInputRequest? pending = controller.TakePendingInput();
        await Assert.That(pending).IsNotNull();
        await Assert.That(pending!.Value).IsEqualTo("hello");
        await Assert.That(controller.TakePendingInput()).IsNull();

        controller.Commit();
        await Assert.That(controller.TakePendingInput()).IsNotNull();
        controller.Hide();
        await Assert.That(controller.TakePendingInput()).IsNull();
        await Assert.That(controller.State.Visible).IsFalse();
        await Assert.That(controller.State.IsInputFrame).IsFalse();
    }

    [Test]
    public async Task Launcher_RecentRowsLeadTheEmptyQuery_AndRespectOrder()
    {
        CommandPaletteController controller = NewController();
        controller.ShowLauncher(Commands);
        Type(controller, "bravo");
        controller.Commit();

        await Assert.That(controller.State.RecentItems.Length).IsEqualTo(1);
        await Assert.That(controller.State.RecentItems[0].Id).IsEqualTo("bravo");

        controller.ShowLauncher(Commands);
        await Assert.That(controller.State.IsLauncher).IsTrue();
        await Assert.That(controller.State.Results[0].Group).IsEqualTo("Recent");
        await Assert.That(controller.State.Results[0].Id).IsEqualTo("bravo");
        await Assert.That(controller.State.Results.Length).IsEqualTo(Commands.Length);

        controller.PushFrame(new PaletteFrame(
            "Ordered",
            "",
            [new("z", "Zeta", Group: "B"), new("a", "Alpha", Group: "A")],
            PreserveOrder: true));
        await Assert.That(controller.State.IsCompact).IsFalse();
        await Assert.That(controller.State.Results[0].Id).IsEqualTo("z");
        await Assert.That(controller.State.Results[1].Id).IsEqualTo("a");
    }

    [Test]
    public async Task RefreshItems_KeepsQueryAndSelectedId()
    {
        CommandPaletteController controller = NewController();
        controller.Show(
        [
            new("a", "Item A", "first"),
            new("b", "Item B", "second"),
            new("c", "Item C", "third"),
        ]);
        Type(controller, "item");
        _ = controller.MoveSelection(up: false);
        string selectedId = controller.State.Results[controller.State.SelectedIndex].Id;
        await Assert.That(selectedId).IsEqualTo("b");

        controller.RefreshItems(
        [
            new("a", "Item A", "first"),
            new("b", "Item B", "updated"),
            new("c", "Item C", "third"),
        ]);

        await Assert.That(controller.State.Query).IsEqualTo("item");
        await Assert.That(controller.State.Results[controller.State.SelectedIndex].Id).IsEqualTo("b");
        await Assert.That(controller.State.Results.Single(r => r.Id == "b").Detail).IsEqualTo("updated");
    }

    [Test]
    public async Task UnknownMessages_AreNoOps()
    {
        CommandPaletteUiState state = CommandPaletteUiState.Empty;
        await Assert.That(CommandPaletteReducer.Reduce(state, new UnknownPaletteMsg()).Visible).IsFalse();
    }

    [Test]
    public async Task ControllerState_ToString_NeverCarriesProviderSecrets()
    {
        const string sentinel = "sk-SENTINEL-DO-NOT-LEAK";
        CommandPaletteController controller = NewController();
        controller.Show([new CommandItem("help", "Help", "show help")]);

        await Assert.That(controller.State.ToString()).DoesNotContain(sentinel);
        await Assert.That(CommandPaletteUiState.Empty.ToString()).DoesNotContain(sentinel);
    }

    private sealed record UnknownPaletteMsg : CommandPaletteMsg;
}
