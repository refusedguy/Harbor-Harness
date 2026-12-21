using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.Application.Agents;
using Harbor.TestKit;
using Harbor.Tools.Builtin;
using Microsoft.Extensions.Logging.Abstractions;
using FakeAgentLoopBase = Harbor.TestKit.Generated.FakeAgentLoop;

namespace Harbor.Application.Tests;

/// <summary>
///     Production sub-agent invariants: hard max depth, per-child step cap,
///     wall-clock timeout, and parent-cancel cascade over active children.
/// </summary>
public class SubAgentProductionTests
{
    private delegate Task<Result> LoopBody(
        ISessionContext session, AgentDefinition agent, CancellationToken ct);

    private sealed class DelegateLoop(LoopBody body) : FakeAgentLoopBase
    {
        public override Task<Result> RunAsync(
            ISessionContext session, AgentDefinition agent, CancellationToken ct = default) =>
            body(session, agent, ct);
    }

    private sealed class WaitingLoop(int parties = 1) : FakeAgentLoopBase
    {
        private int _started;
        private int _cancelled;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Cancelled => Volatile.Read(ref _cancelled);

        public override async Task<Result> RunAsync(
            ISessionContext session, AgentDefinition agent, CancellationToken ct = default)
        {
            if (Interlocked.Increment(ref _started) >= parties)
                Started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
                return Result.Success();
            }
            catch (OperationCanceledException)
            {
                Interlocked.Increment(ref _cancelled);
                return Result.Failure("Agent run was cancelled.");
            }
        }
    }

    private static AssistantMessage Assistant(string sessionId, string text) => new(
        Guid.NewGuid().ToString("N"),
        sessionId,
        DateTimeOffset.UtcNow,
        [new TextPart(text)],
        StopReason.Stop,
        new Usage(0, 0),
        "test-model");

    [Test]
    public async Task MaxDepth_IsHardClamped_AndDefaultRefusesNesting()
    {
        var store = new FakeSessionStore();
        var runner = new SubAgentRunner(
            store, new DelegateLoop((_, _, _) => Task.FromResult(Result.Success())),
            NullLogger<SubAgentRunner>.Instance, maxDepth: 99, maxSteps: 0);
        await Assert.That(runner.MaxDepth).IsEqualTo(SubAgentRunner.HardMaxDepth);
        await Assert.That(runner.MaxSteps).IsEqualTo(1);

        SubAgentRunner? nestedRunner = null;
        bool? canSpawnAtDepthOne = null;
        Result<SubAgentRunResult>? nestedOutcome = null;
        int calls = 0;
        var loop = new DelegateLoop(async (session, _, ct) =>
        {
            int call = Interlocked.Increment(ref calls);
            await session.AppendMessageAsync(Assistant(session.Session.Id, "reply-" + call), ct);
            if (call == 1)
            {
                canSpawnAtDepthOne = nestedRunner!.CanSpawn;
                nestedOutcome = await nestedRunner.RunAsync(
                    AgentFixtures.SubAgent(), new SubAgentRunRequest("nested"), ct);
            }

            return Result.Success();
        });
        nestedRunner = new SubAgentRunner(
            store, loop, NullLogger<SubAgentRunner>.Instance, maxDepth: 2);

        Result<SubAgentRunResult> outer = await nestedRunner.RunAsync(
            AgentFixtures.SubAgent(), new SubAgentRunRequest("outer"));

        await Assert.That(outer).IsSuccessful();
        await Assert.That(canSpawnAtDepthOne).IsTrue();
        await Assert.That(nestedOutcome!.Value).IsSuccessful();
        await Assert.That(nestedRunner.CanSpawn).IsTrue();
    }

    [Test]
    public async Task ChildRun_ClampsAgentMaxSteps_ToRunnerCeiling()
    {
        int? observedSteps = null;
        var store = new FakeSessionStore();
        var loop = new DelegateLoop(async (session, agent, ct) =>
        {
            observedSteps = agent.MaxSteps;
            await session.AppendMessageAsync(Assistant(session.Session.Id, "done"), ct);
            return Result.Success();
        });
        var runner = new SubAgentRunner(
            store, loop, NullLogger<SubAgentRunner>.Instance, maxSteps: 7);

        Result<SubAgentRunResult> result = await runner.RunAsync(
            AgentFixtures.SubAgent() with { MaxSteps = 500 },
            new SubAgentRunRequest("go"));

        await Assert.That(result).IsSuccessful();
        await Assert.That(observedSteps).IsEqualTo(7);
    }

    [Test]
    public async Task ChildRun_TimesOut_AndFailsWithResumeTrailer()
    {
        var store = new FakeSessionStore();
        var loop = new WaitingLoop();
        var runner = new SubAgentRunner(
            store,
            loop,
            NullLogger<SubAgentRunner>.Instance,
            timeout: TimeSpan.FromMilliseconds(80));

        Result<SubAgentRunResult> result = await runner.RunAsync(
            AgentFixtures.SubAgent(), new SubAgentRunRequest("slow work"))
            .WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.That(result).IsFailed();
        await Assert.That(result.Error).Contains("timed out");
        await Assert.That(result.Error).Contains("[resume-session:");
        await Assert.That(loop.Cancelled).IsEqualTo(1);
        await Assert.That(store.UpdatedSessions[^1].Status).IsEqualTo(SessionStatus.Error);
    }

    [Test]
    public async Task ParentCancel_CascadesToAllActiveForegroundChildren()
    {
        var store = new FakeSessionStore();
        var loop = new WaitingLoop(parties: 2);
        var runner = new SubAgentRunner(store, loop, NullLogger<SubAgentRunner>.Instance);
        var agents = new FakeAgentRegistry(AgentFixtures.SubAgent());
        var tool = new TaskTool(agents, NullLogger<TaskTool>.Instance, runner);
        var args = TestArgs.FromPairs(("agent", "explore"), ("prompt", "parallel work"));
        using var cts = new CancellationTokenSource();

        Task<ToolResult> first = tool.ExecuteAsync(
            args, TestToolContext.Create(sessionId: "parent-1", messageId: "m1", callId: "c1"), cts.Token);
        Task<ToolResult> second = tool.ExecuteAsync(
            args, TestToolContext.Create(sessionId: "parent-1", messageId: "m1", callId: "c2"), cts.Token);

        await loop.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cts.Cancel();
        ToolResult[] results = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.That(results[0].IsError).IsTrue();
        await Assert.That(results[1].IsError).IsTrue();
        await Assert.That(loop.Cancelled).IsEqualTo(2);
        int aborted = 0;
        foreach (Session updated in store.UpdatedSessions)
        {
            if (updated.Status == SessionStatus.Aborted)
                aborted++;
        }

        await Assert.That(aborted).IsEqualTo(2);
    }

    [Test]
    public async Task ParentCancel_CascadesToAllActiveBackgroundChildren()
    {
        var store = new FakeSessionStore();
        var loop = new WaitingLoop(parties: 2);
        var runner = new SubAgentRunner(store, loop, NullLogger<SubAgentRunner>.Instance);
        var registry = new BackgroundTaskRegistry();
        var agents = new FakeAgentRegistry(AgentFixtures.SubAgent());
        var tool = new TaskTool(agents, NullLogger<TaskTool>.Instance, runner, registry);
        ToolContext context = TestToolContext.Create(sessionId: "parent-1", messageId: "m1", callId: "c1");
        JsonElement args = TestArgs.FromPairs(
            ("agent", "explore"), ("prompt", "background work"), ("background", "true"));
        using var cts = new CancellationTokenSource();

        ToolResult first = await tool.ExecuteAsync(args, context, cts.Token);
        ToolResult second = await tool.ExecuteAsync(args, context, cts.Token);
        await Assert.That(first.IsError).IsFalse();
        await Assert.That(second.IsError).IsFalse();

        await loop.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cts.Cancel();
        await Assert.That(await registry.WaitForIdleAsync("parent-1", TimeSpan.FromSeconds(10)))
            .IsTrue();
        IReadOnlyList<BackgroundTaskCompletion> done = await registry.DrainCompletedAsync("parent-1");

        await Assert.That(done.Count).IsEqualTo(2);
        foreach (BackgroundTaskCompletion completion in done)
            await Assert.That(completion.Result).IsFailed();
        await Assert.That(loop.Cancelled).IsEqualTo(2);
    }
}
