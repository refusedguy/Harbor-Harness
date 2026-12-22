using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.Application.Sessions;
using Harbor.TestKit;
using Microsoft.Extensions.DependencyInjection;
using TUnit.Assertions;
using TUnit.Core;

namespace Harbor.Hosting.Tests;

/// <summary>
///     Deterministic first-request metrics over the REAL composed builtin tool
///     catalog and the committed skill fixtures. This is a machine-independent
///     invariant check (counts, chars, token arithmetic and fixture ordering),
///     not a wall-clock budget; BDN latency and allocations live in
///     <c>tests/Harbor.Benchmarks/ContextFirstRequestBenchmark.cs</c>.
/// </summary>
[NotInParallel("hosting")]
public class ContextFirstRequestMetricsTests
{
    private const string ModelId = "stub-1";
    private const string ProviderName = "stub";
    private const string WorkingDirectory = "/work/harbor";

    private static string TempHarborDir() =>
        Path.Combine(Path.GetTempPath(), "harbor-hosting-tests", Guid.NewGuid().ToString("N"));

    [Test]
    public async Task RealBuiltinCatalogAndSkillFixtures_ProduceConsistentFirstRequestMetrics()
    {
        using var sp = CompositionFixtures.Compose(new HarborComposeOptions
        {
            HarborDir = TempHarborDir(),
            DefaultStorageBackend = "memory",
        });

        IReadOnlyList<ToolDescriptor> descriptors = sp.GetRequiredService<IToolRegistry>().GetAllTools();
        await Assert.That(descriptors.Count).IsEqualTo(25)
            .Because("the full composition root registers the 25 builtin tools pinned by RegistrationCompositionTests");

        var definitions = new ToolDefinition[descriptors.Count];
        for (int i = 0; i < descriptors.Count; i++)
        {
            definitions[i] = new ToolDefinition(
                descriptors[i].Name.Value,
                descriptors[i].Description,
                descriptors[i].Schema);
        }

        var model = new ModelInfo(
            ModelId,
            ProviderName,
            "Stub Model",
            131_072,
            4_096,
            false,
            false,
            true,
            Pricing.Unknown,
            "openai");
        AgentDefinition agent = AgentDefinition.CodeDefault(ModelId, ProviderName);
        ContextFile[] contextFiles =
        [
            new("AGENTS.md", new string('A', 20 * 1024)),
            new("CLAUDE.md", new string('C', 5 * 1024)),
        ];
        AgentMessage[] history =
        [
            TestMessages.User(
                "Inspect the repository and summarize the active tool catalog.",
                sessionId: "bench-first-request",
                model: ModelId),
        ];

        var builder = new SystemPromptBuilder();
        (string Fixture, int ExpectedCount)[] fixtures =
        [
            ("skills-empty", 0),
            ("skills-small", 8),
            ("skills-medium", 40),
            ("skills-large", 90),
            ("skills-large-body", 4),
        ];
        var skillCatalogChars = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach ((string fixture, int expectedCount) in fixtures)
        {
            IReadOnlyList<SkillDescriptor> skills = WorkspaceContextSource.LoadSkillsFromRoots(
                RepoPaths.Combine("tests", "fixtures", "skills", fixture),
                globalSkillsDir: null);
            await Assert.That(skills.Count).IsEqualTo(expectedCount);

            string prompt = await builder.BuildAsync(new SystemPromptContext(
                agent,
                model,
                descriptors,
                contextFiles,
                skills,
                null,
                WorkingDirectory));
            ContextObservabilitySnapshot snapshot = ContextObservability.Measure(
                prompt,
                definitions,
                skills,
                contextFiles,
                history,
                model);

            await Assert.That(snapshot.SystemPromptChars).IsEqualTo(prompt.Length);
            await Assert.That(snapshot.SystemPromptTokensEstimated).IsGreaterThan(0);
            await Assert.That(snapshot.ToolDefinitionCount).IsEqualTo(descriptors.Count);
            await Assert.That(snapshot.ToolDefinitionBytes).IsGreaterThan(0);
            await Assert.That(snapshot.ToolDefinitionTokensEstimated).IsGreaterThan(0);
            await Assert.That(snapshot.SkillCatalogCount).IsEqualTo(expectedCount);
            if (expectedCount == 0)
            {
                await Assert.That(snapshot.SkillCatalogChars).IsEqualTo(0);
                await Assert.That(snapshot.SkillCatalogTokensEstimated).IsEqualTo(0);
            }
            else
            {
                await Assert.That(snapshot.SkillCatalogChars).IsGreaterThan(0);
                await Assert.That(snapshot.SkillCatalogTokensEstimated).IsGreaterThan(0);
            }

            await Assert.That(snapshot.ProjectContextTokensEstimated).IsGreaterThan(0);
            await Assert.That(snapshot.MessageHistoryTokensEstimated).IsGreaterThan(0);
            await Assert.That(snapshot.ProviderInputTokensActual is null).IsTrue();
            await Assert.That(snapshot.ContextWindow).IsEqualTo(model.ContextWindow);
            await Assert.That(snapshot.ReservedOutputTokens).IsEqualTo(model.MaxOutputTokens);

            int expectedRemaining = model.ContextWindow - model.MaxOutputTokens
                - snapshot.SystemPromptTokensEstimated
                - snapshot.ToolDefinitionTokensEstimated
                - snapshot.MessageHistoryTokensEstimated;
            await Assert.That(snapshot.EstimatedRemainingBudget ?? int.MinValue).IsEqualTo(expectedRemaining);

            skillCatalogChars[fixture] = snapshot.SkillCatalogChars;
        }

        await Assert.That(skillCatalogChars["skills-empty"]).IsEqualTo(0);
        await Assert.That(skillCatalogChars["skills-small"]).IsGreaterThan(0);
        await Assert.That(skillCatalogChars["skills-medium"]).IsGreaterThan(skillCatalogChars["skills-small"]);
        // skills-medium and skills-large both hit the per-window catalog cap, so
        // their rendered character counts depend on the ranked subset, not on
        // the raw fixture size. Both must still exceed the uncapped small case.
        await Assert.That(skillCatalogChars["skills-large"]).IsGreaterThan(skillCatalogChars["skills-small"]);
        await Assert.That(skillCatalogChars["skills-large-body"]).IsGreaterThan(0);
        await Assert.That(skillCatalogChars["skills-large-body"]).IsLessThan(skillCatalogChars["skills-large"]);
    }
}
