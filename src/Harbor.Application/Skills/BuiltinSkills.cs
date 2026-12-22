using System.Reflection;
using System.Text;

namespace Harbor.Application.Skills;

/// <summary>One built-in skill shipped inside the Harbor binary.</summary>
/// <param name="Name">Skill name (directory under a skills root).</param>
/// <param name="Content">Full Markdown content including front-matter.</param>
public sealed record BuiltinSkill(string Name, string Content);

/// <summary>
/// Built-in skills embedded in Harbor.Application. They are seeded into the
/// global skills root at startup so SkillProvider / SkillRegistry and the
/// skill tool discover them without a repository checkout.
/// </summary>
public static class BuiltinSkills
{
    /// <summary>Skill that turns "make me a mascot" into a custom pack JSON.</summary>
    public const string MascotMakerName = "mascot-maker";

    private const string MascotMakerResource = "Harbor.Application.Skills.mascot-maker.SKILL.md";

    private static readonly Lazy<string> MascotMakerContent = new(() => ReadResource(MascotMakerResource));

    /// <summary>All built-in skills in delivery order.</summary>
    public static IReadOnlyList<BuiltinSkill> All { get; } = [new(MascotMakerName, MascotMakerContent.Value)];

    /// <summary>Returns embedded content for a built-in skill, or null when unknown.</summary>
    public static string? ReadContent(string name) =>
        string.Equals(name, MascotMakerName, StringComparison.OrdinalIgnoreCase)
            ? MascotMakerContent.Value
            : null;

    /// <summary>
    /// Writes built-in skills under <paramref name="globalSkillsDir"/> when
    /// absent or stale. Returns how many files were written. Best-effort: IO
    /// failures leave the workspace usable and never throw.
    /// </summary>
    public static int SeedGlobalSkills(string globalSkillsDir)
    {
        if (string.IsNullOrWhiteSpace(globalSkillsDir))
            return 0;

        int written = 0;
        foreach (BuiltinSkill skill in All)
        {
            try
            {
                string directory = Path.Combine(globalSkillsDir, skill.Name);
                string path = Path.Combine(directory, "SKILL.md");
                if (File.Exists(path) && string.Equals(File.ReadAllText(path), skill.Content, StringComparison.Ordinal))
                {
                    continue;
                }

                Directory.CreateDirectory(directory);
                File.WriteAllText(path, skill.Content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                written++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Seeding is additive: an unwritable home keeps the session working.
            }
        }

        return written;
    }

    private static string ReadResource(string resourceName)
    {
        Assembly assembly = typeof(BuiltinSkills).Assembly;
        using Stream? stream = assembly.GetManifestResourceStream(resourceName);
        if (stream is null)
            return string.Empty;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
