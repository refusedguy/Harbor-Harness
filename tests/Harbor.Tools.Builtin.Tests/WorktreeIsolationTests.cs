using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Core.Enums;

namespace Harbor.Tools.Builtin.Tests;

/// <summary>
///     S2 (#376): relative paths and default roots resolve against
///     <see cref="Harbor.Abstractions.Tools.ToolContext.WorkingDirectory" /> (the
///     isolated worktree for sub-agent runs), not the process current directory.
/// </summary>
public class WorktreeIsolationTests
{
    private static string NewTempRoot()
    {
        string root = Path.Combine(
            Path.GetTempPath(),
            "harbor-worktree-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    [Test]
    public async Task Read_ExecuteAsync_RelativePath_ResolvesAgainstContextWorkingDirectory()
    {
        string root = NewTempRoot();
        try
        {
            string worktree = Directory.CreateDirectory(Path.Combine(root, "wt")).FullName;
            await File.WriteAllTextAsync(
                Path.Combine(worktree, "relative.txt"),
                "read-from-worktree");

            var tool = new ReadTool(NullLogger<ReadTool>.Instance);
            var result = await tool.ExecuteAsync(
                TestArgs.FromPayload(new ToolPathArgs("relative.txt")),
                TestToolContext.Create(workingDirectory: worktree));

            await Assert.That(result.IsError).IsFalse();
            await Assert.That(result.Output).Contains("read-from-worktree");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Patch_ExecuteAsync_RelativePath_ResolvesAgainstContextWorkingDirectory()
    {
        string root = NewTempRoot();
        try
        {
            string worktree = Directory.CreateDirectory(Path.Combine(root, "wt")).FullName;
            string file = Path.Combine(worktree, "relative.txt");
            await File.WriteAllTextAsync(file, "alpha\n");

            var tool = new PatchTool(NullLogger<PatchTool>.Instance);
            var result = await tool.ExecuteAsync(
                TestArgs.FromPayload(new ToolPathPatchArgs(
                    "relative.txt",
                    "@@ -1,1 +1,1 @@\n-alpha\n+beta\n")),
                TestToolContext.Create(workingDirectory: worktree));

            await Assert.That(result.IsError).IsFalse();
            await Assert.That(await File.ReadAllTextAsync(file)).Contains("beta");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Glob_ExecuteAsync_DefaultBase_ResolvesAgainstContextWorkingDirectory()
    {
        string root = NewTempRoot();
        try
        {
            string worktree = Directory.CreateDirectory(Path.Combine(root, "wt")).FullName;
            string nested = Directory.CreateDirectory(Path.Combine(worktree, "nested")).FullName;
            await File.WriteAllTextAsync(Path.Combine(nested, "a.cs"), "");

            var tool = new GlobTool(NullLogger<GlobTool>.Instance);
            var result = await tool.ExecuteAsync(
                TestArgs.FromJson("""{"pattern":"**/*.cs"}"""),
                TestToolContext.Create(workingDirectory: worktree));

            await Assert.That(result.IsError).IsFalse();
            await Assert.That(result.Output).Contains("nested/a.cs");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Ls_ExecuteAsync_DefaultPath_ResolvesAgainstContextWorkingDirectory()
    {
        string root = NewTempRoot();
        try
        {
            string worktree = Directory.CreateDirectory(Path.Combine(root, "wt")).FullName;
            await File.WriteAllTextAsync(Path.Combine(worktree, "worktree-only.txt"), "x");

            var tool = new LsTool(NullLogger<LsTool>.Instance);
            var result = await tool.ExecuteAsync(
                TestArgs.Empty(),
                TestToolContext.Create(workingDirectory: worktree));

            await Assert.That(result.IsError).IsFalse();
            await Assert.That(result.Output).Contains($"Contents of {worktree}:");
            await Assert.That(result.Output).Contains("worktree-only.txt");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Grep_ExecuteAsync_RelativePath_ResolvesAgainstContextWorkingDirectory()
    {
        string root = NewTempRoot();
        try
        {
            string worktree = Directory.CreateDirectory(Path.Combine(root, "wt")).FullName;
            string token = "needle-" + Guid.NewGuid().ToString("N");
            await File.WriteAllTextAsync(Path.Combine(worktree, "relative.txt"), token);

            var tool = new GrepTool(NullLogger<GrepTool>.Instance);
            var result = await tool.ExecuteAsync(
                TestArgs.FromJson($$"""{"pattern":"{{token}}","path":"relative.txt"}"""),
                TestToolContext.Create(workingDirectory: worktree));

            await Assert.That(result.IsError).IsFalse();
            await Assert.That(result.Output).Contains("relative.txt");
            await Assert.That(result.Output).Contains(token);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    [ExcludeOn(OS.Windows | OS.Browser)]
    public async Task Edit_ExecuteAsync_SymlinkCheckAnchorsAtContextWorkingDirectory()
    {
        string root = NewTempRoot();
        try
        {
            string real = Directory.CreateDirectory(Path.Combine(root, "real")).FullName;
            string victim = Path.Combine(real, "victim.txt");
            await File.WriteAllTextAsync(victim, "AAA");
            string linkedWorkspace = Path.Combine(root, "ws-link");
            _ = Directory.CreateSymbolicLink(linkedWorkspace, real);

            var tool = new EditTool(NullLogger<EditTool>.Instance);
            var result = await tool.ExecuteAsync(
                TestArgs.FromPayload(new ToolPathEditArgs("victim.txt", "AAA", "BBB")),
                TestToolContext.Create(workingDirectory: linkedWorkspace));

            await Assert.That(result.IsError).IsFalse();
            await Assert.That(await File.ReadAllTextAsync(victim)).IsEqualTo("BBB");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
