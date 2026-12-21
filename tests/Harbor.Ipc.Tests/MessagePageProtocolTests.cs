using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.Ipc.Protocol;
using Harbor.TestKit;
using MessagePack;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Harbor.Ipc.Tests;

/// <summary>Wire and dispatch tests for tail-anchored history paging.</summary>
[NotInParallel("ipc")]
public class MessagePageProtocolTests
{
    [Test]
    public async Task GetMessagesPageRequest_Fields_RoundTrip()
    {
        var request = new GetMessagesPageRequest("session-1", 25, "cursor-9")
        {
            RequestId = Guid.NewGuid(),
        };

        byte[] bytes = MessagePackSerializer.Serialize((HarborRequest)request);
        var back = (GetMessagesPageRequest)MessagePackSerializer.Deserialize<HarborRequest>(bytes);

        await Assert.That(back.SessionId).IsEqualTo("session-1");
        await Assert.That(back.Limit).IsEqualTo(25);
        await Assert.That(back.BeforeMessageId).IsEqualTo("cursor-9");
        await Assert.That(back.RequestId).IsEqualTo(request.RequestId);
    }

    [Test]
    public async Task SessionMessagePageCodec_RoundTrips_MessagesAndCursor()
    {
        AgentMessage[] messages =
        [
            TestMessages.User("hello", id: "m1", sessionId: "s1"),
            TestMessages.Assistant("world", id: "m2", sessionId: "s1"),
        ];
        var page = new SessionMessagePage(messages, HasEarlier: true, NextCursor: "m1");

        byte[] bytes = SessionMessagePageCodec.Serialize(page);
        SessionMessagePage? back = SessionMessagePageCodec.Deserialize(bytes);

        await Assert.That(back).IsNotNull();
        await Assert.That(back!.HasEarlier).IsTrue();
        await Assert.That(back.NextCursor).IsEqualTo("m1");
        await Assert.That(back.Messages.Count).IsEqualTo(2);
        await Assert.That(back.Messages[0].Id).IsEqualTo("m1");
        await Assert.That(back.Messages[1].Id).IsEqualTo("m2");
    }

    [Test]
    public async Task Dispatcher_GetMessagesPage_SlicesFallbackHistory()
    {
        IServiceProvider sp = TestHost.Build();
        ISessionStore sessions = sp.GetRequiredService<ISessionStore>();
        var session = (await sessions.CreateAsync("/tmp", "code", "test", "m")).Value;
        for (int i = 0; i < 5; i++)
        {
            Result append = await sessions.AppendMessageAsync(
                session.Id, TestMessages.User($"body {i}", id: $"m{i}", sessionId: session.Id));
            await Assert.That(append).IsSuccessful();
        }

        RequestDispatcher dispatcher = NewDispatcher(sp);
        HarborResponse response = await dispatcher.DispatchAsync(
            new GetMessagesPageRequest(session.Id, 2, null), null, null);
        var ok = response as OkResponse;
        await Assert.That(ok).IsNotNull();

        SessionMessagePage? tail = SessionMessagePageCodec.Deserialize(ok!.Payload);
        await Assert.That(tail).IsNotNull();
        await Assert.That(tail!.Messages.Select(m => m.Id)).IsEquivalentTo(new[] { "m3", "m4" });
        await Assert.That(tail.HasEarlier).IsTrue();
        await Assert.That(tail.NextCursor).IsEqualTo("m3");

        HarborResponse earlierResponse = await dispatcher.DispatchAsync(
            new GetMessagesPageRequest(session.Id, 2, tail.NextCursor), null, null);
        var earlierOk = earlierResponse as OkResponse;
        await Assert.That(earlierOk).IsNotNull();
        SessionMessagePage? earlier = SessionMessagePageCodec.Deserialize(earlierOk!.Payload);
        await Assert.That(earlier).IsNotNull();
        await Assert.That(earlier!.Messages.Select(m => m.Id)).IsEquivalentTo(new[] { "m1", "m2" });
        await Assert.That(earlier.HasEarlier).IsTrue();

        HarborResponse missing = await dispatcher.DispatchAsync(
            new GetMessagesPageRequest(session.Id, 2, "missing"), null, null);
        await Assert.That(missing as ErrorResponse).IsNotNull();
    }

    private static RequestDispatcher NewDispatcher(IServiceProvider sp)
    {
        var leases = new SessionLeaseRegistry();
        var broadcaster = new EventBroadcaster(
            sp.GetRequiredService<IEventBus>(),
            new LoggerFactory().CreateLogger<EventBroadcaster>(),
            leases);
        RequestHandlerRegistry registry = RequestHandlerRegistry.CreateDefault(
            sp.GetRequiredService<IAgent>(),
            sp.GetRequiredService<IAgentRegistry>(),
            sp.GetRequiredService<ISessionStore>(),
            sp.GetRequiredService<IProviderRegistry>(),
            sp.GetRequiredService<IToolRegistry>(),
            broadcaster,
            leases);
        return new RequestDispatcher(
            registry,
            new SessionLeaseRegistry(),
            new LoggerFactory().CreateLogger<RequestDispatcher>());
    }
}
