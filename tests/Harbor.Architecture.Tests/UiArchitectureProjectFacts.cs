// UiArchitectureProjectFacts.cs — small csproj reader shared by the ADR-088
// Phase 0 guardrails (generic library freeze, future Harbor.Ui.App boundary,
// UiDebug ownership and workflow filter coverage). It reads the XML directly so
// rules stay green on a tree where the future projects do not exist yet.

using System.Xml;
using System.Xml.Linq;

namespace Harbor.Architecture.Tests;

/// <summary>One project's declared edges and packaging facts, read from its csproj.</summary>
internal sealed record UiProjectFact(
    string Name,
    string[] ProjectReferences,
    string[] PackageReferences,
    string[] InternalsVisibleTo,
    bool IsPackable,
    bool HasExplicitNonPackableFlag);

/// <summary>Project-file facts and closure helpers shared by the UI guardrails.</summary>
internal static class UiArchitectureProjectFacts
{
    internal static bool IsUiAppProjectName(string name) =>
        string.Equals(name, "Harbor.Ui.App", StringComparison.Ordinal)
        || name.StartsWith("Harbor.Ui.App.", StringComparison.Ordinal);

    internal static bool IsUiDebugProjectName(string name) =>
        name.Contains("UiDebug", StringComparison.Ordinal);

    internal static UiProjectFact Read(string csprojPath)
    {
        string name = Path.GetFileNameWithoutExtension(csprojPath);
        try
        {
            return Parse(name, File.ReadAllText(csprojPath));
        }
        catch (Exception ex) when (ex is IOException or XmlException)
        {
            return new UiProjectFact(name, [], [], [], false, false);
        }
    }

    internal static UiProjectFact Parse(string name, string xml)
    {
        XDocument document = XDocument.Parse(xml, LoadOptions.None);

        string[] ReadIncludes(string localName, bool includeOnly) =>
        [
            .. document.Descendants()
                .Where(e => string.Equals(e.Name.LocalName, localName, StringComparison.Ordinal))
                .Select(e => includeOnly ? e.Attribute("Include")?.Value : e.Attribute("Include")?.Value)
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => includeOnly
                    ? Path.GetFileNameWithoutExtension(v!.Replace('\\', '/').Split('/').Last())!
                    : v!.Trim())
                .OrderBy(v => v, StringComparer.Ordinal)
        ];

        string[] projectRefs = ReadIncludes("ProjectReference", includeOnly: true);
        string[] packageRefs = ReadIncludes("PackageReference", includeOnly: false);
        string[] ivt = ReadIncludes("InternalsVisibleTo", includeOnly: false);

        string? packableValue = document.Descendants()
            .FirstOrDefault(e => string.Equals(e.Name.LocalName, "IsPackable", StringComparison.Ordinal))
            ?.Value.Trim();
        bool isPackable = string.Equals(packableValue, "true", StringComparison.OrdinalIgnoreCase);
        bool explicitFalse = string.Equals(packableValue, "false", StringComparison.OrdinalIgnoreCase);

        return new UiProjectFact(name, projectRefs, packageRefs, ivt, isPackable, explicitFalse);
    }

    internal static IReadOnlyList<UiProjectFact> DiscoverUiAppProjects() =>
        RepoPaths.EnumerateSrcProjects()
            .Where(p => IsUiAppProjectName(Path.GetFileName(Path.GetDirectoryName(p)!)))
            .Select(Read)
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .ToList();

    internal static IReadOnlyList<UiProjectFact> DiscoverUiDebugProjects() =>
        RepoPaths.EnumerateSrcProjects()
            .Where(p => IsUiDebugProjectName(Path.GetFileName(Path.GetDirectoryName(p)!)))
            .Select(Read)
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .ToList();

    internal static IReadOnlyList<string> ClosureNames(
        string startProject,
        IReadOnlyDictionary<string, string[]> referencesOf)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        queue.Enqueue(startProject);
        seen.Add(startProject);

        while (queue.Count > 0)
        {
            string current = queue.Dequeue();
            if (!referencesOf.TryGetValue(current, out string[]? references))
            {
                continue;
            }

            foreach (string reference in references)
            {
                if (seen.Add(reference))
                {
                    queue.Enqueue(reference);
                }
            }
        }

        return [.. seen.OrderBy(n => n, StringComparer.Ordinal)];
    }

    internal static List<string> FindIvTDrift(
        string project,
        IEnumerable<string> actualFriends,
        IEnumerable<string> allowedFriends)
    {
        var actual = actualFriends.ToHashSet(StringComparer.Ordinal);
        var allowed = allowedFriends.ToHashSet(StringComparer.Ordinal);
        var findings = new List<string>();

        foreach (string extra in actual.Where(f => !allowed.Contains(f)).Order(StringComparer.Ordinal))
        {
            findings.Add($"{project}: new InternalsVisibleTo friend '{extra}' is not in the frozen allowlist");
        }

        foreach (string missing in allowed.Where(f => !actual.Contains(f)).Order(StringComparer.Ordinal))
        {
            findings.Add($"{project}: allowlist friend '{missing}' is no longer declared — remove the stale row");
        }

        return findings;
    }
}
