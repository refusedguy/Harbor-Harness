using System.Collections;
using System.Collections.Immutable;
using Harbor.Abstractions.Models;
using Harbor.TestKit;
using Harbor.Ui.App.Projection;
using Harbor.Ui.App.ViewModels;

using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
namespace Harbor.Ui.Framework.Tests;

/// <summary>
///     Windowed/lazy transcript access and prepend-only history growth: panels
///     read a bounded slice without scanning the whole transcript, and an older
///     page prepends lines without resetting scroll or chrome.
/// </summary>
public class PagedHistoryUiTests
{
    private static ChatLine Tool(string text, string id) => new(ChatRole.Tool, text, id);

    private static ChatLine ToolResult(string text, string id) => new(ChatRole.ToolResult, text, id);

    [Test]
    public async Task PanelExtractors_WindowedReads_NeverTouchLinesOutsideTheWindow()
    {
        var lines = new List<ChatLine>
        {
            Tool("→ todo  {\"action\":\"list\"}", "head-tool"),
            ToolResult("✓   [ ] head task", "head-tool"),
        };
        for (int i = 0; i < 8; i++)
        {
            lines.Add(new ChatLine(ChatRole.User, $"filler {i}"));
        }

        lines.Add(Tool("→ edit  {\"path\":\"tail.cs\"}", "tail-tool"));
        lines.Add(ToolResult("✓   [x] tail task\n@@ -1 +1 @@\n-a\n+b", "tail-tool"));
        var guarded = new GuardedLines(lines, allowedStart: 10, allowedEnd: 12);

        IReadOnlyList<TodoItem> todos = PanelExtractors.ExtractTodos(guarded, startIndex: 10, count: 2);
        await Assert.That(todos.Count).IsEqualTo(1);
        await Assert.That(todos[0].Content).IsEqualTo("tail task");

        IReadOnlyList<PanelFileChange> changes =
            PanelExtractors.ExtractRecentChanges(guarded, startIndex: 10, count: 2, maxCount: 8);
        await Assert.That(changes.Count).IsEqualTo(1);
        await Assert.That(changes[0].FilePath).IsEqualTo("tail.cs");
    }

    [Test]
    public async Task PrependLines_PutsOlderLinesAhead_AndKeepsScrollState()
    {
        var state = new HarborUiState
        {
            Ui = TerminalUiState.Empty with { ScrollOffset = 12 },
            Chat = ChatDomainState.Empty with
            {
                Lines = ImmutableArray.Create(new ChatLine(ChatRole.User, "newer")),
            },
        };
        ReduceResult<HarborUiState, HarborEffect> result = HarborChatReducer.Update(
            state,
            new HarborAppMsg.PrependLines(ImmutableArray.Create(
                new ChatLine(ChatRole.User, "older"),
                new ChatLine(ChatRole.Assistant, "middle"))));

        await Assert.That(result.State.Chat.Lines.Select(l => l.Text).ToArray())
            .IsEquivalentTo(new[] { "older", "middle", "newer" });
        await Assert.That(result.State.Ui.ScrollOffset).IsEqualTo(12);
        await Assert.That(result.State.Chat.Status).IsEqualTo(state.Chat.Status);
    }

    [Test]
    public async Task DiffViewModelBase_CachesTheDedicatedDiffScan_AcrossUnrelatedStateChanges()
    {
        var lines = ImmutableArray.CreateBuilder<ChatLine>();
        for (int i = 0; i < 200; i++)
        {
            lines.Add(new ChatLine(ChatRole.User, $"filler {i}"));
        }

        const string unified = "--- a/src/app.cs\n+++ b/src/app.cs\n@@ -1 +1 @@\n-a\n+b";
        lines.Add(new ChatLine(ChatRole.ToolResult, unified, "tc1"));
        var state = new HarborUiState
        {
            Chat = ChatDomainState.Empty with { Lines = lines.ToImmutable() },
        };

        var vm = new DiffViewModelTestStub();
        vm.TriggerStoreChanged(state);
        await Assert.That(vm.FilePath).IsEqualTo("src/app.cs");
        await Assert.That(vm.ModifiedText).Contains("src/app.cs");

        string first = vm.ModifiedText;
        vm.TriggerStoreChanged(state);
        await Assert.That(vm.ModifiedText).IsEqualTo(first);
    }

    private sealed class GuardedLines : IReadOnlyList<ChatLine>
    {
        private readonly IReadOnlyList<ChatLine> _inner;
        private readonly int _allowedStart;
        private readonly int _allowedEnd;

        internal GuardedLines(IReadOnlyList<ChatLine> inner, int allowedStart, int allowedEnd)
        {
            _inner = inner;
            _allowedStart = allowedStart;
            _allowedEnd = allowedEnd;
        }

        public int Count => _inner.Count;

        public ChatLine this[int index]
        {
            get
            {
                if (index < _allowedStart || index >= _allowedEnd)
                {
                    throw new InvalidOperationException(
                        $"Line {index} is outside the allowed window [{_allowedStart}, {_allowedEnd}).");
                }

                return _inner[index];
            }
        }

        public IEnumerator<ChatLine> GetEnumerator() => _inner.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
