using System.Text;
using System.Text.Json;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Permissions;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.Application.Sessions;
using Harbor.Application.Skills;
using Harbor.Registries.Providers;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.Core.Tests;

/// <summary>
///     Deterministic measurements for the context-observability metrics:
///     character lengths, local token estimates and provider usage stay
///     separate, the synthetic 8k/16k/32k/128k profiles exercise the budget
///     arithmetic without live calls, and the committed skill fixtures remain
///     synthetic and reproducible.
/// </summary>
[NotInParallel]
public class ContextObservabilityTests
{
    private static readonly int[] Profiles = [8_192, 16_384, 32_768, 131_072];
    private static readonly HeuristicTokenEstimator Estimator = new();

    private static ModelInfo Model(int contextWindow, int maxOutputTokens = 1_024) => new(
        "test-model",
        "test",
        "Test Model",
        contextWindow,
        maxOutputTokens,
        false,
        false,
        true,
        Pricing.Unknown,
        "openai");

    private static AgentDefinition Agent(string? append = null) => new(
        AgentName.Create("code"),
        "Code",
        "Context profile agent.",
        "test-model",
        "test",
        PermissionRuleset.Default,
        MaxSteps: 10,
        SystemPromptAppend: append);

    private static ToolDescriptor Descriptor(string name, string description, JsonDocument schema, string? snippet = null) => new(
        ToolName.Create(name),
        name,
        description,
        schema,
        ExecutionMode.Parallel,
        snippet,
        []);

    private static ToolDefinition Definition(string name, string description, JsonDocument schema) =>
        new(name, description, schema);

    private static IReadOnlyList<SkillDescriptor> LoadFixtureSkills(string fixture)
    {
        string root = RepoPaths.Combine("tests", "fixtures", "skills", fixture);
        var service = new WorkspaceContextService();
        return service.LoadSkillsFromRoots(root, globalSkillsDir: null);
    }

    private static string CopySkillsFixture(string fixture)
    {
        string root = TestTempDirs.NewDirectory("context-skills");
        string workspace = Path.Combine(root, "work");
        string target = Path.Combine(workspace, ".harbor", "skills");
        string source = RepoPaths.Combine("tests", "fixtures", "skills", fixture);
        Directory.CreateDirectory(target);
        foreach (string dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(dir.Replace(source, target, StringComparison.Ordinal));
        foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            File.Copy(file, file.Replace(source, target, StringComparison.Ordinal));
        return workspace;
    }

    [Test]
    public async Task MeasureToolDefinitions_ReportsCanonicalJsonBytesAndLocalTokenEstimate()
    {
        using JsonDocument schema = JsonDocument.Parse("{}");
        ToolDefinition[] tools = [Definition("read", "Read files", schema)];
        var tracker = new TokenTracker();

        ToolDefinitionMetrics metrics = ContextObservability.MeasureToolDefinitions(tools, Estimator);

        const string canonical = """[{"name":"read","description":"Read files","input_schema":{}}]""";
        await Assert.That(metrics.Count).IsEqualTo(1);
        await Assert.That(metrics.Bytes).IsEqualTo(Encoding.UTF8.GetByteCount(canonical));
        await Assert.That(metrics.TokensEstimated).IsEqualTo(tracker.Estimate(canonical));

        ToolDefinitionMetrics empty = ContextObservability.MeasureToolDefinitions([], Estimator);
        await Assert.That(empty.Count).IsEqualTo(0);
        await Assert.That(empty.Bytes).IsEqualTo(0);
        await Assert.That(empty.TokensEstimated).IsEqualTo(0);
    }

    [Test]
    public async Task Measure_SeparatesPromptSectionsFromProviderUsage()
    {
        var tracker = new TokenTracker();
        var model = Model(32_768, 2_048);
        using JsonDocument schema = JsonDocument.Parse("""{"type":"object","properties":{"path":{"type":"string"}}}""");
        ToolDescriptor[] descriptors = [Descriptor("read", "Read files", schema, "read: Read files")];
        ToolDefinition[] definitions = [Definition("read", "Read files", schema)];
        SkillDescriptor[] skills = [new("small-skill-001", "Small fixture skill.", "/skills/small-skill-001/SKILL.md")];
        ContextFile[] contextFiles = [new("AGENTS.md", "## Conventions\nUse TUnit for tests.")];
        AgentMessage[] history = [MessageFixtures.User("Inspect the repository.")];

        string prompt = await new SystemPromptBuilder().BuildAsync(
            new SystemPromptContext(Agent(), model, descriptors, contextFiles, skills, null, "/work"));

        ContextObservabilitySnapshot snapshot = ContextObservability.Measure(
            prompt,
            definitions,
            skills,
            contextFiles,
            history,
            model,
            Estimator,
            providerInputTokensActual: 7_777);

        int expectedSkillStart = prompt.IndexOf("## Available Skills", StringComparison.Ordinal);
        int separator = prompt.IndexOf(SystemPromptBuilder.DynamicContextSeparator);
        string skillSection = prompt[expectedSkillStart..separator];
        string projectSection = prompt[(separator + 1)..];

        await Assert.That(snapshot.SystemPromptChars).IsEqualTo(prompt.Length);
        await Assert.That(snapshot.SystemPromptTokensEstimated).IsEqualTo(tracker.Estimate(prompt));
        await Assert.That(snapshot.SkillCatalogCount).IsEqualTo(1);
        await Assert.That(snapshot.SkillCatalogChars).IsEqualTo(skillSection.Length);
        await Assert.That(snapshot.SkillCatalogTokensEstimated).IsEqualTo(tracker.Estimate(skillSection));
        await Assert.That(snapshot.ProjectContextTokensEstimated).IsEqualTo(tracker.Estimate(projectSection));
        await Assert.That(snapshot.MessageHistoryTokensEstimated).IsEqualTo(tracker.EstimateTokens(history));
        await Assert.That(snapshot.ToolDefinitionCount).IsEqualTo(1);
        await Assert.That(snapshot.ProviderInputTokensActual ?? -1).IsEqualTo(7_777);
        await Assert.That(snapshot.ContextWindow).IsEqualTo(32_768);
        await Assert.That(snapshot.ReservedOutputTokens).IsEqualTo(2_048);
        int expectedRemaining = 32_768 - 2_048
            - snapshot.SystemPromptTokensEstimated
            - snapshot.ToolDefinitionTokensEstimated
            - snapshot.MessageHistoryTokensEstimated;
        await Assert.That(snapshot.EstimatedRemainingBudget ?? int.MinValue).IsEqualTo(expectedRemaining);
        await Assert.That(snapshot.SystemPromptTokensEstimated)
            .IsGreaterThan(snapshot.SkillCatalogTokensEstimated + snapshot.ProjectContextTokensEstimated)
            .Because("the skill catalog and project context are subsets of the assembled system prompt, not extra prompt cost");
    }

    [Test]
    public async Task Measure_DoesNotCopyPromptOrSkillContentIntoMetrics()
    {
        var model = Model(8_192);
        using JsonDocument schema = JsonDocument.Parse("{}");
        const string secret = "TOP-SECRET-PROMPT-MARKER";
        ContextFile[] contextFiles = [new("AGENTS.md", secret)];
        SkillDescriptor[] skills = [new("secret-skill", "description-" + secret, "/skills/secret/SKILL.md")];
        string prompt = await new SystemPromptBuilder().BuildAsync(
            new SystemPromptContext(
                Agent(secret),
                model,
                [Descriptor("read", "read", schema)],
                contextFiles,
                skills,
                null,
                "/work"));

        ContextObservabilitySnapshot snapshot = ContextObservability.Measure(
            prompt,
            [Definition("read", "read", schema)],
            skills,
            contextFiles,
            [MessageFixtures.User(secret)],
            model,
            Estimator);

        string rendered = snapshot.ToString();
        await Assert.That(rendered).Contains("SystemPromptChars");
        await Assert.That(rendered).DoesNotContain(secret);
    }

    [Test]
    public async Task SyntheticProfiles_CoverPromptToolsSkillsHistoryAndMandatoryInstructions()
    {
        var tracker = new TokenTracker();
        var builder = new SystemPromptBuilder();
        IReadOnlyList<SkillDescriptor> smallSkills = LoadFixtureSkills("skills-small");
        IReadOnlyList<SkillDescriptor> largeSkills = LoadFixtureSkills("skills-large");
        IReadOnlyList<SkillDescriptor> largeBodySkills = LoadFixtureSkills("skills-large-body");

        using JsonDocument smallSchema = JsonDocument.Parse("""{"type":"object","properties":{"path":{"type":"string"}}}""");
        ToolDescriptor[] smallDescriptors = [Descriptor("read", "Read files", smallSchema, "read: Read files")];
        ToolDefinition[] smallDefinitions = [Definition("read", "Read files", smallSchema)];
        ContextFile[] contextFiles = [new("AGENTS.md", "## Conventions\nUse TUnit for tests.")];
        AgentMessage[] firstHistory = [MessageFixtures.User("First request history.")];

        ToolDescriptor[] manyDescriptors = BuildManyDescriptors(120);
        ToolDefinition[] manyDefinitions = BuildManyDefinitions(120);

        foreach (int window in Profiles)
        {
            ModelInfo model = Model(window);
            string prompt = await builder.BuildAsync(
                new SystemPromptContext(Agent(), model, smallDescriptors, contextFiles, smallSkills, null, "/work"));
            ContextObservabilitySnapshot first = ContextObservability.Measure(
                prompt,
                smallDefinitions,
                smallSkills,
                contextFiles,
                firstHistory,
                model,
                Estimator);

            await Assert.That(first.SystemPromptChars).IsEqualTo(prompt.Length);
            await Assert.That(first.SystemPromptTokensEstimated).IsGreaterThan(0);
            await Assert.That(first.ToolDefinitionCount).IsEqualTo(1);
            await Assert.That(first.ToolDefinitionBytes).IsGreaterThan(0);
            await Assert.That(first.ToolDefinitionTokensEstimated).IsGreaterThan(0);
            await Assert.That(first.SkillCatalogCount).IsEqualTo(8);
            await Assert.That(first.SkillCatalogChars).IsGreaterThan(0);
            await Assert.That(first.SkillCatalogTokensEstimated).IsGreaterThan(0);
            await Assert.That(first.ProjectContextTokensEstimated).IsGreaterThan(0);
            await Assert.That(first.MessageHistoryTokensEstimated).IsEqualTo(tracker.EstimateTokens(firstHistory));
            await Assert.That(first.ProviderInputTokensActual is null).IsTrue()
                .Because("no provider call happened, so the actual usage field must stay absent instead of zero");
            await Assert.That(first.ContextWindow).IsEqualTo(window);
            await Assert.That(first.ReservedOutputTokens).IsEqualTo(1_024);
            await Assert.That(first.EstimatedRemainingBudget ?? int.MinValue).IsEqualTo(
                window - 1_024 - first.SystemPromptTokensEstimated - first.ToolDefinitionTokensEstimated - first.MessageHistoryTokensEstimated);
            await Assert.That(prompt).Contains("Rules: read before edit");
            await Assert.That(prompt).Contains("## Tool Use");
            await Assert.That(prompt).Contains("## Constraints");
            await Assert.That(prompt).Contains("Do not exfiltrate secrets");

            // Large static prompt: optional instructions grow the prompt but keep mandatory instructions.
            string bigPrompt = await builder.BuildAsync(
                new SystemPromptContext(
                    Agent(new string('x', 40_000)),
                    model,
                    smallDescriptors,
                    contextFiles,
                    smallSkills,
                    null,
                    "/work"));
            ContextObservabilitySnapshot largeStatic = ContextObservability.Measure(
                bigPrompt, smallDefinitions, smallSkills, contextFiles, firstHistory, model, Estimator);
            await Assert.That(largeStatic.SystemPromptChars).IsGreaterThan(40_000);
            await Assert.That(largeStatic.SystemPromptTokensEstimated).IsGreaterThan(first.SystemPromptTokensEstimated);
            await Assert.That(largeStatic.EstimatedRemainingBudget ?? int.MaxValue)
                .IsLessThan(first.EstimatedRemainingBudget ?? int.MinValue);
            await Assert.That(bigPrompt).Contains("Rules: read before edit");
            await Assert.That(bigPrompt).Contains("## Constraints");
            if (window == 8_192)
            {
                await Assert.That(largeStatic.EstimatedRemainingBudget ?? 0).IsLessThan(0)
                    .Because("an 8k window with a 40k-char static prompt cannot fit the local estimate");
            }

            // Many tool definitions.
            string manyToolsPrompt = await builder.BuildAsync(
                new SystemPromptContext(Agent(), model, manyDescriptors, contextFiles, smallSkills, null, "/work"));
            ContextObservabilitySnapshot many = ContextObservability.Measure(
                manyToolsPrompt, manyDefinitions, smallSkills, contextFiles, firstHistory, model, Estimator);
            await Assert.That(many.ToolDefinitionCount).IsEqualTo(120);
            await Assert.That(many.ToolDefinitionBytes).IsGreaterThan(first.ToolDefinitionBytes);
            await Assert.That(many.ToolDefinitionTokensEstimated).IsGreaterThan(first.ToolDefinitionTokensEstimated);
            await Assert.That(many.SystemPromptChars).IsGreaterThan(first.SystemPromptChars);
            await Assert.That(many.SystemPromptTokensEstimated).IsGreaterThan(first.SystemPromptTokensEstimated);

            // Large skill catalog (90 skills) and lazy large bodies (4 skills with ~80 lines each).
            string largeSkillsPrompt = await builder.BuildAsync(
                new SystemPromptContext(Agent(), model, smallDescriptors, contextFiles, largeSkills, null, "/work"));
            ContextObservabilitySnapshot largeCatalog = ContextObservability.Measure(
                largeSkillsPrompt, smallDefinitions, largeSkills, contextFiles, firstHistory, model, Estimator);
            await Assert.That(largeCatalog.SkillCatalogCount).IsEqualTo(90);
            await Assert.That(largeCatalog.SkillCatalogChars).IsGreaterThan(first.SkillCatalogChars);
            await Assert.That(largeCatalog.SkillCatalogTokensEstimated).IsGreaterThan(first.SkillCatalogTokensEstimated);
            await Assert.That(largeSkillsPrompt).Contains("large-skill-001");
            await Assert.That(largeSkillsPrompt).Contains("more skills omitted")
                .Because("the skill catalog is bounded per context window instead of listing all 90 entries");
            await Assert.That(largeSkillsPrompt).DoesNotContain("large-skill-090")
                .Because("the largest fixture must not blow up the first prompt");

            string largeBodyPrompt = await builder.BuildAsync(
                new SystemPromptContext(Agent(), model, smallDescriptors, contextFiles, largeBodySkills, null, "/work"));
            ContextObservabilitySnapshot largeBodies = ContextObservability.Measure(
                largeBodyPrompt, smallDefinitions, largeBodySkills, contextFiles, firstHistory, model, Estimator);
            await Assert.That(largeBodies.SkillCatalogCount).IsEqualTo(4);
            await Assert.That(largeBodyPrompt).DoesNotContain("Line 080:")
                .Because("skill bodies stay lazy; the catalog carries name, description and location only");
            long bodyBytes = TotalFixtureSkillBytes("skills-large-body");
            await Assert.That(largeBodies.SkillCatalogChars * 4).IsLessThan((int)Math.Min(bodyBytes, int.MaxValue));

            // Reserved response tokens move the remaining budget one-for-one.
            ModelInfo noReserve = Model(window, 0);
            ContextObservabilitySnapshot zeroReserve = ContextObservability.Measure(
                prompt, smallDefinitions, smallSkills, contextFiles, firstHistory, noReserve, Estimator);
            await Assert.That(zeroReserve.ReservedOutputTokens).IsEqualTo(0);
            await Assert.That((zeroReserve.EstimatedRemainingBudget ?? int.MinValue) - (first.EstimatedRemainingBudget ?? int.MinValue))
                .IsEqualTo(1_024);
        }
    }

    [Test]
    public async Task SyntheticProfiles_AfterCompaction_DoNotRetriggerEndlessCompaction()
    {
        foreach (int window in Profiles)
        {
            var tracker = new TokenTracker { ReserveTokens = 2_048 };
            ModelInfo model = Model(window);
            int threshold = window - tracker.EffectiveReserveTokens(model);
            var messages = new List<AgentMessage>();
            int index = 0;
            while (tracker.EstimateTokens(messages) <= threshold + 1_000)
            {
                messages.Add(MessageFixtures.User($"history-{index:D4}-" + new string('h', 2_400)));
                index++;
            }

            await Assert.That(tracker.ShouldCompact(messages, model)).IsTrue();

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

            int compactions = 0;
            IReadOnlyList<AgentMessage> view = messages;
            var raw = new List<AgentMessage>(messages);
            while (tracker.ShouldCompact(view, model) && compactions < 3)
            {
                compactions++;
                var result = await service.CompactAsync($"session-{window}", view, model);
                await Assert.That(result.IsSuccess).IsTrue();
                raw.Add(result.Value.SummaryMessage);
                view = CompactionPolicy.MaterializeCompactedView(raw);
            }

            await Assert.That(compactions).IsEqualTo(1)
                .Because("the materialized summary-plus-tail view must fall below the window threshold and not loop");

            ContextObservabilitySnapshot before = ContextObservability.Measure(
                "system",
                [],
                [],
                [],
                messages,
                model,
                Estimator);
            ContextObservabilitySnapshot after = ContextObservability.Measure(
                "system",
                [],
                [],
                [],
                view,
                model,
                Estimator);
            await Assert.That(after.MessageHistoryTokensEstimated).IsLessThan(before.MessageHistoryTokensEstimated);
            await Assert.That(after.EstimatedRemainingBudget ?? int.MinValue)
                .IsGreaterThan(before.EstimatedRemainingBudget ?? int.MaxValue);
        }
    }

    [Test]
    public async Task SkillFixtures_AreReproducibleSyntheticCatalogs()
    {
        await Assert.That(LoadFixtureSkills("skills-empty").Count).IsEqualTo(0);
        await Assert.That(LoadFixtureSkills("skills-small").Count).IsEqualTo(8);
        await Assert.That(LoadFixtureSkills("skills-medium").Count).IsEqualTo(40);
        await Assert.That(LoadFixtureSkills("skills-large").Count).IsEqualTo(90);
        await Assert.That(LoadFixtureSkills("skills-mixed-visibility").Count).IsEqualTo(6);
        await Assert.That(LoadFixtureSkills("skills-large-body").Count).IsEqualTo(4);

        foreach (string fixture in new[]
                 {
                     "skills-small", "skills-medium", "skills-large", "skills-mixed-visibility", "skills-large-body",
                 })
        {
            string root = RepoPaths.Combine("tests", "fixtures", "skills", fixture);
            foreach (string file in Directory.GetFiles(root, "SKILL.md", SearchOption.AllDirectories))
            {
                string text = File.ReadAllText(file);
                await Assert.That(text).DoesNotContain("api_key");
                await Assert.That(text).DoesNotContain("Bearer ");
                await Assert.That(text).DoesNotContain("sk-");
            }
        }

        string workspace = CopySkillsFixture("skills-mixed-visibility");
        string tempRoot = Path.GetDirectoryName(workspace)!;
        string home = Path.Combine(tempRoot, "home");
        string harborHome = Path.Combine(tempRoot, "harbor-home");
        Directory.CreateDirectory(Path.Combine(home, ".config", "opencode", "skills"));
        Directory.CreateDirectory(Path.Combine(home, ".agents", "skills"));
        Directory.CreateDirectory(harborHome);
        using var env = new EnvScope("HOME", "USERPROFILE", "HARBOR_HOME");
        env.Set("HOME", home);
        env.Set("USERPROFILE", home);
        env.Set("HARBOR_HOME", harborHome);

        var registry = new SkillRegistry([new SkillProvider()]);
        IReadOnlyList<SkillDescriptor> modelSkills = registry.GetSkills(workspace, SkillCaller.Model)
            .Where(skill => skill.Name.StartsWith("mixed-", StringComparison.Ordinal))
            .OrderBy(skill => skill.Name, StringComparer.Ordinal)
            .ToArray();

        await Assert.That(modelSkills.Select(skill => skill.Name).ToArray()).IsEquivalentTo(
            ["mixed-folded-description", "mixed-hidden-user", "mixed-visible-both"]);
        SkillDescriptor folded = modelSkills.Single(skill => skill.Name == "mixed-folded-description");
        await Assert.That(folded.Description).Contains("Long folded description");
    }

    private static long TotalFixtureSkillBytes(string fixture)
    {
        string root = RepoPaths.Combine("tests", "fixtures", "skills", fixture);
        long total = 0;
        foreach (string file in Directory.GetFiles(root, "*.md", SearchOption.AllDirectories))
            total += new FileInfo(file).Length;
        return total;
    }

    private static JsonDocument ManyToolSchema(int index) => JsonDocument.Parse(
        "{\"type\":\"object\",\"properties\":{\"arg_" + index
        + "\":{\"type\":\"string\",\"description\":\"Synthetic argument schema field number "
        + index + " for context measurement.\"}}}");

    private static ToolDescriptor[] BuildManyDescriptors(int count)
    {
        var descriptors = new ToolDescriptor[count];
        for (int i = 0; i < count; i++)
        {
            descriptors[i] = Descriptor(
                $"tool_{i:000}",
                $"Synthetic tool {i} used to measure a large definition table.",
                ManyToolSchema(i),
                $"tool_{i:000}: synthetic tool");
        }
        return descriptors;
    }

    private static ToolDefinition[] BuildManyDefinitions(int count)
    {
        var definitions = new ToolDefinition[count];
        for (int i = 0; i < count; i++)
        {
            definitions[i] = Definition(
                $"tool_{i:000}",
                $"Synthetic tool {i} used to measure a large definition table.",
                ManyToolSchema(i));
        }
        return definitions;
    }
}
