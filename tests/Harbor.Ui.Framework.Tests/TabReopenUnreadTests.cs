using System.Collections.Immutable;
using Harbor.Abstractions.Models.Identifiers;
using TUnit.Assertions;

using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
namespace Harbor.Ui.Framework.Tests;

/// <summary>
///     #1173 (opencode steal, epic #1155): the tab reopen stack and the
///     two-colour unread model. Pure reducer transitions — every expectation
///     is about <see cref="HarborChatReducer.Update" /> and the
///     <see cref="HarborEffect" /> it asks the host to run.
/// </summary>
public class TabReopenUnreadTests
{
    // ── reopen stack ─────────────────────────────────────────────────────

    [Test]
    public async Task CloseTab_PushesDescriptor_WithItsPosition()
    {
        var state = WithTabs(Tab("s1"), Tab("s2"), Tab("s3"));

        var result = HarborChatReducer.Update(state, new HarborAppMsg.CloseTab(Id("s2")));

        var stack = result.State.Chat.TabStrip.ClosedStack;
        await Assert.That(stack.Length).IsEqualTo(1);
        await Assert.That(stack[0].SessionId.Value).IsEqualTo("s2");
        await Assert.That(stack[0].Index).IsEqualTo(1);
        await Assert.That(stack[0].Tab.Title).IsEqualTo("t");
    }

    [Test]
    public async Task ReopenTab_RestoresAtOriginalPosition_AndActivates()
    {
        var state = WithTabs(Tab("s1"), Tab("s2"), Tab("s3"));
        state = HarborChatReducer.Update(state, new HarborAppMsg.CloseTab(Id("s2"))).State;

        var result = HarborChatReducer.Update(state, new HarborAppMsg.ReopenTab());

        await Assert.That(Ids(result.State)).IsEqualTo("s1,s2,s3");
        await Assert.That(ActiveId(result.State)).IsEqualTo("s2");
        await Assert.That(ActivatedSession(result.Effect)).IsEqualTo("s2");
        await Assert.That(result.State.Chat.TabStrip.ClosedStack.Length).IsEqualTo(0);
    }

    [Test]
    public async Task ReopenTab_EmptyStack_IsNoOp()
    {
        var state = WithTabs(Tab("s1"));

        var result = HarborChatReducer.Update(state, new HarborAppMsg.ReopenTab());

        await Assert.That(result.State).IsSameReferenceAs(state);
        await Assert.That(result.Effect).IsTypeOf<HarborEffect.None>();
    }

    [Test]
    public async Task ReopenTab_ClampsIndex_WhenStripShrank()
    {
        // s3 was closed from a 3-tab strip; the strip now holds one tab, so
        // the recorded index (2) cannot apply — it restores at the end.
        var state = WithTabs(Tab("s1"), Tab("s2"), Tab("s3"));
        state = HarborChatReducer.Update(state, new HarborAppMsg.CloseTab(Id("s3"))).State;
        state = HarborChatReducer.Update(state, new HarborAppMsg.CloseTab(Id("s2"))).State;

        var result = HarborChatReducer.Update(state, new HarborAppMsg.ReopenTab());

        await Assert.That(Ids(result.State)).IsEqualTo("s1,s2");
        await Assert.That(ActiveId(result.State)).IsEqualTo("s2");
    }

    [Test]
    public async Task ReopenTab_SkipsAlreadyOpenSessions_AndPrunesThem()
    {
        // A stale stack entry (session open again via hydration, which swaps
        // tabs without touching the stack) is consumed, not restored.
        var state = WithTabs(Tab("s1"), Tab("s2"));
        state = HarborChatReducer.Update(state, new HarborAppMsg.CloseTab(Id("s1"))).State;
        state = HarborChatReducer.Update(state, new HarborAppMsg.CloseTab(Id("s2"))).State;
        state = HarborChatReducer.Update(
            state,
            new HarborAppMsg.HydrateTabStrip(
                new TabStripSnapshot(["s2"], "s2"),
                [Tab("s2")])).State;

        var result = HarborChatReducer.Update(state, new HarborAppMsg.ReopenTab());

        await Assert.That(Ids(result.State)).IsEqualTo("s1,s2");
        await Assert.That(ActiveId(result.State)).IsEqualTo("s1");
        await Assert.That(ActivatedSession(result.Effect)).IsEqualTo("s1");
        await Assert.That(result.State.Chat.TabStrip.ClosedStack.Length).IsEqualTo(0);
    }

    [Test]
    public async Task ClosedStack_KeepsOnlyTheLast25()
    {
        var state = new HarborUiState();
        for (int i = 0; i < 30; i++)
            state = HarborChatReducer.Update(state, new HarborAppMsg.OpenTab(Tab($"s{i}"))).State;
        for (int i = 0; i < 30; i++)
            state = HarborChatReducer.Update(state, new HarborAppMsg.CloseTab(Id($"s{i}"))).State;

        var stack = state.Chat.TabStrip.ClosedStack;
        await Assert.That(stack.Length).IsEqualTo(TabStripState.ReopenLimit);
        await Assert.That(stack[0].SessionId.Value).IsEqualTo("s5");

        for (int i = 0; i < TabStripState.ReopenLimit; i++)
            state = HarborChatReducer.Update(state, new HarborAppMsg.ReopenTab()).State;

        await Assert.That(state.Chat.TabStrip.ClosedStack.Length).IsEqualTo(0);
        await Assert.That(state.Chat.TabStrip.Tabs.Length).IsEqualTo(25);
        await Assert.That(state.Chat.TabStrip.Contains(Id("s0"))).IsFalse();
    }

    [Test]
    public async Task BulkCloses_PushEveryClosedTab()
    {
        var state = WithActiveTab("s1", Tab("s1"), Tab("s2"), Tab("s3"), Tab("s4"));

        var result = HarborChatReducer.Update(state, new HarborAppMsg.CloseTabsToRight(Id("s1")));

        var stack = result.State.Chat.TabStrip.ClosedStack;
        await Assert.That(stack.Length).IsEqualTo(3);
        await Assert.That(Ids(result.State)).IsEqualTo("s1");

        var reopened = HarborChatReducer.Update(result.State, new HarborAppMsg.ReopenTab());
        await Assert.That(Ids(reopened.State)).IsEqualTo("s1,s4");
    }

    [Test]
    public async Task OpenTab_PrunesTheSessionsReopenEntry()
    {
        var state = WithTabs(Tab("s1"), Tab("s2"));
        state = HarborChatReducer.Update(state, new HarborAppMsg.CloseTab(Id("s1"))).State;
        await Assert.That(state.Chat.TabStrip.ClosedStack.Length).IsEqualTo(1);

        var result = HarborChatReducer.Update(state, new HarborAppMsg.OpenTab(Tab("s1")));

        await Assert.That(result.State.Chat.TabStrip.ClosedStack.Length).IsEqualTo(0);
        await Assert.That(Ids(result.State)).IsEqualTo("s2,s1");
    }

    [Test]
    public async Task PushClosed_ReplacesSameSessionEntry_AndCapsTheTail()
    {
        var stack = ImmutableArray<ClosedTab>.Empty;
        stack = HarborChatReducer.PushClosed(stack, Tab("s1"), 0);
        stack = HarborChatReducer.PushClosed(stack, Tab("s2"), 1);
        stack = HarborChatReducer.PushClosed(stack, Tab("s1", "new"), 5);

        await Assert.That(stack.Length).IsEqualTo(2);
        await Assert.That(stack[1].SessionId.Value).IsEqualTo("s1");
        await Assert.That(stack[1].Tab.Title).IsEqualTo("new");
        await Assert.That(stack[1].Index).IsEqualTo(5);
    }

    // ── unread signals ───────────────────────────────────────────────────

    [Test]
    public async Task UnreadKind_MapsFlags_ToNoneActivityError()
    {
        await Assert.That(new SessionTab(Id("a")).Unread).IsEqualTo(TabUnread.None);
        await Assert.That(Tab("b", dirty: true).Unread).IsEqualTo(TabUnread.Activity);
        await Assert.That(new SessionTab(Id("c"), HasError: true).Unread).IsEqualTo(TabUnread.Error);
        await Assert.That(new SessionTab(Id("d"), "t", "/w", "idle", true, false, true).Unread).IsEqualTo(TabUnread.Error);
    }

    [Test]
    public async Task MarkTabUnread_SetsActivity_ThenUpgradesToError()
    {
        var state = WithTabs(Tab("s1"), Tab("s2"));

        var activity = HarborChatReducer.MarkTabUnread(state, Id("s1"), isError: false);
        await Assert.That(activity.Chat.TabStrip.Find(Id("s1"))!.Unread).IsEqualTo(TabUnread.Activity);

        var error = HarborChatReducer.MarkTabUnread(activity, Id("s1"), isError: true);
        await Assert.That(error.Chat.TabStrip.Find(Id("s1"))!.Unread).IsEqualTo(TabUnread.Error);

        // An error subsumes activity: re-marking activity over an error is a no-op.
        var again = HarborChatReducer.MarkTabUnread(error, Id("s1"), isError: false);
        await Assert.That(again).IsSameReferenceAs(error);
    }

    [Test]
    public async Task MarkTabUnread_OnActiveOrUnknownTab_IsNoOp()
    {
        var state = WithTabs(Tab("s1"), Tab("s2"));

        var active = HarborChatReducer.MarkTabUnread(state, Id("s2"), isError: true);
        var unknown = HarborChatReducer.MarkTabUnread(state, Id("nope"), isError: false);

        await Assert.That(active).IsSameReferenceAs(state);
        await Assert.That(unknown).IsSameReferenceAs(state);
    }

    [Test]
    public async Task ActivateTab_ClearsUnread_AndKeepsOrder()
    {
        var state = WithTabs(Tab("s1"), Tab("s2"));
        state = HarborChatReducer.MarkTabUnread(state, Id("s1"), isError: true);

        var result = HarborChatReducer.Update(state, new HarborAppMsg.ActivateTab(Id("s1")));

        await Assert.That(Ids(result.State)).IsEqualTo("s1,s2");
        await Assert.That(result.State.Chat.TabStrip.Find(Id("s1"))!.HasUnread).IsFalse();
        await Assert.That(ActivatedSession(result.Effect)).IsEqualTo("s1");
    }

    [Test]
    public async Task ActivateTab_AlreadyActiveUnread_ClearsWithoutSwitchEffect()
    {
        // A freshly opened dirty tab is focused AND unread; acknowledging it
        // switches nothing, so the host gets no activate effect.
        var state = HarborChatReducer.Update(new HarborUiState(), new HarborAppMsg.OpenTab(Tab("s1", dirty: true))).State;

        var result = HarborChatReducer.Update(state, new HarborAppMsg.ActivateTab(Id("s1")));

        await Assert.That(result.State.Chat.TabStrip.Find(Id("s1"))!.HasUnread).IsFalse();
        await Assert.That(result.Effect).IsTypeOf<HarborEffect.None>();
    }

    [Test]
    public async Task MarkTabRead_ClearsWithoutFocusing()
    {
        var state = WithTabs(Tab("s1"), Tab("s2"));
        state = HarborChatReducer.MarkTabUnread(state, Id("s1"), isError: false);

        var read = HarborChatReducer.MarkTabRead(state, Id("s1"));

        await Assert.That(read.Chat.TabStrip.Find(Id("s1"))!.HasUnread).IsFalse();
        await Assert.That(ActiveId(read)).IsEqualTo("s2");

        var clean = HarborChatReducer.MarkTabRead(read, Id("s1"));
        var unknown = HarborChatReducer.MarkTabRead(read, Id("nope"));
        await Assert.That(clean).IsSameReferenceAs(read);
        await Assert.That(unknown).IsSameReferenceAs(read);
    }

    // ── unread navigation ────────────────────────────────────────────────

    [Test]
    public async Task CycleUnreadTab_SkipsReadTabs_AndWraps()
    {
        var state = WithActiveTab("s1", Tab("s1"), Tab("s2"), Tab("s3"), Tab("s4"));
        state = HarborChatReducer.MarkTabUnread(state, Id("s2"), isError: false);
        state = HarborChatReducer.MarkTabUnread(state, Id("s4"), isError: true);

        var next = HarborChatReducer.Update(state, new HarborAppMsg.CycleNextUnreadTab());
        await Assert.That(ActiveId(next.State)).IsEqualTo("s2");
        await Assert.That(ActivatedSession(next.Effect)).IsEqualTo("s2");

        // s2 was acknowledged by the jump; the next unread forward is s4.
        var wrapped = HarborChatReducer.Update(next.State, new HarborAppMsg.CycleNextUnreadTab());
        await Assert.That(ActiveId(wrapped.State)).IsEqualTo("s4");

        // Both jumps acknowledged their targets, so re-mark s2: backward nav
        // needs a live unread to find (viewing is reading).
        var resurrected = HarborChatReducer.MarkTabUnread(wrapped.State, Id("s2"), isError: false);
        var back = HarborChatReducer.Update(resurrected, new HarborAppMsg.CyclePreviousUnreadTab());
        await Assert.That(ActiveId(back.State)).IsEqualTo("s2");
    }

    [Test]
    public async Task CycleUnreadTab_WithNoOtherUnread_IsNoOp()
    {
        var state = WithActiveTab("s1", Tab("s1"), Tab("s2"));

        var next = HarborChatReducer.Update(state, new HarborAppMsg.CycleNextUnreadTab());
        var previous = HarborChatReducer.Update(state, new HarborAppMsg.CyclePreviousUnreadTab());

        await Assert.That(next.State).IsSameReferenceAs(state);
        await Assert.That(next.Effect).IsTypeOf<HarborEffect.None>();
        await Assert.That(previous.State).IsSameReferenceAs(state);
        await Assert.That(previous.Effect).IsTypeOf<HarborEffect.None>();
    }

    [Test]
    public async Task CycleUnreadTab_OnlyActiveUnread_DoesNotAcknowledge()
    {
        // The active tab itself is never the answer: pressing next-unread
        // while looking at the only unread tab must not clear its marker.
        var state = HarborChatReducer.Update(new HarborUiState(), new HarborAppMsg.OpenTab(Tab("s1"))).State;
        state = HarborChatReducer.Update(state, new HarborAppMsg.OpenTab(Tab("s2", dirty: true))).State;

        var result = HarborChatReducer.Update(state, new HarborAppMsg.CycleNextUnreadTab());

        await Assert.That(result.State).IsSameReferenceAs(state);
        await Assert.That(result.Effect).IsTypeOf<HarborEffect.None>();
        await Assert.That(state.Chat.TabStrip.Find(Id("s2"))!.HasUnread).IsTrue();
    }

    // ── quick slots ──────────────────────────────────────────────────────

    [Test]
    public async Task ActivateTabSlot_FocusesNthTab_OneBased()
    {
        var state = WithActiveTab("s1", Tab("s1"), Tab("s2"), Tab("s3"));

        var result = HarborChatReducer.Update(state, new HarborAppMsg.ActivateTabSlot(3));

        await Assert.That(ActiveId(result.State)).IsEqualTo("s3");
        await Assert.That(ActivatedSession(result.Effect)).IsEqualTo("s3");
    }

    [Test]
    public async Task ActivateTabSlot_OutOfRange_IsNoOp()
    {
        var state = WithActiveTab("s1", Tab("s1"), Tab("s2"));

        var zero = HarborChatReducer.Update(state, new HarborAppMsg.ActivateTabSlot(0));
        var past = HarborChatReducer.Update(state, new HarborAppMsg.ActivateTabSlot(9));

        await Assert.That(zero.State).IsSameReferenceAs(state);
        await Assert.That(zero.Effect).IsTypeOf<HarborEffect.None>();
        await Assert.That(past.State).IsSameReferenceAs(state);
        await Assert.That(past.Effect).IsTypeOf<HarborEffect.None>();
    }

    [Test]
    public async Task ActivateSlotFromKey_RejectsNonDigits()
    {
        var state = WithActiveTab("s1", Tab("s1"), Tab("s2"));

        var letter = HarborChatReducer.ActivateSlotFromKey(state, UiKey.ForChar('q', KeyModifierSet.Ctrl));
        var digit = HarborChatReducer.ActivateSlotFromKey(state, UiKey.ForChar('2', KeyModifierSet.Ctrl));

        await Assert.That(letter.State).IsSameReferenceAs(state);
        await Assert.That(letter.Effect).IsTypeOf<HarborEffect.None>();
        await Assert.That(ActiveId(digit.State)).IsEqualTo("s2");
    }

    // ── helpers ──────────────────────────────────────────────────────────

    private static SessionId Id(string value) => SessionId.Create(value);

    private static SessionTab Tab(
        string sessionId,
        string title = "t",
        bool dirty = false,
        bool pinned = false)
    {
        return new SessionTab(Id(sessionId), title, "/w", "idle", dirty, pinned);
    }

    private static HarborUiState Open(HarborUiState state, SessionTab tab) =>
        HarborChatReducer.Update(state, new HarborAppMsg.OpenTab(tab)).State;

    private static HarborUiState WithTabs(params SessionTab[] tabs)
    {
        var state = new HarborUiState();
        foreach (var tab in tabs)
            state = Open(state, tab);
        return state;
    }

    private static HarborUiState WithActiveTab(string sessionId, params SessionTab[] tabs)
    {
        var state = WithTabs(tabs);
        return HarborChatReducer.Update(state, new HarborAppMsg.ActivateTab(Id(sessionId))).State;
    }

    private static string Ids(HarborUiState state) =>
        string.Join(",", state.Chat.TabStrip.Tabs.Select(t => t.SessionId.Value));

    private static string ActiveId(HarborUiState state) => state.Chat.TabStrip.ActiveTabId?.Value ?? "<none>";

    private static string ActivatedSession(HarborEffect effect) =>
        effect is HarborEffect.ActivateSession activate ? activate.SessionId.Value : "<none>";
}
