using System.Text.Json;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Assertions;

namespace Harbor.Tools.Builtin.Tests;

/// <summary>
///     D1: default tool-error diagnostics carry actionable causes: match counts,
///     line-ending mismatch, ambiguity, read bounds, and available skills.
/// </summary>
public class ToolDiagnosticsTests
{
    private static JsonElement Args(string json) => JsonDocument.Parse(json).RootElement;

    private static string JsonString(string value) =>
        JsonSerializer.Serialize(value, TestJsonContext.Default.String);

    private static string NewTempRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "harbor-diagnostics-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    [Test]
    public async Task Edit_NotFound_ReportsLineEndingMismatchAndCounts()
    {
        string root = NewTempRoot();
        try
        {
            string file = Path.Combine(root, "a.txt");
            await File.WriteAllTextAsync(file, "alpha\r\nbeta\r\n");
            var tool = new EditTool(NullLogger<EditTool>.Instance);
            JsonElement args = Args(
                $$"""{"path":{{JsonString(file)}},"oldString":{{JsonString("alpha\nbeta")}},"newString":"changed"}""");

            ToolResult result = await tool.ExecuteAsync(args, TestAgents.CreateToolContext());

            await Assert.That(result).HasFailed();
            await Assert.That(result.Output).Contains("oldString not found");
            await Assert.That(result.Output).Contains("exact matches: 0");
            await Assert.That(result.Output).Contains("line-ending-normalized matches: 1");
            await Assert.That(result.Output).Contains("Line-ending mismatch");
            await Assert.That(result.Output).Contains("CRLF");
            await Assert.That(result.Output).Contains("LF");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Edit_NotFound_ReportsWhitespaceMatchHintAndAmbiguity()
    {
        string root = NewTempRoot();
        try
        {
            string file = Path.Combine(root, "a.txt");
            await File.WriteAllTextAsync(file, "alpha\n  beta\n");
            var tool = new EditTool(NullLogger<EditTool>.Instance);
            JsonElement unique = Args(
                $$"""{"path":{{JsonString(file)}},"oldString":{{JsonString("alpha\n\tbeta")}},"newString":"changed"}""");

            ToolResult uniqueResult = await tool.ExecuteAsync(unique, TestAgents.CreateToolContext());
            await Assert.That(uniqueResult).HasFailed();
            await Assert.That(uniqueResult.Output).Contains("whitespace-equivalent matches: 1");
            await Assert.That(uniqueResult.Output).Contains("Hint:");
            await Assert.That(uniqueResult.Output).Contains("matched file text");

            await File.WriteAllTextAsync(file, "x  y\nx\t y\n");
            JsonElement ambiguous = Args(
                $$"""{"path":{{JsonString(file)}},"oldString":"x y","newString":"z"}""");
            ToolResult ambiguousResult = await tool.ExecuteAsync(ambiguous, TestAgents.CreateToolContext());
            await Assert.That(ambiguousResult).HasFailed();
            await Assert.That(ambiguousResult.Output).Contains("whitespace-equivalent matches: 2");
            await Assert.That(ambiguousResult.Output).Contains("Ambiguous match");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Edit_ExactAmbiguity_UsesAmbiguousWordingAndCount()
    {
        string root = NewTempRoot();
        try
        {
            string file = Path.Combine(root, "a.txt");
            await File.WriteAllTextAsync(file, "x\nx\n");
            var tool = new EditTool(NullLogger<EditTool>.Instance);
            JsonElement args = Args(
                $$"""{"path":{{JsonString(file)}},"oldString":"x","newString":"y"}""");

            ToolResult result = await tool.ExecuteAsync(args, TestAgents.CreateToolContext());

            await Assert.That(result).HasFailed();
            await Assert.That(result.Output).Contains("found 2 times (ambiguous match)");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Read_OffsetBeyondEnd_ReportsReportedBounds()
    {
        string root = NewTempRoot();
        try
        {
            string file = Path.Combine(root, "a.txt");
            await File.WriteAllTextAsync(file, "one\ntwo\nthree\n");
            var tool = new ReadTool(NullLogger<ReadTool>.Instance);
            JsonElement args = Args($$"""{"path":{{JsonString(file)}},"offset":99}""");

            ToolResult result = await tool.ExecuteAsync(args, TestAgents.CreateToolContext());

            await Assert.That(result).HasFailed();
            await Assert.That(result.Output).Contains("beyond file end");
            await Assert.That(result.Output).Contains("file has 3 lines");
            await Assert.That(result.Output).Contains("valid offset range is 1..3");

            await File.WriteAllTextAsync(file, string.Empty);
            ToolResult empty = await tool.ExecuteAsync(args, TestAgents.CreateToolContext());
            await Assert.That(empty).HasFailed();
            await Assert.That(empty.Output).Contains("0 lines");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Skill_NotFound_ListsOnlyModelInvocableAvailableNames()
    {
        string root = NewTempRoot();
        try
        {
            string projectSkills = Path.Combine(root, ".harbor", "skills");
            string globalSkills = Path.Combine(root, "global", "skills");
            Directory.CreateDirectory(Path.Combine(projectSkills, "review"));
            await File.WriteAllTextAsync(Path.Combine(projectSkills, "review", "SKILL.md"), "# Review");
            Directory.CreateDirectory(Path.Combine(globalSkills, "secret"));
            await File.WriteAllTextAsync(Path.Combine(globalSkills, "secret", "SKILL.md"), "# Secret");

            var registry = new StubRegistry(["review"]);
            var tool = new SkillTool(
                null,
                NullLogger<SkillTool>.Instance,
                projectSkills,
                globalSkills,
                registry);

            ToolResult result = await tool.ExecuteAsync(Args("""{"name":"missing"}"""), TestAgents.CreateToolContext());

            await Assert.That(result).HasFailed();
            await Assert.That(result.Output).Contains("Available model-invocable skills: review.");
            await Assert.That(result.Output).DoesNotContain("secret");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Skill_NotFound_WithoutRegistry_ListsRootNames()
    {
        string root = NewTempRoot();
        try
        {
            string projectSkills = Path.Combine(root, ".harbor", "skills");
            string globalSkills = Path.Combine(root, "global", "skills");
            Directory.CreateDirectory(Path.Combine(projectSkills, "review"));
            await File.WriteAllTextAsync(Path.Combine(projectSkills, "review", "SKILL.md"), "# Review");

            var tool = new SkillTool(null, NullLogger<SkillTool>.Instance, projectSkills, globalSkills);
            ToolResult result = await tool.ExecuteAsync(Args("""{"name":"missing"}"""), TestAgents.CreateToolContext());

            await Assert.That(result).HasFailed();
            await Assert.That(result.Output).Contains("Available skills in configured roots: review.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class StubRegistry(IReadOnlyList<string> modelNames) : ISkillRegistry
    {
        public IReadOnlyList<SkillDescriptor> GetSkills(
            string workingDirectory,
            SkillCaller caller,
            string? mode = null,
            string? category = null)
        {
            var list = new List<SkillDescriptor>();
            foreach (string name in modelNames)
            {
                list.Add(new SkillDescriptor(name, "test", $"/skills/{name}.md"));
            }

            return list;
        }

        public CSharpFunctionalExtensions.Result<SkillDescriptor> ResolveForCall(
            string workingDirectory,
            string name,
            SkillCaller caller,
            string? mode = null,
            string? category = null) =>
            CSharpFunctionalExtensions.Result.Failure<SkillDescriptor>(
                $"Skill '{name}' is not available. Skills are listed in <available_skills>.");
    }
}
