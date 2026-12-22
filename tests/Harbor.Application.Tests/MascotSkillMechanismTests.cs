using System.Text.Json;
using Harbor.Abstractions.Filesystem;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.Application.Sessions;
using Harbor.Application.Skills;
using Harbor.TestKit;
using Harbor.Tools.Builtin;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Assertions;

namespace Harbor.Application.Tests;

/// <summary>
///     Built-in mascot-maker mechanism: seed visibility through the registry and
///     prompt catalog, cache refresh when seeding rewrites a skill file, trigger
///     phrase preservation in the description budget, and small-window ranking.
/// </summary>
[NotInParallel]
public sealed class MascotSkillMechanismTests
{
    [Test]
    public async Task SeededMascotMaker_IsOfferedResolvedAndRendered()
    {
        string root = Directory.CreateTempSubdirectory("harbor-mascot-mechanism").FullName;
        string? previousHome = Environment.GetEnvironmentVariable(HarborPaths.HarborHomeVariable);
        string harborHome = Path.Combine(root, "home");
        string workdir = Path.Combine(root, "work");
        try
        {
            Directory.CreateDirectory(harborHome);
            Directory.CreateDirectory(workdir);
            Environment.SetEnvironmentVariable(HarborPaths.HarborHomeVariable, harborHome);
            WorkspaceContextSource.Invalidate(workdir);

            int written = BuiltinSkills.SeedGlobalSkills(Path.Combine(harborHome, "skills"));
            await Assert.That(written).IsGreaterThanOrEqualTo(1);

            var provider = new SkillProvider();
            var registry = new SkillRegistry([provider], SkillPolicyMatrix.Empty);
            IReadOnlyList<SkillDescriptor> skills = registry.GetSkills(workdir, SkillCaller.Model, "code");

            SkillDescriptor? mascot = Find(skills, "mascot-maker");
            await Assert.That(mascot).IsNotNull();
            await Assert.That(mascot!.Description).Contains("mascot");
            await Assert.That(registry.ResolveForCall(workdir, "mascot-maker", SkillCaller.Model, "code").IsSuccess)
                .IsTrue();

            string? body = provider.ReadSkill(workdir, "mascot-maker");
            await Assert.That(body).IsNotNull();
            string skillBody = body!;

            var skillTool = new SkillTool(
                null,
                NullLogger<SkillTool>.Instance,
                Path.Combine(workdir, ".harbor", "skills"),
                Path.Combine(harborHome, "skills"),
                registry);
            JsonElement args = JsonDocument.Parse("""{"name":"mascot-maker"}""").RootElement;
            ToolResult toolResult = await skillTool.ExecuteAsync(args, TestToolContext.Create(agent: "code"));

            await Assert.That(toolResult).HasSucceeded();
            await Assert.That(toolResult.Output).StartsWith(skillBody);
            await Assert.That(toolResult.Output).Contains("Execution reminder");
            await Assert.That(toolResult.Output).DoesNotContain("truncated");

            ModelInfo model = new(
                "test-model", "test", "Test Model", 200_000, 4_096,
                false, false, true, Pricing.Unknown, "openai");
            var descriptor = new ToolDescriptor(
                skillTool.Name,
                skillTool.DisplayName,
                skillTool.Description,
                skillTool.ParameterSchema,
                skillTool.ExecutionMode,
                skillTool.PromptSnippet,
                skillTool.PromptGuidelines);
            string prompt = await new SystemPromptBuilder().BuildAsync(new SystemPromptContext(
                TestAgents.AllowAll(), model, [descriptor], [], skills, null, workdir));

            await Assert.That(prompt).Contains("<skill name=\"mascot-maker\"");
            await Assert.That(prompt).Contains(mascot!.Description);
            await Assert.That(prompt).Contains("immediately");
            await Assert.That(prompt).Contains("do not inspect repo source");
        }
        finally
        {
            WorkspaceContextSource.Invalidate(workdir);
            Environment.SetEnvironmentVariable(HarborPaths.HarborHomeVariable, previousHome);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Test]
    public async Task SeedingAfterCachedLoad_RefreshesTheStaleSkillDescription()
    {
        string root = Directory.CreateTempSubdirectory("harbor-mascot-cache").FullName;
        string? previousHome = Environment.GetEnvironmentVariable(HarborPaths.HarborHomeVariable);
        string harborHome = Path.Combine(root, "home");
        string workdir = Path.Combine(root, "work");
        try
        {
            string skillsDir = Path.Combine(harborHome, "skills");
            string mascotDir = Path.Combine(skillsDir, "mascot-maker");
            Directory.CreateDirectory(mascotDir);
            Directory.CreateDirectory(workdir);
            File.WriteAllText(
                Path.Combine(mascotDir, "SKILL.md"),
                "---\nname: mascot-maker\ndescription: stale sentinel\n---\nstale body\n");
            DateTime skillsDirMtime = Directory.GetLastWriteTimeUtc(skillsDir);

            Environment.SetEnvironmentVariable(HarborPaths.HarborHomeVariable, harborHome);
            WorkspaceContextSource.Invalidate(workdir);

            var provider = new SkillProvider();
            IReadOnlyList<SkillDescriptor> before = provider.GetSkills(workdir);
            SkillDescriptor? stale = Find(before, "mascot-maker");
            await Assert.That(stale).IsNotNull();
            await Assert.That(stale!.Description).Contains("stale sentinel");

            int written = BuiltinSkills.SeedGlobalSkills(skillsDir);
            await Assert.That(written).IsEqualTo(1);
            Directory.SetLastWriteTimeUtc(skillsDir, skillsDirMtime);

            var (_, after) = WorkspaceContextSource.GetOrLoadCached(workdir);
            SkillDescriptor? refreshed = Find(after, "mascot-maker");
            await Assert.That(refreshed).IsNotNull();
            await Assert.That(refreshed!.Description).DoesNotContain("stale sentinel");
            await Assert.That(refreshed!.Description).Contains("mascot");

            IReadOnlyList<SkillDescriptor> viaProvider = provider.GetSkills(workdir);
            SkillDescriptor? providerMascot = Find(viaProvider, "mascot-maker");
            await Assert.That(providerMascot).IsNotNull();
            await Assert.That(providerMascot!.Description).DoesNotContain("stale sentinel");
            await Assert.That(providerMascot!.Description).Contains("mascot");

            var registry = new SkillRegistry([provider]);
            IReadOnlyList<SkillDescriptor> skills = registry.GetSkills(workdir, SkillCaller.Model, "code");
            SkillDescriptor? registryMascot = Find(skills, "mascot-maker");
            await Assert.That(registryMascot).IsNotNull();
            await Assert.That(registryMascot!.Description).DoesNotContain("stale sentinel");
            await Assert.That(registryMascot!.Description).Contains("mascot");
            await Assert.That(registry.ResolveForCall(workdir, "mascot-maker", SkillCaller.Model, "code").IsSuccess)
                .IsTrue();
        }
        finally
        {
            WorkspaceContextSource.Invalidate(workdir);
            Environment.SetEnvironmentVariable(HarborPaths.HarborHomeVariable, previousHome);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Test]
    public async Task ChangedHarborHome_InvalidatesCachedSkillRoots()
    {
        string root = Directory.CreateTempSubdirectory("harbor-mascot-home-switch").FullName;
        string? previousHome = Environment.GetEnvironmentVariable(HarborPaths.HarborHomeVariable);
        string homeA = Path.Combine(root, "home-a");
        string homeB = Path.Combine(root, "home-b");
        string workdir = Path.Combine(root, "work");
        try
        {
            string skillsA = Path.Combine(homeA, "skills");
            string skillDirA = Path.Combine(skillsA, "home-a-only-skill");
            Directory.CreateDirectory(skillDirA);
            Directory.CreateDirectory(workdir);
            File.WriteAllText(
                Path.Combine(skillDirA, "SKILL.md"),
                "---\nname: home-a-only-skill\ndescription: from home A\n---\nbody A\n");

            string skillsB = Path.Combine(homeB, "skills");
            string skillDirB = Path.Combine(skillsB, "mascot-maker");
            Directory.CreateDirectory(skillDirB);
            File.WriteAllText(
                Path.Combine(skillDirB, "SKILL.md"),
                "---\nname: mascot-maker\ndescription: from home B mascot\n---\nbody B\n");

            Directory.SetLastWriteTimeUtc(skillsB, Directory.GetLastWriteTimeUtc(skillsA));

            Environment.SetEnvironmentVariable(HarborPaths.HarborHomeVariable, homeA);
            WorkspaceContextSource.Invalidate(workdir);
            var (_, fromA) = WorkspaceContextSource.GetOrLoadCached(workdir);
            await Assert.That(Find(fromA, "home-a-only-skill")).IsNotNull();
            await Assert.That(Find(fromA, "mascot-maker")).IsNull();

            Environment.SetEnvironmentVariable(HarborPaths.HarborHomeVariable, homeB);
            var (_, fromB) = WorkspaceContextSource.GetOrLoadCached(workdir);
            await Assert.That(Find(fromB, "mascot-maker")).IsNotNull();
            await Assert.That(Find(fromB, "home-a-only-skill")).IsNull();
        }
        finally
        {
            WorkspaceContextSource.Invalidate(workdir);
            Environment.SetEnvironmentVariable(HarborPaths.HarborHomeVariable, previousHome);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Test]
    public async Task SystemPromptBuilder_KeepsTriggerPhrasesWithinDescriptionBudget()
    {
        string description = new string('x', 100)
            + " make me a mascot / сделай се маскота бро "
            + new string('y', 100);
        var descriptor = new SkillDescriptor("mascot-maker", description, "/skills/mascot-maker/SKILL.md");
        ModelInfo model = new(
            "test-model", "test", "Test Model", 200_000, 4_096,
            false, false, true, Pricing.Unknown, "openai");

        string prompt = await new SystemPromptBuilder().BuildAsync(new SystemPromptContext(
            TestAgents.AllowAll(), model, [], [], [descriptor], null, "/work"));

        await Assert.That(prompt).Contains("<skill name=\"mascot-maker\"");
        await Assert.That(prompt).Contains("make me a mascot");
        await Assert.That(prompt).Contains("сделай се маскота бро");
        await Assert.That(prompt).Contains("…");
    }

    [Test]
    public async Task SystemPromptBuilder_SmallWindow_IncludesMascotMakerDespiteEntryCap()
    {
        var skills = new List<SkillDescriptor>();
        for (int i = 0; i < 20; i++)
        {
            skills.Add(new SkillDescriptor(
                $"aaa-skill-{i:D2}", "Alphabetically earlier skill", $"/skills/aaa-{i}.md"));
        }

        skills.Add(new SkillDescriptor(
            "mascot-maker", "Create or customize a mascot.", "/skills/mascot-maker/SKILL.md"));
        ModelInfo smallModel = new(
            "test-model", "test", "Test Model", 8_192, 4_096,
            false, false, true, Pricing.Unknown, "openai");

        string prompt = await new SystemPromptBuilder().BuildAsync(new SystemPromptContext(
            TestAgents.AllowAll(), smallModel, [], [], skills, null, "/work"));

        await Assert.That(prompt).Contains("<skill name=\"mascot-maker\"");
        await Assert.That(prompt).Contains("more skills omitted");
        await Assert.That(prompt).DoesNotContain("name=\"aaa-skill-19\"");
    }

    private static SkillDescriptor? Find(IReadOnlyList<SkillDescriptor> skills, string name)
    {
        for (int i = 0; i < skills.Count; i++)
        {
            if (string.Equals(skills[i].Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return skills[i];
            }
        }

        return null;
    }
}
