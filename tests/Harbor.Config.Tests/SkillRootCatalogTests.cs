using Harbor.Abstractions.Sessions;
using Harbor.Application.Sessions;

namespace Harbor.Config.Tests;

/// <summary>
///     Compatible skill roots: project, Harbor global, OpenCode global, and
///     agents global with deterministic priority, name deduplication, source
///     labels, and silent missing roots.
/// </summary>
public class SkillRootCatalogTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("harbor-skill-roots").FullName;

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    [Test]
    public async Task ForHome_OrdersRoots_ProjectGlobalOpencodeAgents()
    {
        string work = Path.Combine(_root, "work");
        string home = Path.Combine(_root, "home");
        string harbor = Path.Combine(home, ".harbor");

        IReadOnlyList<SkillRoot> roots = SkillRootCatalog.ForHome(work, home, harbor);

        await Assert.That(roots.Count).IsEqualTo(4);
        await Assert.That(roots[0].Source).IsEqualTo(SkillRootCatalog.ProjectSource);
        await Assert.That(roots[0].Directory.Replace('\\', '/').EndsWith("/work/.harbor/skills", StringComparison.Ordinal)).IsTrue();
        await Assert.That(roots[1].Source).IsEqualTo(SkillRootCatalog.HarborSource);
        await Assert.That(roots[1].Directory.Replace('\\', '/').EndsWith("/home/.harbor/skills", StringComparison.Ordinal)).IsTrue();
        await Assert.That(roots[2].Source).IsEqualTo(SkillRootCatalog.OpencodeSource);
        await Assert.That(roots[2].Directory.Replace('\\', '/').EndsWith("/home/.config/opencode/skills", StringComparison.Ordinal)).IsTrue();
        await Assert.That(roots[3].Source).IsEqualTo(SkillRootCatalog.AgentsSource);
        await Assert.That(roots[3].Directory.Replace('\\', '/').EndsWith("/home/.agents/skills", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task LoadSkillsFromRoots_PriorityAndIdentityDedupe()
    {
        string work = Path.Combine(_root, "work");
        string home = Path.Combine(_root, "home");
        IReadOnlyList<SkillRoot> roots = SkillRootCatalog.ForHome(work, home, Path.Combine(home, ".harbor"));
        WriteSkill(roots[0].Directory, "deploy", "project deploy");
        WriteSkill(roots[1].Directory, "deploy", "global deploy");
        WriteSkill(roots[2].Directory, "deploy", "opencode deploy");
        WriteSkill(roots[3].Directory, "deploy", "agents deploy");
        WriteSkill(roots[2].Directory, "opencode-only", "from opencode");
        WriteSkill(roots[3].Directory, "agents-only", "from agents");
        WriteFrontMatterSkill(roots[1].Directory, "review", "review", "global review");
        WriteFrontMatterSkill(roots[2].Directory, "review-copy", "Review", "shadowed review");

        var service = new WorkspaceContextService();
        IReadOnlyList<SkillDescriptor> skills = service.LoadSkillsFromRoots(roots);

        await Assert.That(skills.Count).IsEqualTo(4);
        SkillDescriptor deploy = skills.Single(static s => s.Name == "deploy");
        await Assert.That(deploy.Description).IsEqualTo("project deploy");
        await Assert.That(SkillRootCatalog.SourceOf(deploy.FilePath, roots))
            .IsEqualTo(SkillRootCatalog.ProjectSource);
        await Assert.That(skills.Single(static s => s.Name == "review").Description)
            .IsEqualTo("global review");
        await Assert.That(skills.Single(static s => s.Name == "opencode-only").Description)
            .IsEqualTo("from opencode");
        await Assert.That(skills.Single(static s => s.Name == "agents-only").Description)
            .IsEqualTo("from agents");
    }

    [Test]
    public async Task LoadSkillsFromRoots_MissingRoots_AreSilent()
    {
        string work = Path.Combine(_root, "missing-work");
        string home = Path.Combine(_root, "missing-home");
        IReadOnlyList<SkillRoot> roots = SkillRootCatalog.ForHome(work, home, Path.Combine(home, ".harbor"));

        IReadOnlyList<SkillDescriptor> skills = new WorkspaceContextService().LoadSkillsFromRoots(roots);

        await Assert.That(skills).IsEmpty();
    }

    [Test]
    public async Task SourceOf_LabelsEachCompatibleRoot()
    {
        string work = Path.Combine(_root, "work");
        string home = Path.Combine(_root, "home");
        IReadOnlyList<SkillRoot> roots = SkillRootCatalog.ForHome(work, home, Path.Combine(home, ".harbor"));
        string[] labels =
        [
            SkillRootCatalog.ProjectSource,
            SkillRootCatalog.HarborSource,
            SkillRootCatalog.OpencodeSource,
            SkillRootCatalog.AgentsSource,
        ];

        for (int i = 0; i < roots.Count; i++)
        {
            string file = Path.Combine(roots[i].Directory, "sample", "SKILL.md");
            await Assert.That(SkillRootCatalog.SourceOf(file, roots)).IsEqualTo(labels[i]);
        }
        await Assert.That(SkillRootCatalog.SourceOf(Path.Combine(_root, "outside", "SKILL.md"), roots)).IsNull();
    }

    private static void WriteSkill(string root, string name, string body)
    {
        string dir = Path.Combine(root, name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "SKILL.md"), $"# {body}\n");
    }

    private static void WriteFrontMatterSkill(string root, string directory, string name, string description)
    {
        string dir = Path.Combine(root, directory);
        Directory.CreateDirectory(dir);
        File.WriteAllText(
            Path.Combine(dir, "SKILL.md"),
            $"---\nname: {name}\ndescription: {description}\n---\n# Body\n");
    }
}
