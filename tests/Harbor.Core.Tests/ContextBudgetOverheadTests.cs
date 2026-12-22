using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.Application.Agents.Pipeline;
using Harbor.Application.Sessions;
using Harbor.Diagnostics;
using Harbor.Registries.Providers;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Assertions;
using TestSessionContext = Harbor.TestKit.TestSessionContext;

namespace Harbor.Core.Tests;

/// <summary>
///     Overhead-aware context budget, lazy tool exposure, and bounded skill
///     catalogs. All profiles are deterministic and use no provider calls.
/// </summary>
public class ContextBudgetOverheadTests
{
    private static readonly int[] Profiles = [8_192, 16_384, 32_768, 131_072];

    private static ModelInfo Model(int contextWindow, int maxOutputTokens = 1_024) => new(
        "test-model", "test", "Test Model", contextWindow, maxOutputTokens,
        false, false, true, Pricing.Unknown, "openai");

    private static AgentDefinition Agent(string? append = null) =>
        AgentDefinition.CodeDefault("test-model", "test") with
        {
            MaxSteps = 10,
            SystemPromptAppend = append,
        };

    private static ToolDescriptor Tool(string name, string description = "Synthetic tool.") => new(
        ToolName.Create(name),
        name,
        description,
        JsonDocument.Parse("{}"),
        ExecutionMode.Parallel,
        $"{name}: {description}",
        Array.Empty<string>());

    private static ToolDefinition Definition(string name) =>
        new(name, "Synthetic tool.", JsonDocument.Parse("{}"));

    private static IReadOnlyList<SkillDescriptor> LoadSkills(string fixture)
    {
        string root = RepoPaths.Combine("tests", "fixtures", "skills", fixture);
        return new WorkspaceContextService().LoadSkillsFromRoots(root, globalSkillsDir: null);
    }

    [Test]
    public async Task ComputeBudget_ChargesFixedOverheadAndReservesOutputAcrossProfiles()
    {
        var tracker = new TokenTracker();
        const int fixedOverhead = 1_000;

        foreach (int window in Profiles)
        {
            ModelInfo model = Model(window);
            ContextBudgetPlan plan = ContextObservability.ComputeBudget(
                model, fixedOverhead, tracker.ReserveTokens, messageHistoryTokens: 100);

            await Assert.That(plan.ContextWindow).IsEqualTo(window);
            await Assert.That(plan.ReservedOutputTokens).IsEqualTo(1_024);
            await Assert.That(plan.FixedOverheadTokens).IsEqualTo(fixedOverhead);
            await Assert.That(plan.AvailableInputTokens).IsEqualTo(window - 1_024 - fixedOverhead);
            await Assert.That(plan.FitsWithEmptyHistory).IsTrue();
            await Assert.That(plan.SafetyReserveTokens).IsGreaterThan(0);
            await Assert.That(plan.HistoryBudgetTokens).IsGreaterThan(0);
            await Assert.That(plan.HistoryBudgetTokens).IsLessThanOrEqualTo(plan.AvailableInputTokens);
            await Assert.That(plan.RemainingBudgetTokens)
                .IsEqualTo(plan.AvailableInputTokens - 100);

            ContextBudgetPlan moreOverhead = ContextObservability.ComputeBudget(
                model, fixedOverhead + 500, tracker.ReserveTokens);
            await Assert.That(moreOverhead.HistoryBudgetTokens)
                .IsLessThan(plan.HistoryBudgetTokens)
                .Because("fixed prompt/tool overhead consumes history budget one-for-one");

            ContextBudgetPlan noOutputReserve = ContextObservability.ComputeBudget(
                Model(window, maxOutputTokens: 0), fixedOverhead, tracker.ReserveTokens);
            await Assert.That(noOutputReserve.ReservedOutputTokens).IsEqualTo(0);
            await Assert.That(noOutputReserve.AvailableInputTokens)
                .IsEqualTo(window - fixedOverhead);
        }
    }

    [Test]
    public async Task OverheadAwareVerdict_TripsWhenOnlyCombinedContextExceedsThreshold()
    {
        var tracker = new TokenTracker();
        ModelInfo model = Model(32_768);
        const int fixedOverhead = 5_000;
        int historyBudget = ContextObservability.ComputeBudget(
            model, fixedOverhead, tracker.ReserveTokens).HistoryBudgetTokens;

        var history = new List<AgentMessage>
        {
            MessageFixtures.User(new string('h', 4 * (historyBudget - 90))),
        };
        int estimated = tracker.EstimateTokens(history);
        await Assert.That(estimated).IsGreaterThan(historyBudget);
        await Assert.That(tracker.ShouldCompact(history, model)).IsFalse()
            .Because("history alone is below the legacy threshold; the fixed overhead is what pushes the request over");
        await Assert.That(tracker.ShouldCompact(history, model, fixedOverhead)).IsTrue();

        ContextObservabilitySnapshot snapshot = ContextObservability.Measure(
            new string('s', 8_000),
            [Definition("read")],
            [],
            [],
            history,
            model);
        await Assert.That(snapshot.SystemPromptTokensEstimated + snapshot.ToolDefinitionTokensEstimated)
            .IsGreaterThan(0);
        await Assert.That(ContextObservability.FixedOverheadTokens(snapshot))
            .IsEqualTo(snapshot.SystemPromptTokensEstimated + snapshot.ToolDefinitionTokensEstimated);
        await Assert.That(snapshot.ProviderInputTokensActual is null).IsTrue()
            .Because("no provider call happened; local estimates never become actual usage");
    }

    [Test]
    public async Task FirstPromptOverflow_WhenOverheadAloneFillsWindow_DoesNotTriggerPointlessCompaction()
    {
        var tracker = new TokenTracker();
        ModelInfo model = Model(8_192);
        var history = new List<AgentMessage> { MessageFixtures.User("hello") };

        ContextBudgetPlan plan = ContextObservability.ComputeBudget(
            model, fixedOverheadTokens: 8_000, tracker.ReserveTokens, messageHistoryTokens: 110);

        await Assert.That(plan.FitsWithEmptyHistory).IsFalse();
        await Assert.That(plan.CanCompactHistory).IsFalse();
        await Assert.That(plan.AvailableInputTokens).IsLessThanOrEqualTo(0);
        await Assert.That(plan.RemainingBudgetTokens).IsLessThan(0);
        await Assert.That(tracker.ShouldCompact(history, model, fixedOverheadTokens: 8_000)).IsFalse()
            .Because("compaction cannot shrink prompt and tool overhead, so retrying it would loop");
    }

    [Test]
    public async Task CompactionWithOverhead_CutsTailToFitAndDoesNotRetriggerAcrossProfiles()
    {
        foreach (int window in Profiles)
        {
            var tracker = new TokenTracker { ReserveTokens = 2_048 };
            ModelInfo model = Model(window);
            const int overhead = 1_200;
            int historyBudget = ContextObservability.ComputeBudget(
                model, overhead, tracker.ReserveTokens).HistoryBudgetTokens;

            var messages = new List<AgentMessage>();
            int index = 0;
            while (tracker.EstimateTokens(messages) <= historyBudget + 1_500)
            {
                messages.Add(MessageFixtures.User($"history-{index:D4}-" + new string('h', 2_400)));
                index++;
            }

            await Assert.That(tracker.ShouldCompact(messages, model, overhead)).IsTrue();
            await Assert.That(tracker.ShouldCompact(messages, model)).IsFalse()
                .Because("the legacy history-only threshold is higher than the overhead-aware budget");

            const string summary = "## Goal\nContinue the deterministic profile.\n\n## Progress\n- compacted once\n";
            var client = new ScriptedLlmClient(
                model,
                new LlmEvent[]
                {
                    TestEvents.TextDelta("0", summary),
                    TestEvents.StepFinish(usage: new Usage(0, 50)),
                });
            var providers = new ProviderRegistry();
            providers.Register(ProviderId.Create("test"), () => client);
            var service = new CompactionService(
                tracker,
                providers,
                NullLogger<CompactionService>.Instance,
                keepRecentTokens: 400,
                tailTurns: 0);

            var result = await service.CompactAsync($"session-{window}", messages, model, overhead);
            await Assert.That(result.IsSuccess).IsTrue();

            var raw = new List<AgentMessage>(messages) { result.Value.SummaryMessage };
            IReadOnlyList<AgentMessage> view = CompactionPolicy.MaterializeCompactedView(raw);
            await Assert.That(tracker.EstimateTokens(view)).IsLessThan(tracker.EstimateTokens(messages));
            await Assert.That(tracker.ShouldCompact(view, model, overhead)).IsFalse()
                .Because("the compacted view must fit the overhead-aware budget and not compact again");
        }
    }

    private sealed class HugeSummaryCompactionService : IContextBudgetCompactionService
    {
        public int Calls { get; private set; }

        public bool ShouldCompact(IReadOnlyList<AgentMessage> messages, ModelInfo model) => true;

        public bool ShouldCompact(IReadOnlyList<AgentMessage> messages, ModelInfo model, int fixedOverheadTokens) => true;

        public Task<Result<CompactionResult>> CompactAsync(
            string sessionId,
            IReadOnlyList<AgentMessage> messages,
            ModelInfo model,
            CancellationToken ct = default) =>
            CompactAsync(sessionId, messages, model, 0, ct);

        public Task<Result<CompactionResult>> CompactAsync(
            string sessionId,
            IReadOnlyList<AgentMessage> messages,
            ModelInfo model,
            int fixedOverheadTokens,
            CancellationToken ct = default)
        {
            Calls++;
            string? firstKept = messages.Count > 0 ? messages[^1].Id : null;
            AssistantMessage summary = MessageFixtures.Summary(new string('s', 12_000), firstKept);
            return Task.FromResult(Result.Success(new CompactionResult(
                "huge summary",
                Math.Max(0, messages.Count - 1),
                1,
                TimeSpan.Zero,
                summary)));
        }
    }

    [Test]
    public async Task CompactionStillOverBudget_EngagesFallbackInsteadOfRecompactingForever()
    {
        var tracker = new TokenTracker { ReserveTokens = 2_048 };
        ModelInfo model = Model(8_192);
        var messages = new List<AgentMessage>();
        for (int i = 0; i < 6; i++)
        {
            messages.Add(MessageFixtures.User($"message-{i}-" + new string('m', 360)));
        }

        var session = new TestSessionContext(
            Session.Create("/tmp/harbor-overhead-fallback", "code", "test", "test-model"),
            messages);
        var service = new HugeSummaryCompactionService();
        var behavior = new CompactionBehavior(
            service, tracker, new FakeEventBus(), NullMetrics.Instance, NullLogger.Instance);

        CompactionOutcome outcome = await behavior.BeforeTurnAsync(
            session,
            session.Messages,
            model,
            truncationFallback: false,
            CancellationToken.None,
            turn: 1,
            fixedOverheadTokens: 6_000);

        await Assert.That(service.Calls).IsEqualTo(1);
        await Assert.That(outcome.TruncationFallback).IsTrue()
            .Because("after one compaction the view still exceeds the overhead-aware budget, so strict truncation must end the loop");
    }

    [Test]
    public async Task MandatoryInstructions_SurviveLargeOverheadAndBoundedCatalogs()
    {
        var tracker = new TokenTracker();
        var builder = new SystemPromptBuilder();
        IReadOnlyList<SkillDescriptor> large = LoadSkills("skills-large");
        ContextFile[] contextFiles = [new("AGENTS.md", "## Conventions\nUse TUnit for tests.")];
        ToolDescriptor[] tools = [Tool("read", "Read files"), Tool("bash", "Run commands")];

        foreach (int window in Profiles)
        {
            ModelInfo model = Model(window);
            string prompt = await builder.BuildAsync(new SystemPromptContext(
                Agent(new string('x', 2_000)),
                model,
                tools,
                contextFiles,
                large,
                null,
                "/work"));
            await Assert.That(prompt).Contains("Rules: read before edit");
            await Assert.That(prompt).Contains("## Tool Use");
            await Assert.That(prompt).Contains("## Constraints");
            await Assert.That(prompt).Contains("Do not exfiltrate secrets");
            await Assert.That(prompt).Contains("more skills omitted");

            ContextObservabilitySnapshot snapshot = ContextObservability.Measure(
                prompt, [Definition("read")], large, contextFiles,
                [MessageFixtures.User("first request")], model);
            await Assert.That(snapshot.EstimatedRemainingBudget ?? int.MinValue)
                .IsGreaterThan(0)
                .Because("bounded catalogs and compact tools leave room for the first request even on 8k");
        }
    }

    [Test]
    public async Task ToolExposurePolicy_KeepsBaselineActive_SelectsTopNAndIsStable()
    {
        ToolDescriptor[] baseline =
        [
            Tool("read"), Tool("write"), Tool("edit"), Tool("patch"), Tool("bash"),
            Tool("glob"), Tool("grep"), Tool("ls"), Tool("skill"), Tool("spill_read"),
            Tool("ask_user_question"), Tool("goal"),
        ];
        ToolDescriptor[] specialized =
        [
            Tool("mcp_alpha"), Tool("mcp_beta"), Tool("custom_tool"),
            Tool("notebook"), Tool("lsp"), Tool("tree"), Tool("ripgrep"),
            Tool("webfetch"), Tool("task"), Tool("session_read"), Tool("session_steer"),
        ];
        ToolDescriptor[] all = [.. baseline, .. specialized];
        var settings = new ToolExposureSettings { MaxSpecializedTools = 5 };

        ToolExposurePlan plan = ToolExposurePolicy.BuildPlan(all, settings);

        string[] activeNames = plan.ActiveTools.Select(t => t.Name.Value).ToArray();
        string[] deferredNames = plan.DeferredTools.Select(t => t.Name.Value).ToArray();
        foreach (ToolDescriptor tool in baseline)
        {
            await Assert.That(activeNames).Contains(tool.Name.Value)
                .Because("baseline tools stay available regardless of the specialized cap");
        }

        await Assert.That(activeNames).Contains("session_read");
        await Assert.That(activeNames).Contains("session_steer");
        await Assert.That(activeNames).Contains("task");
        await Assert.That(activeNames).Contains("webfetch");
        await Assert.That(activeNames).Contains("ripgrep");
        await Assert.That(activeNames).DoesNotContain("mcp_alpha")
            .Because("MCP tools rank last and stay deferred when the specialized cap is full");
        await Assert.That(activeNames.Length).IsEqualTo(baseline.Length + 5);
        await Assert.That(deferredNames.Length).IsEqualTo(specialized.Length - 5);
        await Assert.That(activeNames.SequenceEqual(activeNames.OrderBy(n => n, StringComparer.Ordinal))).IsTrue()
            .Because("the active table has a stable deterministic order");

        ToolDescriptor[] reversed = all.Reverse().ToArray();
        ToolExposurePlan reversedPlan = ToolExposurePolicy.BuildPlan(reversed, settings);
        await Assert.That(reversedPlan.ActiveTools.Select(t => t.Name.Value).ToArray().SequenceEqual(activeNames)).IsTrue();
        await Assert.That(reversedPlan.DeferredTools.Select(t => t.Name.Value).ToArray().SequenceEqual(deferredNames)).IsTrue();

        ToolExposurePlan withLoad = ToolExposurePolicy.BuildPlan(all,
            new ToolExposureSettings { MaxSpecializedTools = 5, AlwaysLoad = ["mcp_alpha"] });
        await Assert.That(withLoad.ActiveTools.Select(t => t.Name.Value)).Contains("mcp_alpha");
        await Assert.That(withLoad.DeferredTools.Select(t => t.Name.Value)).DoesNotContain("mcp_alpha");

        ToolExposurePlan noSpecialized = ToolExposurePolicy.BuildPlan(all,
            new ToolExposureSettings { MaxSpecializedTools = 0 });
        await Assert.That(noSpecialized.ActiveTools.Select(t => t.Name.Value).ToArray())
            .IsEquivalentTo(baseline.Select(t => t.Name.Value).ToArray());
        await Assert.That(noSpecialized.DeferredTools.Count).IsEqualTo(specialized.Length);

        ToolExposurePlan disabled = ToolExposurePolicy.BuildPlan(all, ToolExposureSettings.Disabled);
        await Assert.That(disabled.ActiveTools.Count).IsEqualTo(all.Length);
        await Assert.That(disabled.DeferredTools.Count).IsEqualTo(0);

        ToolExposureSettings parsed = ToolExposureSettings.Parse("off", "3", "mcp_alpha, webfetch");
        await Assert.That(parsed.LazyToolsEnabled).IsFalse();
        await Assert.That(parsed.MaxSpecializedTools).IsEqualTo(3);
        await Assert.That(parsed.AlwaysLoad).IsEquivalentTo(new[] { "mcp_alpha", "webfetch" });
        ToolExposureSettings badMax = ToolExposureSettings.Parse(null, "not-a-number", null);
        await Assert.That(badMax.MaxSpecializedTools).IsEqualTo(ToolExposureSettings.DefaultMaxSpecializedTools);
        ToolExposureSettings blank = ToolExposureSettings.Parse(null, null, null);
        await Assert.That(ReferenceEquals(blank, ToolExposureSettings.Default)).IsTrue();
    }

    [Test]
    public async Task DefaultToolExposure_PinsInteractiveBaselineAndDefersOnlySpecializedTools()
    {
        ToolDescriptor[] all =
        [
            Tool("read"), Tool("write"), Tool("edit"), Tool("patch"), Tool("bash"),
            Tool("glob"), Tool("grep"), Tool("ls"), Tool("skill"), Tool("spill_read"),
            Tool("ask_user_question"), Tool("goal"),
            Tool("task"), Tool("webfetch"), Tool("ripgrep"), Tool("tree"), Tool("lsp"),
            Tool("notebook"), Tool("session_read"), Tool("session_steer"),
            Tool("harbor_inspect"), Tool("plugin_manager"),
            Tool("mcp"), Tool("mcp_prompt"), Tool("read_mcp_resource"),
            Tool("mcp_alpha"), Tool("mcp_beta"),
        ];

        ToolExposurePlan plan = ToolExposurePolicy.BuildPlan(all, ToolExposureSettings.Default);
        string[] active = plan.ActiveTools.Select(t => t.Name.Value).ToArray();
        string[] deferred = plan.DeferredTools.Select(t => t.Name.Value).ToArray();

        foreach (string baseline in new[]
                 {
                     "read", "write", "edit", "patch", "bash", "glob", "grep", "ls",
                     "skill", "spill_read", "ask_user_question", "goal",
                 })
        {
            await Assert.That(active).Contains(baseline)
                .Because("interactive and workspace baseline tools stay active by default");
        }

        await Assert.That(active).Contains("task");
        await Assert.That(active).Contains("webfetch");
        await Assert.That(active).Contains("session_read");
        await Assert.That(active).Contains("session_steer");
        await Assert.That(active.Length).IsEqualTo(20)
            .Because("12 baseline tools plus the default top-8 specialized set");
        await Assert.That(active.SequenceEqual(active.OrderBy(n => n, StringComparer.Ordinal))).IsTrue();
        await Assert.That(deferred).IsEquivalentTo(
            new[] { "harbor_inspect", "mcp", "mcp_alpha", "mcp_beta", "mcp_prompt", "plugin_manager", "read_mcp_resource" });
        await Assert.That(ToolExposurePolicy.IsBaseline("ask_user_question")).IsTrue();
        await Assert.That(ToolExposurePolicy.IsBaseline("goal")).IsTrue();
    }

    [Test]
    public async Task DeferredCatalog_IsCompactBoundedAndOnlyRenderedWhenNonEmpty()
    {
        var builder = new SystemPromptBuilder();
        ModelInfo model = Model(8_192);
        ToolDescriptor[] deferred = Enumerable.Range(0, 40)
            .Select(i => Tool($"deferred_{i:D3}", "Deferred specialized tool description."))
            .ToArray();

        string prompt = await builder.BuildAsync(new SystemPromptContext(
            Agent(),
            model,
            [Tool("read", "Read files")],
            [],
            [],
            null,
            "/work") { DeferredTools = deferred });

        await Assert.That(prompt).Contains("## Available Tools");
        await Assert.That(prompt).Contains("`read`: read: Read files");
        await Assert.That(prompt).Contains("## Deferred Tools");
        await Assert.That(prompt).Contains("`deferred_023`");
        await Assert.That(prompt).DoesNotContain("`deferred_024`");
        await Assert.That(prompt).Contains("... and 16 more deferred tools not shown.");
        await Assert.That(prompt).Contains("not callable in this session");
        ContextObservabilitySnapshot boundedSnapshot = ContextObservability.Measure(
            prompt,
            [Definition("read")],
            [],
            [],
            [MessageFixtures.User("first request")],
            model);
        await Assert.That(boundedSnapshot.EstimatedRemainingBudget ?? int.MinValue).IsGreaterThan(0)
            .Because("a bounded deferred catalog cannot blow up the first prompt on an 8k window");

        string noDeferred = await builder.BuildAsync(new SystemPromptContext(
            Agent(), model, [Tool("read", "Read files")], [], [], null, "/work"));
        await Assert.That(noDeferred).DoesNotContain("## Deferred Tools");
    }

    [Test]
    public async Task SkillFixtures_AreBoundedLazyAndSmallEnoughForFirstPrompt()
    {
        var builder = new SystemPromptBuilder();
        IReadOnlyList<SkillDescriptor> empty = LoadSkills("skills-empty");
        IReadOnlyList<SkillDescriptor> small = LoadSkills("skills-small");
        IReadOnlyList<SkillDescriptor> medium = LoadSkills("skills-medium");
        IReadOnlyList<SkillDescriptor> large = LoadSkills("skills-large");
        IReadOnlyList<SkillDescriptor> mixed = LoadSkills("skills-mixed-visibility");
        IReadOnlyList<SkillDescriptor> largeBody = LoadSkills("skills-large-body");

        await Assert.That(empty.Count).IsEqualTo(0);
        await Assert.That(small.Count).IsEqualTo(8);
        await Assert.That(medium.Count).IsEqualTo(40);
        await Assert.That(large.Count).IsEqualTo(90);
        await Assert.That(mixed.Count).IsEqualTo(6);
        await Assert.That(largeBody.Count).IsEqualTo(4);

        (string Fixture, IReadOnlyList<SkillDescriptor> Skills)[] fixtures =
        [
            ("skills-empty", empty),
            ("skills-small", small),
            ("skills-medium", medium),
            ("skills-large", large),
            ("skills-mixed-visibility", mixed),
            ("skills-large-body", largeBody),
        ];

        ToolDescriptor read = Tool("read", "Read files");
        foreach (int window in Profiles)
        {
            ModelInfo model = Model(window);
            int maxEntries = SkillCatalogPolicy.MaxEntriesForWindow(window);
            foreach ((string fixture, IReadOnlyList<SkillDescriptor> skills) in fixtures)
            {
                string prompt = await builder.BuildAsync(new SystemPromptContext(
                    Agent(), model, [read], [], skills, null, "/work"));
                ContextObservabilitySnapshot snapshot = ContextObservability.Measure(
                    prompt,
                    [Definition("read")],
                    skills,
                    [],
                    [MessageFixtures.User("first request")],
                    model);

                await Assert.That(snapshot.SkillCatalogCount).IsEqualTo(skills.Count);
                if (skills.Count == 0)
                {
                    await Assert.That(prompt).DoesNotContain("## Available Skills");
                    continue;
                }

                await Assert.That(prompt).Contains("## Available Skills");
                await Assert.That(prompt).Contains("<available_skills>");
                await Assert.That(snapshot.SkillCatalogTokensEstimated)
                    .IsLessThan(2_500)
                    .Because($"the catalog for {fixture} is bounded and must stay compact at {window}");
                if (skills.Count > maxEntries)
                {
                    await Assert.That(prompt).Contains("more skills omitted");
                    await Assert.That(skills.Skip(maxEntries).Any(s => prompt.Contains($"name=\"{s.Name}\"")))
                        .IsFalse();
                }

                await Assert.That(snapshot.EstimatedRemainingBudget ?? int.MinValue).IsGreaterThan(0)
                    .Because($"the bounded catalog for {fixture} cannot blow up the first prompt at {window}");
            }
        }

        ModelInfo smallModel = Model(8_192);
        string largePrompt = await builder.BuildAsync(new SystemPromptContext(
            Agent(), smallModel, [read], [], large, null, "/work"));
        await Assert.That(largePrompt).Contains("large-skill-001");
        await Assert.That(largePrompt).DoesNotContain("large-skill-090");

        string bodyPrompt = await builder.BuildAsync(new SystemPromptContext(
            Agent(), smallModel, [read], [], largeBody, null, "/work"));
        await Assert.That(bodyPrompt).DoesNotContain("Line 080:")
            .Because("skill bodies stay lazy; only metadata enters the catalog");
        long bodyBytes = 0;
        string bodyRoot = RepoPaths.Combine("tests", "fixtures", "skills", "skills-large-body");
        foreach (string file in Directory.GetFiles(bodyRoot, "*.md", SearchOption.AllDirectories))
        {
            bodyBytes += new FileInfo(file).Length;
        }

        await Assert.That(bodyPrompt.Length * 4).IsLessThan((int)Math.Min(bodyBytes, int.MaxValue));
    }
}
