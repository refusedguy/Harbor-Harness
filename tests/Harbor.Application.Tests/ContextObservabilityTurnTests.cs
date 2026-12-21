using System.Diagnostics;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.Application.Agents;
using Harbor.Application.Permissions;
using Harbor.Application.Resilience;
using Harbor.Application.Sessions;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Assertions;
using TUnit.Core;
using TestSessionContext = Harbor.TestKit.TestSessionContext;

namespace Harbor.Application.Tests;

/// <summary>
///     The turn activity carries the context-observability tags the flight
///     recorder serializes. The tags are numeric metrics only; prompt text
///     never becomes a tag value.
/// </summary>
[NotInParallel]
public class ContextObservabilityTurnTests
{
    [Test]
    public async Task TurnActivity_CarriesContextMetricsAndProviderUsageWithoutPromptContent()
    {
        var stopped = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Harbor",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                lock (stopped)
                {
                    stopped.Add(activity);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);

        const string secret = "SECRET-PROMPT-CONTENT-MARKER";
        AgentDefinition agent = TestAgents.AllowAll() with { SystemPromptAppend = secret };
        var agents = new FakeAgentRegistry(agent);
        var client = new ScriptedLlmClient(
            new LlmEvent[]
            {
                TestEvents.TextDelta("0", "done"),
                TestEvents.StepFinish(usage: new Usage(100, 5, CacheReadTokens: 25)),
            });
        var loop = new AgentLoop(
            new FakeProviderRegistry(client),
            new FakeToolRegistry(new CountingTool()),
            agents,
            new SystemPromptBuilder(),
            new FakeCompactionService(),
            new TokenTracker(),
            new RetryPolicy(),
            new FakeEventBus(),
            new PermissionService(agents, NullLogger<PermissionService>.Instance),
            new MessageConverter(),
            NullLogger<AgentLoop>.Instance);

        TestSessionContext session = TestSessionContext.Create(TestMessages.User("hello"));
        Result result = await loop.RunAsync(session, agent);

        await Assert.That(result).IsSuccessful();
        Activity? turn = stopped.LastOrDefault(activity => activity.DisplayName == "Turn");
        await Assert.That(turn).IsNotNull();
        await Assert.That(turn!.GetTagItem("context.system_prompt_chars") is int).IsTrue();
        await Assert.That((int)turn.GetTagItem("context.system_prompt_chars")!).IsGreaterThan(0);
        await Assert.That((int)turn.GetTagItem("context.system_prompt_tokens_estimated")!).IsGreaterThan(0);
        await Assert.That((int)turn.GetTagItem("context.tool_definition_count")!).IsEqualTo(1);
        await Assert.That((long)turn.GetTagItem("context.tool_definition_bytes")!).IsGreaterThan(0);
        await Assert.That((int)turn.GetTagItem("context.skill_catalog_count")!).IsEqualTo(0);
        await Assert.That((int)turn.GetTagItem("context.skill_catalog_chars")!).IsEqualTo(0);
        await Assert.That((int)turn.GetTagItem("context.project_context_tokens_estimated")!).IsEqualTo(0);
        await Assert.That((int)turn.GetTagItem("context.message_history_tokens_estimated")!).IsGreaterThan(0);
        await Assert.That((long)turn.GetTagItem("context.provider_input_tokens_actual")!).IsEqualTo(125);
        await Assert.That((int)turn.GetTagItem("context.context_window")!).IsEqualTo(ScriptedLlmClient.TestModel.ContextWindow);
        await Assert.That((int)turn.GetTagItem("context.reserved_output_tokens")!).IsEqualTo(ScriptedLlmClient.TestModel.MaxOutputTokens);
        int expectedRemaining = ScriptedLlmClient.TestModel.ContextWindow
            - ScriptedLlmClient.TestModel.MaxOutputTokens
            - (int)turn.GetTagItem("context.system_prompt_tokens_estimated")!
            - (int)turn.GetTagItem("context.tool_definition_tokens_estimated")!
            - (int)turn.GetTagItem("context.message_history_tokens_estimated")!;
        await Assert.That((int)turn.GetTagItem("context.estimated_remaining_budget")!).IsEqualTo(expectedRemaining);

        foreach (KeyValuePair<string, object?> tag in turn.TagObjects)
        {
            if (tag.Value is string text)
            {
                await Assert.That(text).DoesNotContain(secret);
            }
        }
    }
}
