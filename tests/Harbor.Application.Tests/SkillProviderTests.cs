using System.Reflection;
using Harbor.Abstractions.Sessions;
using Harbor.Application.Skills;
using TUnit.Assertions;

namespace Harbor.Application.Tests;

/// <summary>
///     HC-14: <see cref="SkillProvider" /> reads filesystem failures as absence
///     without swallowing unrelated faults.
/// </summary>
public class SkillProviderTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("harbor-skill-provider").FullName;

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    [Test]
    public async Task ReadSkill_ReturnsContent_ForADiscoveredSkill()
    {
        WriteSkill("review", "# Review\nbody");
        var provider = new SkillProvider();

        string? content = provider.ReadSkill(_dir, "review");

        await Assert.That(content).IsEqualTo("# Review\nbody");
    }

    [Test]
    public async Task ReadSkill_MissingFile_ReadsAsAbsent()
    {
        string skillPath = WriteSkill("review", "# Review\nbody");
        string skillsDir = Path.GetDirectoryName(skillPath)!;
        DateTime mtime = Directory.GetLastWriteTimeUtc(skillsDir);
        var provider = new SkillProvider();
        await Assert.That(provider.ReadSkill(_dir, "review")).IsEqualTo("# Review\nbody");

        File.Delete(skillPath);
        Directory.SetLastWriteTimeUtc(skillsDir, mtime);

        string? content = provider.ReadSkill(_dir, "review");

        await Assert.That(content).IsNull();
    }

    [Test]
    public async Task ReadSkill_NonFilesystemFault_IsNotSwallowed()
    {
        WriteSkill("review", "# Review\nbody");
        var provider = new SkillProvider();
        IReadOnlyList<SkillDescriptor> skills = provider.GetSkills(_dir);

        var cacheField = typeof(SkillProvider)
            .GetField("_policyCache", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var cache = (Dictionary<string, (IReadOnlyList<SkillDescriptor> Source, IReadOnlyList<SkillDescriptor> Enriched)>)
            cacheField.GetValue(provider)!;
        var entry = cache[_dir];
        SkillDescriptor broken = skills[0] with
        {
            Name = "broken",
            FilePath = Path.Combine(_dir, "bad") + "\0.md",
        };
        cache[_dir] = (entry.Source, [broken]);

        await Assert.That(() => provider.ReadSkill(_dir, "broken")).Throws<ArgumentException>();
    }

    private string WriteSkill(string name, string content)
    {
        string skillsDir = Path.Combine(_dir, ".harbor", "skills");
        Directory.CreateDirectory(skillsDir);
        string path = Path.Combine(skillsDir, $"{name}.md");
        File.WriteAllText(path, content);
        return path;
    }
}
