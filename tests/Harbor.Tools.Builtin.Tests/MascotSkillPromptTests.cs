using System.Text.Json;
using Harbor.Abstractions.Models;
using Harbor.TestKit;
using Microsoft.Extensions.Logging.Abstractions;
using TUnit.Assertions;

namespace Harbor.Tools.Builtin.Tests;

/// <summary>
///     Mechanism checks for built-in skill invocation: the prompt guidance points
///     at the skill immediately, the loaded body carries a generic follow-through
///     reminder, and a mascot-sized skill fits without truncation.
/// </summary>
public class MascotSkillPromptTests
{
    [Test]
    public async Task PromptGuidelines_RequireImmediateSkillUseFollowThroughAndNoSourceScan()
    {
        var tool = new SkillTool(NullLogger<SkillTool>.Instance);
        string joined = string.Join(" ", tool.PromptGuidelines);

        await Assert.That(tool.PromptGuidelines.Count).IsLessThanOrEqualTo(3);
        await Assert.That(joined).Contains("immediately");
        await Assert.That(joined).Contains("write its files directly");
        await Assert.That(joined).Contains("validate");
        await Assert.That(joined).Contains("do not inspect repo source");

        foreach (string guideline in tool.PromptGuidelines)
        {
            await Assert.That(guideline.Length).IsLessThanOrEqualTo(160)
                .Because("SystemPromptBuilder drops guidelines longer than its 160-char ceiling");
        }
    }

    [Test]
    public async Task ExecuteAsync_PinnedRoots_LoadsMascotMakerWithExecutionReminder()
    {
        string root = Directory.CreateTempSubdirectory("harbor-mascot-skill-tool").FullName;
        string projectSkills = Path.Combine(root, ".harbor", "skills");
        string globalSkills = Path.Combine(root, "global", ".harbor", "skills");
        try
        {
            string source = RepoPaths.FindFile(Path.Combine("skills", "mascot-maker", "SKILL.md"));
            string skillDir = Path.Combine(projectSkills, "mascot-maker");
            Directory.CreateDirectory(skillDir);
            string target = Path.Combine(skillDir, "SKILL.md");
            File.Copy(source, target);
            string body = File.ReadAllText(target);

            var tool = new SkillTool(null, NullLogger<SkillTool>.Instance, projectSkills, globalSkills);
            ToolResult result = await tool.ExecuteAsync(Args("mascot-maker"), TestToolContext.Create());

            await Assert.That(result).HasSucceeded();
            await Assert.That(body.Length).IsLessThanOrEqualTo(SkillTool.MaxContentChars);
            await Assert.That(result.Output).StartsWith(body);
            await Assert.That(result.Output).Contains("Execution reminder");
            await Assert.That(result.Output).Contains("~/.harbor/");
            await Assert.That(result.Output).DoesNotContain("truncated");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Test]
    public async Task ExecuteAsync_MascotSizedBodyUnderNineThousandChars_IsNotTruncated()
    {
        string prefix = "---\nname: mascot-maker\ndescription: test\n---\n";
        const string suffix = "\nEND-OF-SKILL";
        int padding = 9_000 - prefix.Length - suffix.Length;
        string body = prefix + new string('x', padding) + suffix;

        string root = Directory.CreateTempSubdirectory("harbor-mascot-skill-size").FullName;
        string projectSkills = Path.Combine(root, ".harbor", "skills");
        string skillDir = Path.Combine(projectSkills, "mascot-maker");
        try
        {
            Directory.CreateDirectory(skillDir);
            File.WriteAllText(Path.Combine(skillDir, "SKILL.md"), body);

            var tool = new SkillTool(null, NullLogger<SkillTool>.Instance, projectSkills, null);
            ToolResult result = await tool.ExecuteAsync(Args("mascot-maker"), TestToolContext.Create());

            await Assert.That(body.Length).IsEqualTo(9_000);
            await Assert.That(result).HasSucceeded();
            await Assert.That(result.Output).Contains("END-OF-SKILL");
            await Assert.That(result.Output).DoesNotContain("truncated");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static JsonElement Args(string name) =>
        JsonDocument.Parse($$"""{"name":"{{name}}"}""").RootElement;
}
