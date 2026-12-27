using System;
using System.Collections.Generic;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using Harbor.TestKit;

using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
namespace Harbor.Ui.Framework.Tests;

/// <summary>
///     Issue #94, item 1: CAS success and <c>Changed</c> delivery are not
///     atomic, so every transition carries a monotonic revision and
///     subscribers drop stale (out-of-order) notifications.
/// </summary>
public class StoreRevisionTests
{
    [Test]
    public async Task Dispatch_BumpsRevisionMonotonically()
    {
        var store = HarborAppReducer.CreateStore();
        var revisions = new List<long>();
        store.Changed += (_, e) => revisions.Add(e.Revision);

        store.Dispatch(new HarborAppMsg.Agent(TestEvents.AgentStart()));
        store.Dispatch(new HarborAppMsg.Agent(TestEvents.CompactionStarted()));
        store.Dispatch(new HarborAppMsg.Agent(TestEvents.AgentError()));

        await Assert.That(revisions.Count).IsEqualTo(3);
        await Assert.That(revisions[0]).IsEqualTo(1);
        await Assert.That(revisions[1]).IsEqualTo(2);
        await Assert.That(revisions[2]).IsEqualTo(3);
        await Assert.That(store.Revision).IsEqualTo(3);
    }

    [Test]
    public async Task EventArgs_RevisionMatchesPublishedState()
    {
        var store = HarborAppReducer.CreateStore();
        UiStoreChangedEventArgs<HarborUiState>? last = null;
        store.Changed += (_, e) => last = e;

        store.Dispatch(new HarborAppMsg.Agent(TestEvents.CompactionStarted()));

        await Assert.That(last).IsNotNull();
        await Assert.That(last!.Revision).IsEqualTo(store.Revision);
        await Assert.That(last.Revision).IsEqualTo(1);
        await Assert.That(last.State).IsSameReferenceAs(store.State);
        await Assert.That(last.State.Chat.Status).IsEqualTo("compacting");

        // Reset is a transition too: the revision keeps climbing, never resets to zero.
        store.Dispatch(new HarborAppMsg.Reset());
        await Assert.That(store.Revision).IsEqualTo(2);
    }

    [Test]
    public async Task OutOfOrderDelivery_StaleNotificationDropped()
    {
        var store = HarborAppReducer.CreateStore();
        var delivered = new List<UiStoreChangedEventArgs<HarborUiState>>();
        store.Changed += (_, e) => delivered.Add(e);

        store.Dispatch(new HarborAppMsg.Agent(TestEvents.CompactionStarted())); // revision 1
        store.Dispatch(new HarborAppMsg.Agent(TestEvents.AgentError())); // revision 2

        // Simulate cross-thread reorder: revision 2 arrives first, revision 1 late.
        long lastApplied = 0;
        HarborUiState? current = null;
        void Apply(UiStoreChangedEventArgs<HarborUiState> e)
        {
            if (e.IsStale(lastApplied))
                return;
            lastApplied = e.Revision;
            current = e.State;
        }

        Apply(delivered[1]);
        Apply(delivered[0]); // stale — must not rewind

        await Assert.That(lastApplied).IsEqualTo(2);
        await Assert.That(current).IsNotNull();
        await Assert.That(current).IsSameReferenceAs(delivered[1].State);
        await Assert.That(current!.Chat.Lines.Length).IsEqualTo(1);
    }

    [Test]
    public async Task ConfigureRuntime_RoutesThroughReducer()
    {
        // #92 Transition→HarborAppMsg remainder: the ConfigureRuntime message must
        // produce exactly its fold (chrome set, revision bumped, subscribers told).
        var store = HarborAppReducer.CreateStore();
        var notifications = 0;
        store.Changed += (_, _) => notifications++;

        store.Dispatch(new HarborAppMsg.ConfigureRuntime("m", "p", "code"));

        await Assert.That(store.State.Chat.Model).IsEqualTo("m");
        await Assert.That(store.State.Chat.Provider).IsEqualTo("p");
        await Assert.That(store.State.Chat.AgentName).IsEqualTo("code");
        await Assert.That(store.State.Chat.Lines.Length).IsEqualTo(0);
        await Assert.That(store.Revision).IsEqualTo(1);
        await Assert.That(notifications).IsEqualTo(1);
    }

    [Test]
    public async Task Dispatch_AgentMsg_RoutesThroughUpdate()
    {
        // Dispatch(HarborAppMsg) is the single entry point — the store only adds the revision.
        var store = HarborAppReducer.CreateStore();
        var @event = TestEvents.AgentStart();
        store.Dispatch(new HarborAppMsg.Agent(@event));

        var expected = HarborChatReducer.Update(new HarborUiState(), new HarborAppMsg.Agent(@event)).State;
        await Assert.That(store.State).IsEqualTo(expected);
        await Assert.That(store.Revision).IsEqualTo(1);
    }
}
