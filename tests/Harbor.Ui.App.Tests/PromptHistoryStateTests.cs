using Harbor.Ui.App.Composer;

namespace Harbor.Ui.App.Tests;

/// <summary>ADR-088 S7: pure prompt-history rail (moved from CellForge).</summary>
public class PromptHistoryStateTests
{
    [Test]
    public async Task Push_Trims_DropsEmpty_AndCollapsesConsecutiveDupes()
    {
        PromptHistoryState h = PromptHistoryState.Empty;
        h = h.Push("   ");
        h = h.Push("run tests");
        h = h.Push("run tests");
        h = h.Push("\nbuild solution\n");

        await Assert.That(h.Count).IsEqualTo(2);
        await Assert.That(h.Entries[0]).IsEqualTo("run tests");
        await Assert.That(h.Entries[1]).IsEqualTo("build solution");
    }

    [Test]
    public async Task Recall_BackAndForth_PreservesDraft()
    {
        PromptHistoryState h = PromptHistoryState.Empty.Push("first").Push("second");

        // Up from draft «wip» → newest, then oldest.
        await Assert.That(h.TryRecallPrevious("wip", out PromptHistoryState next1, out var e1)).IsTrue();
        h = next1;
        await Assert.That(e1).IsEqualTo("second");
        await Assert.That(h.TryRecallPrevious(string.Empty, out PromptHistoryState next2, out var e2)).IsTrue();
        h = next2;
        await Assert.That(e2).IsEqualTo("first");
        // Oldest boundary.
        await Assert.That(h.TryRecallPrevious(string.Empty, out _, out _)).IsFalse();

        // Down walks back forward and finally restores the draft.
        await Assert.That(h.TryRecallNext(out PromptHistoryState next3, out var e3)).IsTrue();
        h = next3;
        await Assert.That(e3).IsEqualTo("second");
        await Assert.That(h.TryRecallNext(out PromptHistoryState next4, out var e4)).IsTrue();
        h = next4;
        await Assert.That(e4).IsEqualTo("wip");
        // Walk ended — further Down is plain caret movement.
        await Assert.That(h.TryRecallNext(out _, out _)).IsFalse();
    }

    [Test]
    public async Task EmptyHistory_Recall_IsNoOp()
    {
        PromptHistoryState h = PromptHistoryState.Empty;
        await Assert.That(h.TryRecallPrevious("draft", out _, out _)).IsFalse();
        await Assert.That(h.TryRecallNext(out _, out _)).IsFalse();
    }

    [Test]
    public async Task Capacity_EvictsOldest()
    {
        PromptHistoryState h = new PromptHistoryState(capacity: 3);
        h = h.Push("a").Push("b").Push("c").Push("d");

        await Assert.That(h.Count).IsEqualTo(3);
        await Assert.That(h.TryRecallPrevious("latest draft", out PromptHistoryState next1, out var newest)).IsTrue();
        h = next1;
        await Assert.That(newest).IsEqualTo("d");
        await Assert.That(h.TryRecallPrevious(string.Empty, out PromptHistoryState next2, out var mid)).IsTrue();
        h = next2;
        await Assert.That(mid).IsEqualTo("c");
        // Forward again: newest entry again, then the captured draft.
        await Assert.That(h.TryRecallNext(out PromptHistoryState next3, out var newestAgain)).IsTrue();
        h = next3;
        await Assert.That(newestAgain).IsEqualTo("d");
        await Assert.That(h.TryRecallNext(out PromptHistoryState next4, out var draft)).IsTrue();
        h = next4;
        await Assert.That(draft).IsEqualTo("latest draft");
    }

    [Test]
    public async Task Reset_AbandonsWalk_KeepsDraftFuturePushes()
    {
        PromptHistoryState h = PromptHistoryState.Empty.Push("one");

        _ = h.TryRecallPrevious("draft", out h, out _);
        h = h.Reset();

        await Assert.That(h.TryRecallNext(out _, out _)).IsFalse();
        h = h.Push("two");
        await Assert.That(h.TryRecallPrevious(string.Empty, out _, out var entry)).IsTrue();
        await Assert.That(entry).IsEqualTo("two");
    }

    [Test]
    public async Task DefaultCapacity_Is50()
    {
#pragma warning disable TUnitAssertions0005 // the default-capacity constant is the subject
        await Assert.That(PromptHistoryState.DefaultCapacity).IsEqualTo(50);
#pragma warning restore TUnitAssertions0005
        PromptHistoryState h = PromptHistoryState.Empty;
        for (int i = 0; i < 55; i++)
        {
            h = h.Push($"item-{i:00}");
        }

        await Assert.That(h.Count).IsEqualTo(50);
        await Assert.That(h.Entries[0]).IsEqualTo("item-05");
        await Assert.That(h.Entries[^1]).IsEqualTo("item-54");
    }

    [Test]
    public async Task FromOldestFirst_TrimsAndDropsConsecutiveDupes()
    {
        PromptHistoryState h = PromptHistoryState.FromOldestFirst([" one ", "", "one", "two"]);

        await Assert.That(h.Count).IsEqualTo(2);
        await Assert.That(h.Entries[0]).IsEqualTo("one");
        await Assert.That(h.Entries[1]).IsEqualTo("two");
    }
}
