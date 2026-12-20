using Harbor.Abstractions.Filesystem;

namespace Harbor.Application.Sessions;

/// <summary>
///     One skills root and the source label shown to the user.
/// </summary>
/// <param name="Directory">The skills directory. Missing directories are skipped silently.</param>
/// <param name="Source">The source label: <c>project</c>, <c>global</c>, <c>opencode</c>, or <c>agents</c>.</param>
public sealed record SkillRoot(string Directory, string Source);

/// <summary>
///     Resolves the ordered skills roots shared by prompt discovery, the
///     <c>skill</c> tool, and <c>harbor skill list</c>. Earlier roots win on a
///     name collision; duplicate skill names are dropped across all roots.
/// </summary>
public static class SkillRootCatalog
{
    /// <summary>The project-local <c>&lt;cwd&gt;/.harbor/skills</c> root.</summary>
    public const string ProjectSource = "project";

    /// <summary>The Harbor global <c>~/.harbor/skills</c> root.</summary>
    public const string HarborSource = "global";

    /// <summary>The OpenCode-compatible <c>~/.config/opencode/skills</c> root.</summary>
    public const string OpencodeSource = "opencode";

    /// <summary>The agents-compatible <c>~/.agents/skills</c> root.</summary>
    public const string AgentsSource = "agents";

    /// <summary>
    ///     The default roots in priority order: project, Harbor global,
    ///     OpenCode global, agents global.
    /// </summary>
    public static IReadOnlyList<SkillRoot> Default(string workingDirectory)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string harborHome = HarborPaths.GetHarborHome();
        return ForHome(workingDirectory, home, harborHome);
    }

    /// <summary>
    ///     Build the roots with an explicit home and Harbor home. Test hosts
    ///     use this instead of resolving the process home.
    /// </summary>
    public static IReadOnlyList<SkillRoot> ForHome(
        string workingDirectory,
        string? homeDirectory,
        string? harborHome)
    {
        var roots = new List<SkillRoot>(4);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Add(roots, seen, Path.Combine(workingDirectory, ".harbor", "skills"), ProjectSource);
        if (!string.IsNullOrEmpty(harborHome))
            Add(roots, seen, Path.Combine(harborHome, "skills"), HarborSource);
        if (!string.IsNullOrEmpty(homeDirectory))
        {
            Add(roots, seen, Path.Combine(homeDirectory, ".config", "opencode", "skills"), OpencodeSource);
            Add(roots, seen, Path.Combine(homeDirectory, ".agents", "skills"), AgentsSource);
        }
        return roots;
    }

    /// <summary>
    ///     Resolve which root owns <paramref name="filePath" />, returning its
    ///     source label, or <see langword="null" /> when it is outside every root.
    /// </summary>
    public static string? SourceOf(string filePath, IReadOnlyList<SkillRoot> roots)
    {
        if (string.IsNullOrEmpty(filePath))
            return null;

        string fullFile = Path.GetFullPath(filePath);
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        for (int i = 0; i < roots.Count; i++)
        {
            string root = roots[i].Directory;
            if (string.IsNullOrEmpty(root))
                continue;

            string fullRoot = Path.GetFullPath(root);
            string prefix = fullRoot.EndsWith(Path.DirectorySeparatorChar)
                ? fullRoot
                : fullRoot + Path.DirectorySeparatorChar;
            if (fullFile.StartsWith(prefix, comparison))
                return roots[i].Source;
        }

        return null;
    }

    private static void Add(
        List<SkillRoot> roots,
        HashSet<string> seen,
        string directory,
        string source)
    {
        if (string.IsNullOrEmpty(directory))
            return;

        string key = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (key.Length == 0 || !seen.Add(key))
            return;

        roots.Add(new SkillRoot(directory, source));
    }
}
