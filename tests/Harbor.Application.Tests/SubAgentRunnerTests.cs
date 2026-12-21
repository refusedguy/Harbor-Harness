using System.Text.Json;
using System.Threading.Channels;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Sessions;
using Harbor.Application.Agents;
using Harbor.Application.Hooks;
using Harbor.Application.Tests.Fakes;
using FakeAgentLoopBase = Harbor.TestKit.Generated.FakeAgentLoop; // #1769: generated double
using FakeSessionStore = Harbor.TestKit.FakeSessionStore; // #1825: the shared kit's double — the alias names the one this file means

using Microsoft.Extensions.Logging.Abstractions;
using Harbor.TestKit;

namespace Harbor.Application.Tests;

/// <summary>
///     Tests for <see cref="SubAgentRunner" /> — isolated-session spawn, final-output
///     extraction, failure surfacing, nesting guard, and the deferred forwarder.
/// </summary>
public class SubAgentRunnerTests
{
    private static Session NewSession() => Session.Create(Harbor.TestKit.TestTempDirs.NewDirectory("harbor-subagent"), "code", "test", "test-model");

    private static AgentDefinition MainAgent() => new(
        AgentName.Create("code"),
        "code",
        "code",
        "test-model",
        "test",
        PermissionRuleset.Empty);

    private static AssistantMessage Assistant(string text) => new(
        Guid.NewGuid().ToString("N"),
        "session-1", // store ignores ids for its single list; shape only
        DateTimeOffset.UtcNow,
        [new TextPart(text)],
        StopReason.Stop,
        new Usage(0, 0),
        "test-model");

    /// <summary>Loop fake that appends scripted replies into the context and captures calls.</summary>
    private sealed class ScriptedLoop : FakeAgentLoopBase
    {
        private readonly AgentMessage[] _replies;
        private readonly Result? _outcome;

        public ScriptedLoop(Result? outcome = null, params AgentMessage[] replies)
        {
            _outcome = outcome;
            _replies = replies;
        }

        public ISessionContext? LastContext { get; private set; }
        public AgentDefinition? LastAgent { get; private set; }
        public CancellationToken LastCt { get; private set; }
        public Func<Task>? MidRun { get; set; }

        public override async Task<Result> RunAsync(ISessionContext session, AgentDefinition agent, CancellationToken ct = default)
        {
            LastContext = session;
            LastAgent = agent;
            LastCt = ct;
            foreach (AgentMessage message in _replies)
                await session.AppendMessageAsync(message, ct).ConfigureAwait(false);

            if (MidRun is not null)
                await MidRun().ConfigureAwait(false);
            return _outcome ?? Result.Success();
        }
    }

    /// <summary>H01: records the child lifecycle events without spawning hook processes.</summary>
    private sealed class RecordingHookRunner : IHookRunner
    {
        public List<string> Events { get; } = [];
        public string? StartSessionId { get; private set; }
        public string? EndSessionId { get; private set; }
        public string? Agent { get; private set; }

        public Task<HookVerdict> RunPreToolUseAsync(string toolName, JsonElement args, string sessionId, CancellationToken ct = default) =>
            Task.FromResult(HookVerdict.Allow);

        public Task RunPostToolUseAsync(string toolName, JsonElement args, ToolResult result, string sessionId, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task RunSessionEndAsync(string sessionId, CancellationToken ct = default) => Task.CompletedTask;

        public Task RunSessionStartAsync(string sessionId, string? agent = null, string? model = null, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task<HookVerdict> RunUserPromptSubmitAsync(string sessionId, string prompt, string? agent = null, string? model = null, CancellationToken ct = default) =>
            Task.FromResult(HookVerdict.Allow);

        public Task RunPreCompactAsync(string sessionId, string? agent = null, string? model = null, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task RunSubagentStartAsync(string sessionId, string? agent = null, string? model = null, CancellationToken ct = default)
        {
            Events.Add("SubagentStart");
            StartSessionId = sessionId;
            Agent = agent;
            return Task.CompletedTask;
        }

        public Task RunSubagentEndAsync(string sessionId, string? agent = null, string? model = null, CancellationToken ct = default)
        {
            Events.Add("SubagentEnd");
            EndSessionId = sessionId;
            return Task.CompletedTask;
        }
    }

    [Test]
    public async Task RunAsync_FiresSubagentHooks_AroundChildRun()
    {
        var store = new FakeSessionStore(NewSession());
        var loop = new ScriptedLoop(replies: Assistant("done"));
        var hooks = new RecordingHookRunner();
        var runner = new SubAgentRunner(store, loop, NullLogger<SubAgentRunner>.Instance, hooks);

        var result = await runner.RunAsync(AgentFixtures.SubAgent(), new SubAgentRunRequest("find", "parent-1"));

        await Assert.That(result).IsSuccessful();
        await Assert.That(hooks.Events.Count).IsEqualTo(2);
        await Assert.That(hooks.Events[0]).IsEqualTo("SubagentStart");
        await Assert.That(hooks.Events[1]).IsEqualTo("SubagentEnd");
        await Assert.That(hooks.StartSessionId).IsNotNull();
        await Assert.That(hooks.EndSessionId).IsEqualTo(hooks.StartSessionId);
        await Assert.That(hooks.Agent).IsEqualTo("explore");
    }

    [Test]
    public async Task RunAsync_FailedChildRun_StillFiresSubagentEnd()
    {
        var store = new FakeSessionStore(NewSession());
        var loop = new ScriptedLoop(outcome: Result.Failure("model exploded"));
        var hooks = new RecordingHookRunner();
        var runner = new SubAgentRunner(store, loop, NullLogger<SubAgentRunner>.Instance, hooks);

        var result = await runner.RunAsync(AgentFixtures.SubAgent(), new SubAgentRunRequest("find"));

        await Assert.That(result).IsFailed();
        await Assert.That(hooks.Events.Count).IsEqualTo(2);
        await Assert.That(hooks.Events[0]).IsEqualTo("SubagentStart");
        await Assert.That(hooks.Events[1]).IsEqualTo("SubagentEnd");
    }

    [Test]
    public async Task RunAsync_HappyPath_ReturnsFinalAssistantOutput()
    {
        var store = new FakeSessionStore(NewSession());
        var loop = new ScriptedLoop(replies: Assistant("found 3 TODOs in src/"));
        var runner = new SubAgentRunner(store, loop, NullLogger<SubAgentRunner>.Instance);

        var result = await runner.RunAsync(AgentFixtures.SubAgent(), new SubAgentRunRequest("find the todos", ParentSessionId: "parent-1"));

        await Assert.That(result).IsSuccessful();
        await Assert.That(result.Value.FinalOutput).IsEqualTo("found 3 TODOs in src/");
        await Assert.That(result.Value.AgentName).IsEqualTo("explore");
        await Assert.That(result.Value.NewMessages).IsEqualTo(2); // user prompt + assistant answer
        await Assert.That(store.Appends).IsEqualTo(2);
    }

    [Test]
    public async Task RunAsync_Isolation_SessionHasParentLinkageAndTitle()
    {
        var session = NewSession();
        var store = new FakeSessionStore(session);
        var loop = new ScriptedLoop(replies: Assistant("done"));
        var runner = new SubAgentRunner(store, loop, NullLogger<SubAgentRunner>.Instance);

        var result = await runner.RunAsync(AgentFixtures.SubAgent(), new SubAgentRunRequest("first line\nsecond line", "parent-9"));

        await Assert.That(result).IsSuccessful();
        // The context handed to the loop carries the parent linkage + generated title.
        await Assert.That(loop.LastContext!.Session.ParentSessionId).IsEqualTo("parent-9");
        await Assert.That(loop.LastContext.Session.Title).StartsWith("task(explore): first line");
        await Assert.That(loop.LastContext!.Session.Title).DoesNotContain("\n");
    }

    [Test]
    public async Task RunAsync_PassesSubAgentDefinitionToLoop()
    {
        var store = new FakeSessionStore(NewSession());
        var loop = new ScriptedLoop(replies: Assistant("ok"));
        var runner = new SubAgentRunner(store, loop, NullLogger<SubAgentRunner>.Instance);

        var definition = AgentFixtures.SubAgent();
        await runner.RunAsync(definition, new SubAgentRunRequest("go"));

        await Assert.That(loop.LastAgent).IsEqualTo(definition);
    }

    [Test]
    public async Task RunAsync_NonSubAgentDefinition_FailsWithoutTouchingStore()
    {
        var store = new FakeSessionStore(NewSession());
        var loop = new ScriptedLoop(replies: Assistant("never"));
        var runner = new SubAgentRunner(store, loop, NullLogger<SubAgentRunner>.Instance);

        var result = await runner.RunAsync(MainAgent(), new SubAgentRunRequest("nope"));

        await Assert.That(result).IsFailed();
        await Assert.That(result.Error).Contains("not a sub-agent");
        await Assert.That(loop.LastContext).IsNull();
        await Assert.That(store.Appends).IsEqualTo(0);
    }

    [Test]
    public async Task RunAsync_LoopFailure_SurfacesErrorWithSessionId()
    {
        var store = new FakeSessionStore(NewSession());
        var loop = new ScriptedLoop(outcome: Result.Failure("model exploded"), replies: []);
        var runner = new SubAgentRunner(store, loop, NullLogger<SubAgentRunner>.Instance);

        var result = await runner.RunAsync(AgentFixtures.SubAgent(), new SubAgentRunRequest("go"));

        await Assert.That(result).IsFailed();
        await Assert.That(result.Error).Contains("failed: model exploded");
        await Assert.That(result.Error).Contains(loop.LastContext!.Session.Id);
    }

    [Test]
    public async Task RunAsync_NoFinalText_FailsExplicitly()
    {
        var store = new FakeSessionStore(NewSession());
        var loop = new ScriptedLoop(); // success but no messages appended beyond the prompt
        var runner = new SubAgentRunner(store, loop, NullLogger<SubAgentRunner>.Instance);

        var result = await runner.RunAsync(AgentFixtures.SubAgent(), new SubAgentRunRequest("go"));

        await Assert.That(result).IsFailed();
        await Assert.That(result.Error).Contains("without producing a final assistant message");
    }

    [Test]
    public async Task RunAsync_LongOutput_TruncatedWithMarker()
    {
        // SubAgentRunner.MaxOutputChars is internal (not visible to this project);
        // the cap constant itself is asserted indirectly by the lengths below.
        const int maxChars = 32_000;
        var longText = new string('x', maxChars + 500);
        var store = new FakeSessionStore(NewSession());
        var loop = new ScriptedLoop(replies: Assistant(longText));
        var runner = new SubAgentRunner(store, loop, NullLogger<SubAgentRunner>.Instance);

        var result = await runner.RunAsync(AgentFixtures.SubAgent(), new SubAgentRunRequest("go"));

        await Assert.That(result).IsSuccessful();
        await Assert.That(result.Value.FinalOutput.Length).IsLessThan(longText.Length);
        await Assert.That(result.Value.FinalOutput).Contains("[truncated 500 chars]");
    }

    [Test]
    public async Task NestingGuard_InnerTaskCallRefused_DepthRestoredAfterRun()
    {
        var store = new FakeSessionStore(NewSession());

        // The outer sub-run's loop attempts a nested 'task' delegation mid-run —
        // exactly what an LLM-driven recursive chain would look like.
        SubAgentRunner? runner = null;
        bool? canSpawnInside = null;
        Result<SubAgentRunResult>? nestedOutcome = null;

        var outerLoop = new ScriptedLoop(replies: Assistant("outer"))
        {
            MidRun = async () =>
            {
                canSpawnInside = runner!.CanSpawn;
                nestedOutcome = await runner.RunAsync(AgentFixtures.SubAgent(), new SubAgentRunRequest("nested"));
            }
        };
        runner = new SubAgentRunner(store, outerLoop, NullLogger<SubAgentRunner>.Instance);

        var result = await runner.RunAsync(AgentFixtures.SubAgent(), new SubAgentRunRequest("outer task"));

        await Assert.That(result).IsSuccessful();
        await Assert.That(canSpawnInside).IsFalse();
        await Assert.That(nestedOutcome!.Value).IsFailed();
        await Assert.That(nestedOutcome.Value.Error).Contains("Nesting limit reached");
        // Depth must be restored once the outer run exits its guard scope.
        await Assert.That(runner.CanSpawn).IsTrue();
    }

    [Test]
    public async Task BackgroundTask_DetachedFromSubRun_StartsFreshNestingChain()
    {
        var store = new FakeSessionStore(NewSession());
        var innerRunner = new SubAgentRunner(
            store, new ScriptedLoop(replies: Assistant("bg done")), NullLogger<SubAgentRunner>.Instance);
        bool? canSpawnInBackground = null;
        Result<SubAgentRunResult>? bgOutcome = null;

        var outerLoop = new ScriptedLoop(replies: Assistant("outer"))
        {
            MidRun = async () =>
            {
                // Launched from inside a sub-run (depth=1): the detached run
                // must not inherit the launcher's AsyncLocal depth (#1105).
                var registry = new BackgroundTaskRegistry();
                var started = registry.Start("explore", "parent-1", ct =>
                {
                    canSpawnInBackground = innerRunner.CanSpawn;
                    return innerRunner.RunAsync(AgentFixtures.SubAgent(), new SubAgentRunRequest("bg task"), ct);
                }, CancellationToken.None);
                await Assert.That(started).IsSuccessful();

                // Wait for the detached run through the registry's own seam
                // (#2093): the run is dispatched on its own thread, so this
                // waits for the RUN and not for a thread-pool slot, and the
                // drain below takes the completion instead of polling for it.
                await Assert.That(
                        await registry.WaitForIdleAsync("parent-1", TimeSpan.FromSeconds(30)).ConfigureAwait(false))
                    .IsTrue()
                    .Because("the detached run must finish: it was launched with a live token and nothing cancels it.");
                var done = await registry.DrainCompletedAsync("parent-1").ConfigureAwait(false);
                await Assert.That(done.Count).IsEqualTo(1);
                bgOutcome = done[0].Result;
            }
        };
        var outer = new SubAgentRunner(store, outerLoop, NullLogger<SubAgentRunner>.Instance);

        var result = await outer.RunAsync(AgentFixtures.SubAgent(), new SubAgentRunRequest("outer task"));

        await Assert.That(result).IsSuccessful();
        await Assert.That(canSpawnInBackground).IsTrue();
        await Assert.That(bgOutcome).IsNotNull();
        await Assert.That(bgOutcome!.Value).IsSuccessful();
        await Assert.That(bgOutcome.Value.Value.FinalOutput).IsEqualTo("bg done");
    }

    [Test]
    public async Task CanSpawn_TrueAtTopLevel()
    {
        var store = new FakeSessionStore(NewSession());
        var runner = new SubAgentRunner(store, new ScriptedLoop(), NullLogger<SubAgentRunner>.Instance);

        await Assert.That(runner.CanSpawn).IsTrue();
    }

    /// <summary>Store faking a synchronous failure (thrown before the first
    /// await): the nesting depth must unwind so later top-level calls keep
    /// working instead of dying with the nesting error forever.</summary>
    private sealed class SyncThrowStore(FakeSessionStore inner) : ISessionStore
    {
        public Task<Result<Session>> CreateAsync(
            string directory, string agentName, string providerId, string modelId, CancellationToken ct = default) =>
            throw new InvalidOperationException("sync store boom");
        public Task<Result<Session>> GetAsync(string sessionId, CancellationToken ct = default) =>
            inner.GetAsync(sessionId, ct);
        public Task<Result<IReadOnlyList<Session>>> ListAsync(string? projectId = null, CancellationToken ct = default) =>
            inner.ListAsync(projectId, ct);
        public Task<Result> AppendMessageAsync(string sessionId, AgentMessage message, CancellationToken ct = default) =>
            inner.AppendMessageAsync(sessionId, message, ct);
        public Task<Result> UpdateMessageAsync(string sessionId, AgentMessage message, CancellationToken ct = default) =>
            inner.UpdateMessageAsync(sessionId, message, ct);
        public Task<Result<IReadOnlyList<AgentMessage>>> GetMessagesAsync(string sessionId, CancellationToken ct = default) =>
            inner.GetMessagesAsync(sessionId, ct);
        public Task<Result> DeleteAsync(string sessionId, CancellationToken ct = default) =>
            inner.DeleteAsync(sessionId, ct);
        public Task<Result> UpdateAsync(Session session, CancellationToken ct = default) =>
            inner.UpdateAsync(session, ct);
        public Task<Result<SessionMetadata>> GetStatsAsync(string sessionId, CancellationToken ct = default) =>
            inner.GetStatsAsync(sessionId, ct);
        public Task<Result> UpdateStatsAsync(string sessionId, SessionMetadata metadata, CancellationToken ct = default) =>
            inner.UpdateStatsAsync(sessionId, metadata, ct);
        public Task<Result<int>> DeleteMessagesAfterAsync(string sessionId, string messageId, CancellationToken ct = default) =>
            inner.DeleteMessagesAfterAsync(sessionId, messageId, ct);
    }

    [Test]
    public async Task RunAsync_SyncThrowInStore_DoesNotLeakNestingDepth()
    {
        var runner = new SubAgentRunner(
            new SyncThrowStore(new FakeSessionStore(NewSession())),
            new ScriptedLoop(),
            NullLogger<SubAgentRunner>.Instance);

        // The store throws synchronously, so RunAsync must surface that
        // InvalidOperationException instead of swallowing it. The assertion
        // used to be `Assert.That(false).IsTrue()` inside a try/catch — a
        // tautology (TUnit's TUnitAssertions0005 says so) whose failure would
        // have been an AssertionException the catch below could not even
        // swallow. `Assert.ThrowsAsync<InvalidOperationException>` is the same
        // claim, stated as the assertion it is: the exception happens, and the
        // test continues past it to the depth check.
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await runner.RunAsync(AgentFixtures.SubAgent(), new SubAgentRunRequest("boom")));

        await Assert.That(runner.CanSpawn).IsTrue();
    }

    [Test]
    public async Task DeferredRunner_Detached_CanSpawnFalseAndFailsHonestly()
    {
        var deferred = new DeferredSubAgentRunner();

        await Assert.That(deferred.CanSpawn).IsFalse();

        var result = await deferred.RunAsync(AgentFixtures.SubAgent(), new SubAgentRunRequest("go"));
        await Assert.That(result).IsFailed();
        await Assert.That(result.Error).Contains("not initialized yet");
    }

    [Test]
    public async Task DeferredRunner_Attached_DelegatesToRealRunner()
    {
        var store = new FakeSessionStore(NewSession());
        var real = new SubAgentRunner(store, new ScriptedLoop(replies: Assistant("hi from real")), NullLogger<SubAgentRunner>.Instance);
        var deferred = new DeferredSubAgentRunner();

        deferred.Attach(real);

        await Assert.That(deferred.CanSpawn).IsTrue();
        var result = await deferred.RunAsync(AgentFixtures.SubAgent(), new SubAgentRunRequest("go"));
        await Assert.That(result).IsSuccessful();
        await Assert.That(result.Value.FinalOutput).IsEqualTo("hi from real");
    }

    // ---- Edge cases (MVP-DELIVERY T3): output extraction and plumbing details ----

    private static AssistantMessage ThinkingOnlyAssistant(string text) => new(
        Guid.NewGuid().ToString("N"),
        "session-1",
        DateTimeOffset.UtcNow,
        [new ThinkingPart(text)],
        StopReason.Stop,
        new Usage(0, 0),
        "test-model");

    private static AssistantMessage MultiPartAssistant(params string[] texts) => new(
        Guid.NewGuid().ToString("N"),
        "session-1",
        DateTimeOffset.UtcNow,
        [.. texts.Select(t => (ContentPart)new TextPart(t))],
        StopReason.Stop,
        new Usage(0, 0),
        "test-model");

    [Test]
    public async Task RunAsync_ThinkingOnlyLastAssistant_FallsBackToEarlierProse()
    {
        var store = new FakeSessionStore(NewSession());
        var loop = new ScriptedLoop(replies:
        [
            Assistant("the real answer"),
            ThinkingOnlyAssistant("let me think")
        ]);
        var runner = new SubAgentRunner(store, loop, NullLogger<SubAgentRunner>.Instance);

        var result = await runner.RunAsync(AgentFixtures.SubAgent(), new SubAgentRunRequest("go"));

        await Assert.That(result).IsSuccessful();
        await Assert.That(result.Value.FinalOutput).IsEqualTo("the real answer");
    }

    [Test]
    public async Task RunAsync_MultipleTextParts_AreJoinedWithNewline()
    {
        var store = new FakeSessionStore(NewSession());
        var loop = new ScriptedLoop(replies: MultiPartAssistant("part one", "part two"));
        var runner = new SubAgentRunner(store, loop, NullLogger<SubAgentRunner>.Instance);

        var result = await runner.RunAsync(AgentFixtures.SubAgent(), new SubAgentRunRequest("go"));

        await Assert.That(result).IsSuccessful();
        await Assert.That(result.Value.FinalOutput).IsEqualTo($"part one\npart two");
    }

    [Test]
    public async Task RunAsync_NonAssistantTailMessages_StillResolveFinalText()
    {
        var store = new FakeSessionStore(NewSession());
        var session1 = "session-1";
        var loop = new ScriptedLoop(replies:
        [
            Assistant("final prose"),
            TestMessages.User("follow-up", sessionId: session1, agent: "explore"),
            TestMessages.ToolResult([], sessionId: session1)
        ]);
        var runner = new SubAgentRunner(store, loop, NullLogger<SubAgentRunner>.Instance);

        var result = await runner.RunAsync(AgentFixtures.SubAgent(), new SubAgentRunRequest("go"));

        await Assert.That(result).IsSuccessful();
        await Assert.That(result.Value.FinalOutput).IsEqualTo("final prose");
    }

    [Test]
    public async Task RunAsync_CancellationToken_IsForwardedToLoop()
    {
        var store = new FakeSessionStore(NewSession());
        using var cts = new CancellationTokenSource();
        var loop = new ScriptedLoop(replies: Assistant("ok"))
        {
            MidRun = () =>
            {
                cts.Cancel();
                return Task.CompletedTask;
            }
        };
        var runner = new SubAgentRunner(store, loop, NullLogger<SubAgentRunner>.Instance);

        await runner.RunAsync(AgentFixtures.SubAgent(), new SubAgentRunRequest("go"), cts.Token);

        await Assert.That(loop.LastCt.CanBeCanceled).IsTrue();
        await Assert.That(loop.LastCt.IsCancellationRequested).IsTrue();
    }

    [Test]
    public async Task RunAsync_WorkingDirectoryOverride_IsPassedToStoreCreation()
    {
        var store = new FakeSessionStore(NewSession());
        var loop = new ScriptedLoop(replies: Assistant("ok"));
        var runner = new SubAgentRunner(store, loop, NullLogger<SubAgentRunner>.Instance);

        string workdir = Harbor.TestKit.TestTempDirs.NewDirectory("harbor-workdir");
        await runner.RunAsync(AgentFixtures.SubAgent(), new SubAgentRunRequest("go", WorkingDirectory: workdir));

        await Assert.That(store.LastCreatedDirectory).IsEqualTo(workdir);
    }

    [Test]
    public async Task RunAsync_NoWorkingDirectory_InheritsParentSessionDirectory()
    {
        var parent = Session.Create(
            Harbor.TestKit.TestTempDirs.NewDirectory("harbor-parent-dir"), "code", "test", "test-model");
        var store = new FakeSessionStore(parent);
        var loop = new ScriptedLoop(replies: Assistant("ok"));
        var runner = new SubAgentRunner(store, loop, NullLogger<SubAgentRunner>.Instance);

        var result = await runner.RunAsync(AgentFixtures.SubAgent(), new SubAgentRunRequest("go", ParentSessionId: parent.Id));

        await Assert.That(result).IsSuccessful();
        await Assert.That(store.LastCreatedDirectory).IsEqualTo(parent.Directory);
    }

    [Test]
    public async Task RunAsync_EmptyWorkingDirectory_FallsBackToProcessCwd()
    {
        var store = new FakeSessionStore(NewSession());
        var loop = new ScriptedLoop(replies: Assistant("ok"));
        var runner = new SubAgentRunner(store, loop, NullLogger<SubAgentRunner>.Instance);

        await runner.RunAsync(AgentFixtures.SubAgent(), new SubAgentRunRequest("go", WorkingDirectory: " "));

        await Assert.That(store.LastCreatedDirectory).IsEqualTo(Environment.CurrentDirectory);
    }

    [Test]
    public async Task RunAsync_StampsSubagentKindAndWorkingStatus()
    {
        var store = new FakeSessionStore(NewSession());
        var loop = new ScriptedLoop(replies: Assistant("done"));
        var runner = new SubAgentRunner(store, loop, NullLogger<SubAgentRunner>.Instance);

        var result = await runner.RunAsync(AgentFixtures.SubAgent(), new SubAgentRunRequest("task it", "parent-1"));

        await Assert.That(result).IsSuccessful();
        await Assert.That(loop.LastContext!.Session.Kind).IsEqualTo(SessionKind.Subagent);
        await Assert.That(loop.LastContext.Session.Status).IsEqualTo(SessionStatus.Working);
        await Assert.That(loop.LastContext.Session.IsSubagent()).IsTrue();
        await Assert.That(store.UpdatedSessions[0].Kind).IsEqualTo(SessionKind.Subagent);
    }

    [Test]
    public async Task RunAsync_Success_PersistsDoneStatus()
    {
        var store = new FakeSessionStore(NewSession());
        var loop = new ScriptedLoop(replies: Assistant("done"));
        var runner = new SubAgentRunner(store, loop, NullLogger<SubAgentRunner>.Instance);

        var result = await runner.RunAsync(AgentFixtures.SubAgent(), new SubAgentRunRequest("go"));

        await Assert.That(result).IsSuccessful();
        await Assert.That(store.UpdatedSessions[^1].Status).IsEqualTo(SessionStatus.Done);
    }

    [Test]
    public async Task RunAsync_LoopFailure_PersistsErrorStatus()
    {
        var store = new FakeSessionStore(NewSession());
        var loop = new ScriptedLoop(outcome: Result.Failure("model exploded"), replies: []);
        var runner = new SubAgentRunner(store, loop, NullLogger<SubAgentRunner>.Instance);

        var result = await runner.RunAsync(AgentFixtures.SubAgent(), new SubAgentRunRequest("go"));

        await Assert.That(result).IsFailed();
        await Assert.That(store.UpdatedSessions[^1].Status).IsEqualTo(SessionStatus.Error);
    }
}
