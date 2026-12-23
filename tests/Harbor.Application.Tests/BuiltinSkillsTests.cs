using Harbor.Abstractions.Filesystem;
using Harbor.Abstractions.Sessions;
using Harbor.Application.Skills;

namespace Harbor.Application.Tests;

[NotInParallel]
public sealed class BuiltinSkillsTests
{
    [Test]
    public async Task MascotMaker_IsEmbeddedSeededAndDiscoveredBySkillRegistry()
    {
        string content = BuiltinSkills.ReadContent("mascot-maker") ?? string.Empty;
        await Assert.That(content).Contains("name: mascot-maker");
        await Assert.That(content).Contains("harbor mascot validate");
        await Assert.That(content).Contains("custom:");
        await Assert.That(content).Contains("сделай се маскота бро");
        await Assert.That(content).Contains("сделай мне маскота");
        await Assert.That(content).Contains("make me a mascot");
        await Assert.That(content).Contains("custom mascot");
        await Assert.That(content).Contains("mascot pack");
        await Assert.That(content).Contains("harbor mascot render");
        await Assert.That(content).Contains("--states all");
        await Assert.That(content).Contains("clipped=false");
        await Assert.That(content).Contains("alphaFringe=0");
        await Assert.That(content).Contains("maxJitterPx");
        await Assert.That(content).Contains("contact-sheet");
        await Assert.That(content).Contains("cyber-frog");
        await Assert.That(content).Contains("Cyber Frog");
        await Assert.That(content.Length).IsLessThan(9000);

        string root = Directory.CreateTempSubdirectory("harbor-builtin-skill").FullName;
        string? previousHome = Environment.GetEnvironmentVariable(HarborPaths.HarborHomeVariable);
        try
        {
            string harborHome = Path.Combine(root, "home");
            string workdir = Path.Combine(root, "work");
            Directory.CreateDirectory(harborHome);
            Directory.CreateDirectory(workdir);
            Environment.SetEnvironmentVariable(HarborPaths.HarborHomeVariable, harborHome);

            int written = BuiltinSkills.SeedGlobalSkills(Path.Combine(harborHome, "skills"));
            await Assert.That(written).IsEqualTo(1);
            string seeded = Path.Combine(harborHome, "skills", "mascot-maker", "SKILL.md");
            await Assert.That(File.Exists(seeded)).IsTrue();
            await Assert.That(BuiltinSkills.SeedGlobalSkills(Path.Combine(harborHome, "skills"))).IsEqualTo(0);

            var provider = new SkillProvider();
            var registry = new SkillRegistry([provider]);
            IReadOnlyList<SkillDescriptor> skills = registry.GetSkills(workdir, SkillCaller.Model);

            SkillDescriptor? mascot = null;
            foreach (SkillDescriptor skill in skills)
            {
                if (skill.Name == "mascot-maker")
                {
                    mascot = skill;
                    break;
                }
            }

            await Assert.That(mascot).IsNotNull();
            await Assert.That(mascot!.Description).Contains("mascot");
            await Assert.That(registry.ResolveForCall(workdir, "mascot-maker", SkillCaller.Model).IsSuccess).IsTrue();
            await Assert.That(provider.ReadSkill(workdir, "mascot-maker")).Contains("mascot validate");
        }
        finally
        {
            Environment.SetEnvironmentVariable(HarborPaths.HarborHomeVariable, previousHome);
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
