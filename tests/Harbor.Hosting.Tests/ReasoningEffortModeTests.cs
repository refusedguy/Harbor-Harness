using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.TestKit;
using Microsoft.Extensions.DependencyInjection;

namespace Harbor.Hosting.Tests;

/// <summary>
///     HARBOR_REASONING_EFFORT is a composition-root opt-in: unset keeps the
///     code agent's reasoning effort null, while a valid value reaches the
///     composed code agent without touching other agents.
/// </summary>
[NotInParallel("hosting")]
public class ReasoningEffortModeTests
{
    [Test]
    public async Task Parse_AcceptsKnownEffortsAndIgnoresUnknownOrEmpty()
    {
        await Assert.That(ReasoningEffortMode.Parse("low")).IsEqualTo(ReasoningEffort.Low);
        await Assert.That(ReasoningEffortMode.Parse(" MEDIUM ")).IsEqualTo(ReasoningEffort.Medium);
        await Assert.That(ReasoningEffortMode.Parse("high")).IsEqualTo(ReasoningEffort.High);
        await Assert.That(ReasoningEffortMode.Parse("max")).IsEqualTo(ReasoningEffort.Max);
        await Assert.That(ReasoningEffortMode.Parse(null)).IsNull();
        await Assert.That(ReasoningEffortMode.Parse("")).IsNull();
        await Assert.That(ReasoningEffortMode.Parse("turbo")).IsNull();
    }

    [Test]
    public async Task Composition_WiresEffortOntoCodeAgentOnlyWhenEnvIsSet()
    {
        string root = Directory.CreateTempSubdirectory("harbor-reasoning-effort").FullName;
        try
        {
            await EnvScope.WithAsync(ReasoningEffortMode.EnvVar, null, async () =>
            {
                using ServiceProvider sp = Compose(root);
                IAgentRegistry registry = sp.GetRequiredService<IAgentRegistry>();
                await Assert.That(GetAgent(registry, "code").ReasoningEffort).IsNull();
                await Assert.That(GetAgent(registry, "plan").ReasoningEffort).IsNull();
            });

            await EnvScope.WithAsync(ReasoningEffortMode.EnvVar, "high", async () =>
            {
                using ServiceProvider sp = Compose(root);
                IAgentRegistry registry = sp.GetRequiredService<IAgentRegistry>();
                await Assert.That(GetAgent(registry, "code").ReasoningEffort).IsEqualTo(ReasoningEffort.High);
                await Assert.That(GetAgent(registry, "plan").ReasoningEffort).IsNull()
                    .Because("the opt-in targets the code agent the evals run");
            });
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static ServiceProvider Compose(string root) =>
        CompositionFixtures.Compose(new HarborComposeOptions
        {
            HarborDir = Path.Combine(root, "harbor-home"),
            DefaultStorageBackend = "memory",
        });

    private static AgentDefinition GetAgent(IAgentRegistry registry, string name)
    {
        Result<AgentDefinition> lookup = registry.GetAgent(AgentName.Create(name));
        if (lookup.IsFailure)
            throw new InvalidOperationException(lookup.Error);
        return lookup.Value;
    }
}
