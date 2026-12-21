using System.Diagnostics;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Sessions;
using Harbor.Application.Agents;
using Harbor.Logging;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;
using FakeAgentLoopBase = Harbor.TestKit.Generated.FakeAgentLoop;

namespace Harbor.App.Cli.Tests;

/// <summary>
///     Sub-agent spans inherit the parent session linkage, so the child trace
///     file can be rolled into <c>harbor trace stats</c> for its parent.
/// </summary>
[NotInParallel("telemetry")]
public class SubAgentTraceIntegrationTests
{
    private static readonly ActivitySource TestSource = new("Harbor");

    private sealed class TracingLoop : FakeAgentLoopBase
    {
        public override async Task<Result> RunAsync(
            ISessionContext session, AgentDefinition agent, CancellationToken ct = default)
        {
            using Activity? turn = TestSource.StartActivity("Turn");
            if (turn is not null)
            {
                turn.SetTag("session.id", session.Session.Id);
                turn.SetTag("turn.id", 1);
                turn.SetTag("gen_ai.request.model", agent.Model);
                turn.SetTag("turn.cost_usd", 0.25);
                turn.SetTag("tokens.in", 40);
                turn.SetTag("tokens.out", 10);
            }

            await session.AppendMessageAsync(new AssistantMessage(
                Guid.NewGuid().ToString("N"),
                session.Session.Id,
                DateTimeOffset.UtcNow,
                [new TextPart("done")],
                StopReason.Stop,
                new Usage(40, 10),
                agent.Model), ct).ConfigureAwait(false);
            return Result.Success();
        }
    }

    private static AgentDefinition SubAgent() => new(
        AgentName.Create("explore"),
        "explore",
        "explore",
        "test-model",
        "test",
        PermissionRuleset.Empty,
        20,
        IsSubAgent: true);

    [Test]
    public async Task ChildTrace_CarriesParentSessionAndSubagentId()
    {
        string root = Path.Combine(Path.GetTempPath(), "harbor-subtrace-" + Guid.NewGuid().ToString("N"));
        try
        {
            string childId;
            using (TraceRecorder.Start(root))
            {
                var runner = new SubAgentRunner(
                    new FakeSessionStore(),
                    new TracingLoop(),
                    NullLogger<SubAgentRunner>.Instance);
                Result<SubAgentRunResult> result = await runner.RunAsync(
                    SubAgent(), new SubAgentRunRequest("work", ParentSessionId: "parent-1"));
                await Assert.That(result).IsSuccessful();
                childId = result.Value.SessionId;
            }

            string path = Path.Combine(root, "traces", childId + ".jsonl");
            string[] lines = await File.ReadAllLinesAsync(path);
            JsonElement? turn = null;
            foreach (string line in lines)
            {
                using JsonDocument document = JsonDocument.Parse(line);
                if (document.RootElement.GetProperty("kind").GetString() == "turn")
                    turn = document.RootElement.Clone();
            }

            await Assert.That(turn.HasValue).IsTrue();
            JsonElement value = turn.GetValueOrDefault();
            await Assert.That(value.GetProperty("parent_session_id").GetString()).IsEqualTo("parent-1");
            await Assert.That(value.GetProperty("subagent_id").GetString()).IsEqualTo(childId);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
