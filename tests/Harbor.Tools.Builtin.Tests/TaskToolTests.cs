using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Tools;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;
using Harbor.Registries.Agents;
namespace Harbor.Tools.Builtin.Tests;
/// <summary>
///     Tests for <see cref="TaskTool" /> — argument validation, unknown-agent errors,
///     non-sub-agent rejection, and the happy path message formatting.
/// </summary>
public class TaskToolTests
{
    private static AgentDefinition NonSubAgent(string name) => new(
        AgentName.Create(name),
        name,
        name,
        "test-model",
        "test",
        PermissionRuleset.Default);

    private static ToolContext CreateContext() =>
        TestToolContext.Create(sessionId: "session-1", messageId: "message-1", callId: "call-1");

    [Test]
    public async Task Name_IsTask()
    {
        var agents = new AgentRegistry();
        var tool = new TaskTool(agents, NullLogger<TaskTool>.Instance);
        await Assert.That(tool.Name.Value).IsEqualTo("task");
    }

    [Test]
    [Arguments("""{"prompt":"hi"}""", false, "agent")]
    [Arguments("""{"agent":"explore"}""", false, "prompt")]
    [Arguments("""{"agent":123,"prompt":"hi"}""", false, null)]
    [Arguments("""{"agent":"explore","prompt":"look around"}""", true, null)]
    [Arguments("""{"agent":"explore","prompt":"hi","max_steps":0}""", false, "max_steps")]
    [Arguments("""{"agent":"explore","prompt":"hi","max_steps":101}""", false, "max_steps")]
    [Arguments("""{"agent":"explore","prompt":"hi","timeout_seconds":0}""", false, "timeout_seconds")]
    [Arguments("""{"agent":"explore","prompt":"hi","timeout_seconds":3601}""", false, "timeout_seconds")]
    [Arguments("""{"agent":"explore","prompt":"hi","max_steps":12,"timeout_seconds":30}""", true, null)]
    public async Task ValidateArguments_Theory(string json, bool expectSuccess, string? expectedErrorSubstring = null)
    {
        var tool = new TaskTool(new AgentRegistry(), NullLogger<TaskTool>.Instance);
        var args = JsonDocument.Parse(json).RootElement;
        var result = tool.ValidateArguments(args);
        await Assert.That(result.IsSuccess).IsEqualTo(expectSuccess);
        if (expectedErrorSubstring is not null)
            await Assert.That(result.Error).Contains(expectedErrorSubstring);
    }

    [Test]
    public async Task ExecuteAsync_UnknownAgent_ReturnsErrorListingAvailable()
    {
        var agents = new AgentRegistry();
        agents.Register(AgentFixtures.SubAgent("explore"));
        var tool = new TaskTool(agents, NullLogger<TaskTool>.Instance);

        var args = TestArgs.FromPairs(("agent", "nonexistent"), ("prompt", "hi"));
        var result = await tool.ExecuteAsync(args, CreateContext());

        await Assert.That(result.IsError).IsTrue();
        await Assert.That(result.Output).Contains("Unknown sub-agent");
        await Assert.That(result.Output).Contains("explore");
    }

    [Test]
    public async Task ExecuteAsync_NonSubAgent_ReturnsError()
    {
        var agents = new AgentRegistry();
        agents.Register(NonSubAgent("code"));
        var tool = new TaskTool(agents, NullLogger<TaskTool>.Instance);

        var args = TestArgs.FromPairs(("agent", "code"), ("prompt", "do work"));
        var result = await tool.ExecuteAsync(args, CreateContext());

        await Assert.That(result.IsError).IsTrue();
        await Assert.That(result.Output).Contains("not a sub-agent");
        await Assert.That(result.Output).Contains("IsSubAgent");
    }

    [Test]
    public async Task ExecuteAsync_ValidSubAgent_NoRunnerWired_FailsHonest()
    {
        var agents = new AgentRegistry();
        agents.Register(AgentFixtures.SubAgent("explore"));
        var tool = new TaskTool(agents, NullLogger<TaskTool>.Instance);

        var args = TestArgs.FromPairs(("agent", "explore"), ("prompt", "find all TODO comments in src/"));
        var result = await tool.ExecuteAsync(args, CreateContext());

        // G4: with no runner wired the tool must fail explicitly — never fabricate
        // a run that did not happen.
        await Assert.That(result.IsError).IsTrue();
        await Assert.That(result.Output).Contains("unavailable");
        await Assert.That(result.Output).Contains("no runner wired");
    }

    [Test]
    public async Task ExecuteAsync_ValidSubAgent_RunnerExecutesAndReturnsFinalOutput()
    {
        var agents = new AgentRegistry();
        agents.Register(AgentFixtures.SubAgent("explore"));
        var runner = new FakeRunner(Result.Success(new SubAgentRunResult(
            SessionId: "sub-1",
            AgentName: "explore",
            FinalOutput: "found 3 TODO comments in src/",
            NewMessages: 2)));
        var tool = new TaskTool(agents, NullLogger<TaskTool>.Instance, runner);

        var args = TestArgs.FromPairs(("agent", "explore"), ("prompt", "find all TODOs"));
        var result = await tool.ExecuteAsync(args, CreateContext());

        await Assert.That(result.IsError).IsFalse();
        await Assert.That(result.Output).Contains("[sub-agent 'explore' finished");
        await Assert.That(result.Output).Contains("session sub-1");
        await Assert.That(result.Output).Contains("found 3 TODO comments in src/");
        await Assert.That(runner.Calls.Count).IsEqualTo(1);
        await Assert.That(runner.Calls[0].Request.Prompt).IsEqualTo("find all TODOs");
        await Assert.That(runner.Calls[0].Request.ParentSessionId).IsEqualTo("session-1");
        await Assert.That(runner.Calls[0].Agent.Name.Value).IsEqualTo("explore");
    }

    [Test]
    public async Task ExecuteAsync_RunnerFailure_PropagatesAsToolError()
    {
        var agents = new AgentRegistry();
        agents.Register(AgentFixtures.SubAgent("explore"));
        var runner = new FakeRunner(Result.Failure<SubAgentRunResult>("model exploded"));
        var tool = new TaskTool(agents, NullLogger<TaskTool>.Instance, runner);

        var args = TestArgs.FromPairs(("agent", "explore"), ("prompt", "hi"));
        var result = await tool.ExecuteAsync(args, CreateContext());

        await Assert.That(result.IsError).IsTrue();
        await Assert.That(result.Output).Contains("model exploded");
    }

    [Test]
    public async Task ExecuteAsync_NestingGuardActive_RefusesBeforeRunnerCall()
    {
        var agents = new AgentRegistry();
        agents.Register(AgentFixtures.SubAgent("explore"));
        var runner = new FakeRunner(Result.Success(new SubAgentRunResult("sub-1", "explore", "never", 0)), canSpawn: false);
        var tool = new TaskTool(agents, NullLogger<TaskTool>.Instance, runner);

        var args = TestArgs.FromPairs(("agent", "explore"), ("prompt", "hi"));
        var result = await tool.ExecuteAsync(args, CreateContext());

        await Assert.That(result.IsError).IsTrue();
        await Assert.That(result.Output).Contains("cannot invoke 'task'");
        await Assert.That(runner.Calls.Count).IsEqualTo(0);
    }

    [Test]
    public async Task ExecuteAsync_InvalidAgentName_ReturnsError()
    {
        var agents = new AgentRegistry();
        var tool = new TaskTool(agents, NullLogger<TaskTool>.Instance);

        // AgentName.Create lowercases and accepts any non-empty string, so use a
        // clearly invalid one — empty string triggers the failure path.
        var args = TestArgs.FromPairs(("agent", ""), ("prompt", "hi"));
        var result = await tool.ExecuteAsync(args, CreateContext());

        await Assert.That(result.IsError).IsTrue();
        await Assert.That(result.Output).Contains("Invalid agent name");
    }

    [Test]
    public async Task ExecuteAsync_NoSubAgentsRegistered_ListsEmpty()
    {
        var agents = new AgentRegistry();
        var tool = new TaskTool(agents, NullLogger<TaskTool>.Instance);

        var args = TestArgs.FromPairs(("agent", "explore"), ("prompt", "hi"));
        var result = await tool.ExecuteAsync(args, CreateContext());

        await Assert.That(result.IsError).IsTrue();
        await Assert.That(result.Output).Contains("Unknown sub-agent");
    }

    [Test]
    public async Task ExecuteAsync_MaxSteps_OverridesChildDefinition()
    {
        var agents = new AgentRegistry();
        agents.Register(AgentFixtures.SubAgent("explore"));
        var runner = new FakeRunner(Result.Success(new SubAgentRunResult("sub-1", "explore", "done", 2)));
        var tool = new TaskTool(agents, NullLogger<TaskTool>.Instance, runner);

        var args = TestArgs.FromPairs(("agent", "explore"), ("prompt", "hi"), ("max_steps", "12"));
        ToolResult result = await tool.ExecuteAsync(args, CreateContext());

        await Assert.That(result.IsError).IsFalse();
        await Assert.That(runner.Calls.Count).IsEqualTo(1);
        await Assert.That(runner.Calls[0].Agent.MaxSteps).IsEqualTo(12);
    }

    [Test]
    public async Task ExecuteAsync_Timeout_FailsWithResumeHintMetadata()
    {
        var agents = new AgentRegistry();
        agents.Register(AgentFixtures.SubAgent("explore"));
        var runner = new FakeRunner(
            Result.Failure<SubAgentRunResult>($"Sub-agent 'explore' was cancelled (session sub-7). [resume-session:sub-7]"),
            run: async ct =>
            {
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                }
                catch (OperationCanceledException)
                {
                    return Result.Failure<SubAgentRunResult>(
                        $"Sub-agent 'explore' was cancelled (session sub-7). [resume-session:sub-7]");
                }

                return Result.Failure<SubAgentRunResult>("unreachable");
            });
        var tool = new TaskTool(agents, NullLogger<TaskTool>.Instance, runner);

        var args = TestArgs.FromPairs(("agent", "explore"), ("prompt", "hi"), ("timeout_seconds", "1"));
        ToolResult result = await tool.ExecuteAsync(args, CreateContext());

        // The fake waits on the linked token; force the 1s timer by using a
        // short deadline via cancellation is not needed here — the timer owns it.
        await Assert.That(result.IsError).IsTrue();
        await Assert.That(result.Output).Contains("timed out after 1s");
        await Assert.That(result.Metadata).IsNotNull();
        var hint = (SubAgentResumeHint)result.Metadata!;
        await Assert.That(hint.SessionId).IsEqualTo("sub-7");
    }

    [Test]
    public async Task ExecuteAsync_Timeout_CancelsChildToken()
    {
        var agents = new AgentRegistry();
        agents.Register(AgentFixtures.SubAgent("explore"));
        bool sawCancel = false;
        var runner = new FakeRunner(
            Result.Failure<SubAgentRunResult>($"Sub-agent 'explore' was cancelled (session sub-8). [resume-session:sub-8]"),
            run: async ct =>
            {
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                }
                catch (OperationCanceledException)
                {
                    sawCancel = true;
                    return Result.Failure<SubAgentRunResult>(
                        $"Sub-agent 'explore' was cancelled (session sub-8). [resume-session:sub-8]");
                }

                return Result.Failure<SubAgentRunResult>("unreachable");
            });
        var tool = new TaskTool(agents, NullLogger<TaskTool>.Instance, runner);

        var args = TestArgs.FromPairs(("agent", "explore"), ("prompt", "hi"), ("timeout_seconds", "1"));
        ToolResult result = await tool.ExecuteAsync(args, CreateContext());

        await Assert.That(sawCancel).IsTrue();
        await Assert.That(result.IsError).IsTrue();
        await Assert.That(result.Output).Contains("timed out after 1s");
    }

    [Test]
    public async Task ExecutionMode_IsSequential()
    {
        var tool = new TaskTool(new AgentRegistry(), NullLogger<TaskTool>.Instance);
        await Assert.That(tool.ExecutionMode).IsEqualTo(ExecutionMode.Sequential);
    }

    [Test]
    public async Task PromptSnippet_ContainsTaskKeyword()
    {
        var tool = new TaskTool(new AgentRegistry(), NullLogger<TaskTool>.Instance);
        await Assert.That(tool.PromptSnippet).IsNotNull();
        await Assert.That(tool.PromptSnippet!).Contains("task");
    }

    [Test]
    public async Task PromptGuidelines_DescribeDelegationContract()
    {
        var tool = new TaskTool(new AgentRegistry(), NullLogger<TaskTool>.Instance);
        await Assert.That(tool.PromptGuidelines.Count).IsGreaterThan(0);
        // Guidelines must state the real contract: self-contained prompts and no
        // further nesting — they previously steered AWAY from the tool entirely.
        bool mentionsSelfContained = tool.PromptGuidelines.Any(g =>
            g.Contains("self-contained", StringComparison.OrdinalIgnoreCase));
        await Assert.That(mentionsSelfContained).IsTrue();
    }

    private sealed class FakeRunner(
        Result<SubAgentRunResult> outcome,
        bool canSpawn = true,
        Func<CancellationToken, Task<Result<SubAgentRunResult>>>? run = null) : ISubAgentRunner
    {
        public List<(AgentDefinition Agent, SubAgentRunRequest Request)> Calls { get; } = [];

        public bool CanSpawn => canSpawn;

        public Task<Result<SubAgentRunResult>> RunAsync(
            AgentDefinition agent, SubAgentRunRequest request, CancellationToken ct = default)
        {
            Calls.Add((agent, request));
            return run is null ? Task.FromResult(outcome) : run(ct);
        }
    }
}
