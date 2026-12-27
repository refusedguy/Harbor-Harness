using System.Text;
using Harbor.Tui.CellForge.Generic.Widgets;
using Harbor.Tui.CellForge.Widgets;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
///     Command palette model tests: frame stack, filtering and ranking, alias
///     resolution, history navigation, pending continuations and launcher
///     recent ordering, all independent of painting and key dispatch.
/// </summary>
public class CommandPaletteModelTests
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

    private static void Type(CommandPaletteModel model, string text)
    {
        foreach (char c in text)
        {
            model.AppendTyped(new Rune(c));
        }
    }

    [Test]
    public async Task Show_GroupsByGroupThenTitle_AndHeadersAreNotSelectable()
    {
        var model = new CommandPaletteModel();
        model.Show(Grouped);

        await Assert.That(model.Visible).IsTrue();
        await Assert.That(model.SelectedIndex).IsEqualTo(0);
        await Assert.That(model.Results.Select(r => r.Id).SequenceEqual(new[] { "a", "b", "z" })).IsTrue();
        await Assert.That(model.Rows.Count).IsEqualTo(5);
        await Assert.That(model.Rows[0].IsHeader).IsTrue();
        await Assert.That(model.Rows[0].Text).IsEqualTo("A");
        await Assert.That(model.Rows[1].IsHeader).IsFalse();
        await Assert.That(model.Rows[3].IsHeader).IsTrue();
        await Assert.That(model.Rows[3].Text).IsEqualTo("B");
        await Assert.That(model.SelectableCount).IsEqualTo(3);
    }

    [Test]
    public async Task AppendTyped_FiltersAndResetsSelection_BackspaceRestores()
    {
        var model = new CommandPaletteModel();
        model.Show(Commands);
        model.MoveSelection(up: false);
        model.MoveSelection(up: false);

        Type(model, "brav");
        await Assert.That(model.Query).IsEqualTo("brav");
        await Assert.That(model.SelectedIndex).IsEqualTo(0);
        await Assert.That(model.Results.Count).IsEqualTo(1);
        await Assert.That(model.Results[0].Id).IsEqualTo("bravo");

        model.Backspace();
        await Assert.That(model.Query).IsEqualTo("bra");
        await Assert.That(model.Results.Count).IsEqualTo(1);
        await Assert.That(model.SelectedIndex).IsEqualTo(0);

        model.Backspace();
        model.Backspace();
        await Assert.That(model.Query).IsEqualTo("b");
        await Assert.That(model.Results.Count > 1).IsTrue();
        await Assert.That(model.SelectedIndex).IsEqualTo(0);
    }

    [Test]
    public async Task Alias_ResolvesCaseInsensitivelyBeforeFuzzyMatching()
    {
        var model = new CommandPaletteModel();
        model.Show(Commands);
        model.AddAlias("quit", "exit");
        Type(model, "QuIt");

        await Assert.That(model.Results.Count).IsEqualTo(1);
        await Assert.That(model.Results[0].Id).IsEqualTo("exit");
        await Assert.That(model.Aliases.ContainsKey("QUIT")).IsTrue();

        await Assert.That(model.RemoveAlias("quit")).IsTrue();
        await Assert.That(model.RemoveAlias("quit")).IsFalse();
        model.ClearAliases();
        await Assert.That(model.Aliases.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Commit_RecordsUsage_OnlyAfterSuccessfulHandler()
    {
        var model = new CommandPaletteModel();
        var committed = new List<string>();
        model.OnCommit = item => committed.Add(item.Id);
        model.Show(Commands);
        Type(model, "bravo");
        model.Commit();

        await Assert.That(committed.SequenceEqual(new[] { "bravo" })).IsTrue();
        await Assert.That(model.Visible).IsFalse();

        model.Show(Commands);
        Type(model, "b");
        await Assert.That(model.Results[0].Id).IsEqualTo("bravo");

        var throwing = new CommandPaletteModel();
        throwing.OnCommit = _ => throw new InvalidOperationException("boom");
        throwing.Show(Commands);
        Type(throwing, "bravo");
        try
        {
            throwing.Commit();
        }
        catch (InvalidOperationException)
        {
            // The host handler threw; the model must not record the usage.
        }

        throwing.OnCommit = null;
        throwing.Show(Commands);
        Type(throwing, "b");
        await Assert.That(throwing.Results[0].Id).IsNotEqualTo("bravo");
    }

    [Test]
    public async Task MoveSelection_WalksQueryHistoryOutsideCompact_AndClampsInCompact()
    {
        var model = new CommandPaletteModel();
        model.OnCommit = static _ => { };
        model.Show(Commands);
        Type(model, "beta");
        model.Commit();

        model.Show(Commands);
        Type(model, "be");
        await Assert.That(model.MoveSelection(up: true)).IsTrue();
        await Assert.That(model.Query).IsEqualTo("beta");
        await Assert.That(model.MoveSelection(up: false)).IsTrue();
        await Assert.That(model.Query).IsEqualTo("be");

        model.PushFrame(new PaletteFrame(
            "Commands", "slash",
            [
                new("model", "/model", "switch the active model"),
                new("mode", "/mode", "set interaction mode"),
            ],
            PreserveOrder: true,
            Compact: true));
        Type(model, "m");
        await Assert.That(model.MoveSelection(up: true)).IsTrue();
        await Assert.That(model.Query).IsEqualTo("m");
        await Assert.That(model.SelectedIndex).IsEqualTo(0);
        await Assert.That(model.MoveSelection(up: false)).IsTrue();
        await Assert.That(model.Query).IsEqualTo("m");
        await Assert.That(model.SelectedIndex).IsEqualTo(1);
    }

    [Test]
    public async Task MovePage_MovesByFixedPage_AndReturnsFalseWithoutSelectableRows()
    {
        var model = new CommandPaletteModel();
        var items = Enumerable.Range(0, 12)
            .Select(i => new CommandItem("cmd" + i, "Command " + i.ToString("00")))
            .ToArray();
        model.Show(items);

        await Assert.That(model.MovePage(up: false)).IsTrue();
        await Assert.That(model.SelectedIndex).IsEqualTo(5);
        await Assert.That(model.MovePage(up: true)).IsTrue();
        await Assert.That(model.SelectedIndex).IsEqualTo(0);

        var empty = new CommandPaletteModel();
        empty.Show([]);
        await Assert.That(empty.MovePage(up: false)).IsFalse();
        await Assert.That(empty.MoveSelection(up: true)).IsFalse();
    }

    [Test]
    public async Task PushFrame_AndPopFrame_RestoreParentAndRaiseFramePopped()
    {
        var model = new CommandPaletteModel();
        int popped = 0;
        model.FramePopped += (_, _) => popped++;
        model.Show(Grouped);
        Type(model, "al");
        model.PushFrame(new PaletteFrame("Child", "root/child", [new("leaf", "Leaf")]));

        await Assert.That(model.Visible).IsTrue();
        await Assert.That(model.CurrentBreadcrumb).IsEqualTo("root/child");
        await Assert.That(model.Query).IsEqualTo(string.Empty);
        await Assert.That(model.Results.Single().Id).IsEqualTo("leaf");

        await Assert.That(model.PopFrame()).IsTrue();
        await Assert.That(popped).IsEqualTo(1);
        await Assert.That(model.CurrentBreadcrumb).IsEqualTo(string.Empty);
        await Assert.That(model.Query).IsEqualTo(string.Empty);
        await Assert.That(model.Results.Count).IsEqualTo(3);

        await Assert.That(model.PopFrame()).IsFalse();
        await Assert.That(model.Visible).IsFalse();
        await Assert.That(model.Results.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Commit_StagesFrameCarriedAsyncContinuations_AndHideDropsThem()
    {
        var model = new CommandPaletteModel();
        CommandItem? committed = null;
        model.PushFrame(new PaletteFrame(
            "Child", "root/child", [new("leaf", "Leaf")],
            OnCommitAsync: (item, _) =>
            {
                committed = item;
                return Task.CompletedTask;
            }));
        model.Commit();
        var pendingCommit = model.TakePendingCommit();
        await Assert.That(pendingCommit).IsNotNull();
        await Assert.That(pendingCommit!.Value.Item.Id).IsEqualTo("leaf");
        await Assert.That(committed).IsNull();

        model.Commit();
        await Assert.That(model.TakePendingCommit()).IsNotNull();
        model.Hide();
        await Assert.That(model.TakePendingCommit()).IsNull();
    }

    [Test]
    public async Task InputFrame_Commit_StagesTrimmedValue_AndHideDropsPendingInput()
    {
        var model = new CommandPaletteModel();
        model.PushFrame(new PaletteFrame(
            "Ask", "ask", [],
            IsInput: true,
            InputPlaceholder: "type something",
            OnInputSubmitAsync: static (_, _) => Task.CompletedTask));
        await Assert.That(model.IsInputFrame).IsTrue();
        await Assert.That(model.InputPlaceholder).IsEqualTo("type something");
        Type(model, " hello ");
        model.Commit();

        await Assert.That(model.LastInputValue).IsEqualTo("hello");
        var pending = model.TakePendingInput();
        await Assert.That(pending).IsNotNull();
        await Assert.That(pending!.Value.Value).IsEqualTo("hello");
        await Assert.That(model.TakePendingInput()).IsNull();

        model.Commit();
        await Assert.That(model.TakePendingInput()).IsNotNull();
        model.Hide();
        await Assert.That(model.TakePendingInput()).IsNull();
        await Assert.That(model.Visible).IsFalse();
        await Assert.That(model.IsInputFrame).IsFalse();
    }

    [Test]
    public async Task Launcher_RecentRowsLeadTheEmptyQuery_AndRespectOrder()
    {
        var model = new CommandPaletteModel();
        model.OnCommit = static _ => { };
        model.ShowLauncher(Commands);
        Type(model, "bravo");
        model.Commit();

        await Assert.That(model.RecentItems.Count).IsEqualTo(1);
        await Assert.That(model.RecentItems[0].Id).IsEqualTo("bravo");

        model.ShowLauncher(Commands);
        await Assert.That(model.IsLauncher).IsTrue();
        await Assert.That(model.Results[0].Group).IsEqualTo("Recent");
        await Assert.That(model.Results[0].Id).IsEqualTo("bravo");
        await Assert.That(model.Results.Count).IsEqualTo(Commands.Length);

        model.PushFrame(new PaletteFrame(
            "Ordered", "", [new("z", "Zeta", Group: "B"), new("a", "Alpha", Group: "A")],
            PreserveOrder: true));
        await Assert.That(model.IsCompact).IsFalse();
        await Assert.That(model.Results[0].Id).IsEqualTo("z");
        await Assert.That(model.Results[1].Id).IsEqualTo("a");
    }

    [Test]
    public async Task RefreshItems_KeepsQueryAndSelectedId()
    {
        var model = new CommandPaletteModel();
        model.Show(
        [
            new("a", "Item A", "first"),
            new("b", "Item B", "second"),
            new("c", "Item C", "third"),
        ]);
        Type(model, "item");
        model.MoveSelection(up: false);
        string selectedId = model.Results[model.SelectedIndex].Id;
        await Assert.That(selectedId).IsEqualTo("b");

        model.RefreshItems(
        [
            new("a", "Item A", "first"),
            new("b", "Item B", "updated"),
            new("c", "Item C", "third"),
        ]);

        await Assert.That(model.Query).IsEqualTo("item");
        await Assert.That(model.Results[model.SelectedIndex].Id).IsEqualTo("b");
        await Assert.That(model.Results.Single(r => r.Id == "b").Detail).IsEqualTo("updated");
    }

    [Test]
    public async Task ResolveWindow_UsesCompatibleExternalNavState_ElseLegacySelection()
    {
        var model = new CommandPaletteModel();
        model.Show(Commands);
        model.MoveSelection(up: false);
        model.MoveSelection(up: false);

        CommandPaletteWindow legacy = model.ResolveWindow(4, null);
        await Assert.That(legacy.UseExternal).IsFalse();
        await Assert.That(legacy.SelectedVisualRow).IsEqualTo(2);

        var external = new GenericNavState();
        external.SetContent(Commands.Length);
        external.MoveTo(3);
        CommandPaletteWindow fromExternal = model.ResolveWindow(4, external);
        await Assert.That(fromExternal.UseExternal).IsTrue();
        await Assert.That(fromExternal.SelectedVisualRow).IsEqualTo(3);

        var mismatched = new GenericNavState();
        mismatched.SetContent(99);
        mismatched.MoveTo(50);
        CommandPaletteWindow fallback = model.ResolveWindow(4, mismatched);
        await Assert.That(fallback.UseExternal).IsFalse();
        await Assert.That(fallback.SelectedVisualRow).IsEqualTo(2);
    }
}
