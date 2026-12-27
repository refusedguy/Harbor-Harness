// UiWorkflowFilterCoverageTests.cs — ADR-088 Phase 0 CI trigger coverage for
// the UI/TUI projects and the future Harbor.Ui.App / UiDebug projects.
//
// A new src project that no path filter matches silently skips the build,
// perf, artifacts and AOT lanes; a new test project missing from
// tools/ci-project-lists.json never runs. This guard reads ci.yml's
// paths-filter block, demo.yml's push paths and the shard source, so adding a
// project without updating the filters fails the architecture suite in the
// same PR. It is green on today's tree; synthetic controls prove the parser
// and coverage predicate can fail.

using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Harbor.Architecture.Tests;

internal static class UiWorkflowFilterProbe
{
    internal static Dictionary<string, string[]> ParseCiFilters(string yaml)
    {
        string[] lines = yaml.Replace("\r\n", "\n").Split('\n');
        int start = Array.FindIndex(lines, l => string.Equals(l.Trim(), "filters: |", StringComparison.Ordinal));
        if (start < 0)
        {
            return new Dictionary<string, string[]>(StringComparer.Ordinal);
        }

        int baseIndent = lines[start].Length - lines[start].TrimStart().Length;
        var lists = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        string? current = null;

        for (int i = start + 1; i < lines.Length; i++)
        {
            string line = lines[i];
            string trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            int indent = line.Length - line.TrimStart().Length;
            if (indent <= baseIndent)
            {
                break;
            }

            if (trimmed.StartsWith('#'))
            {
                continue;
            }

            if (trimmed.StartsWith("- ", StringComparison.Ordinal))
            {
                if (current is not null)
                {
                    string value = trimmed[2..].Trim().Trim('\'', '"');
                    lists[current].Add(value);
                }

                continue;
            }

            if (trimmed.EndsWith(":", StringComparison.Ordinal) && !trimmed.Contains(' '))
            {
                current = trimmed[..^1];
                lists[current] = [];
            }
        }

        return lists.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray(), StringComparer.Ordinal);
    }

    internal static string[] ParseDemoPushPaths(string yaml)
    {
        string[] lines = yaml.Replace("\r\n", "\n").Split('\n');
        int on = Array.FindIndex(lines, l => string.Equals(l.Trim(), "on:", StringComparison.Ordinal));
        if (on < 0)
        {
            return [];
        }

        int onIndent = lines[on].Length - lines[on].TrimStart().Length;
        int push = -1;
        for (int i = on + 1; i < lines.Length; i++)
        {
            int indent = lines[i].Length - lines[i].TrimStart().Length;
            if (indent <= onIndent && lines[i].Trim().Length > 0)
            {
                break;
            }

            if (string.Equals(lines[i].Trim(), "push:", StringComparison.Ordinal))
            {
                push = i;
                break;
            }
        }

        if (push < 0)
        {
            return [];
        }

        int pushIndent = lines[push].Length - lines[push].TrimStart().Length;
        int paths = -1;
        for (int i = push + 1; i < lines.Length; i++)
        {
            string trimmed = lines[i].Trim();
            int indent = lines[i].Length - lines[i].TrimStart().Length;
            if (trimmed.Length > 0 && indent <= pushIndent)
            {
                break;
            }

            if (string.Equals(trimmed, "paths:", StringComparison.Ordinal))
            {
                paths = i;
                break;
            }
        }

        if (paths < 0)
        {
            return [];
        }

        int pathsIndent = lines[paths].Length - lines[paths].TrimStart().Length;
        var found = new List<string>();
        for (int i = paths + 1; i < lines.Length; i++)
        {
            string trimmed = lines[i].Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            int indent = lines[i].Length - lines[i].TrimStart().Length;
            if (indent <= pathsIndent)
            {
                break;
            }

            if (trimmed.StartsWith("- ", StringComparison.Ordinal))
            {
                found.Add(trimmed[2..].Trim().Trim('\'', '"'));
            }
        }

        return [.. found];
    }

    internal static Regex ToGlobFilter(string pattern)
    {
        var builder = new StringBuilder("^");
        for (int i = 0; i < pattern.Length; i++)
        {
            char c = pattern[i];
            switch (c)
            {
                case '*' when i + 1 < pattern.Length && pattern[i + 1] == '*':
                    builder.Append(".*");
                    i++;
                    break;
                case '*':
                    builder.Append("[^/]*");
                    break;
                case '?':
                    builder.Append("[^/]");
                    break;
                default:
                    builder.Append(Regex.Escape(c.ToString()));
                    break;
            }
        }

        return new Regex(builder.Append('$').ToString(),
            RegexOptions.CultureInvariant | RegexOptions.Compiled);
    }

    internal static bool IsCovered(IEnumerable<string> patterns, string path)
    {
        foreach (string pattern in patterns)
        {
            if (ToGlobFilter(pattern).IsMatch(path))
            {
                return true;
            }
        }

        return false;
    }

    internal static List<string> FindAotCoverageGaps(
        IEnumerable<(string Name, string ProbePath)> projects,
        IEnumerable<string> aotPatterns,
        IReadOnlyDictionary<string, string>? exemptions = null)
    {
        Regex[] matchers = [.. aotPatterns.Select(ToGlobFilter)];
        var gaps = new List<string>();
        foreach ((string name, string probePath) in projects)
        {
            bool covered = matchers.Any(m => m.IsMatch(probePath));
            if (!covered && (exemptions is null || !exemptions.ContainsKey(name)))
            {
                gaps.Add($"{name} ({probePath})");
            }
        }

        gaps.Sort(StringComparer.Ordinal);
        return gaps;
    }
}

/// <summary>Trigger coverage for ui/ui_artifacts/aot filters, shards and demo paths.</summary>
public sealed class UiWorkflowFilterCoverageTests
{
    internal static readonly Dictionary<string, string> AotFilterExemptions = new(StringComparer.Ordinal)
    {
        ["Harbor.Tui.CellForge.UiDebug"] =
            "ADR-088 Phase 1 dev-only harness: Harbor.App.Cli conditions its ProjectReference on HarborWithUiDebug, "
            + "which is false for HarborWithAot=true and HARBOR_MINIMAL=true, and the shipping publish passes "
            + "HarborWithUiDebug=false, so the AOT publish closure never contains this project. Its changes still "
            + "run the normal build, ui shard and ui-artifacts lanes through the Tui path filters.",
    };

    private static string RequireRoot() =>
        RepoPaths.RepoRoot ?? throw new InvalidOperationException(
            "Harbor.slnx not found above " + AppContext.BaseDirectory
            + " — the workflow filter coverage test reads ci.yml and demo.yml and cannot run without the checkout.");

    [Test]
    public async Task CurrentUiTuiAndCliClosureProjects_HaveTriggerCoverage()
    {
        string root = RequireRoot();
        Dictionary<string, string[]> filters = UiWorkflowFilterProbe.ParseCiFilters(
            File.ReadAllText(Path.Combine(root, ".github", "workflows", "ci.yml")));
        string[] demoPaths = UiWorkflowFilterProbe.ParseDemoPushPaths(
            File.ReadAllText(Path.Combine(root, ".github", "workflows", "demo.yml")));

        foreach (string required in new[] { "dotnet", "ui", "ui_artifacts", "aot" })
        {
            filters.TryGetValue(required, out string[]? section);
            await Assert.That(section is { Length: > 0 }).IsTrue()
                .Because($"ci.yml paths-filter section '{required}' must parse non-empty");
        }

        await Assert.That(filters["ui"].Length).IsGreaterThanOrEqualTo(8)
            .Because("the ui filter parser must read the real list, not an empty section");
        await Assert.That(filters["ui_artifacts"].Length).IsGreaterThanOrEqualTo(7)
            .Because("the ui_artifacts filter parser must read the real list");
        await Assert.That(filters["aot"].Length).IsGreaterThanOrEqualTo(60)
            .Because("the aot filter parser must read the real closure list");
        await Assert.That(demoPaths.Length).IsGreaterThanOrEqualTo(5)
            .Because("the demo push-path parser must read the real path list");

        var violations = new List<string>();
        IReadOnlyList<UiProjectFact> srcFacts = RepoPaths.EnumerateSrcProjects()
            .Select(UiArchitectureProjectFacts.Read)
            .ToList();

        foreach (UiProjectFact project in srcFacts.Where(p =>
                     p.Name.StartsWith("Harbor.Ui", StringComparison.Ordinal)
                     || p.Name.StartsWith("Harbor.Tui", StringComparison.Ordinal)))
        {
            string probe = $"src/{project.Name}/probe.cs";
            foreach (string filter in new[] { "dotnet", "ui", "ui_artifacts" })
            {
                if (!UiWorkflowFilterProbe.IsCovered(filters[filter], probe))
                {
                    violations.Add($"{project.Name}: {filter} filter does not cover {probe}");
                }
            }

            if (!UiWorkflowFilterProbe.IsCovered(demoPaths, probe))
            {
                violations.Add($"{project.Name}: demo.yml push paths do not cover {probe}");
            }
        }

        string listsPath = Path.Combine(root, "tools", "ci-project-lists.json");
        var shardProjects = new HashSet<string>(StringComparer.Ordinal);
        using (JsonDocument document = JsonDocument.Parse(File.ReadAllText(listsPath)))
        {
            foreach (JsonProperty shard in document.RootElement.GetProperty("shards").EnumerateObject())
            {
                foreach (JsonElement listed in shard.Value.GetProperty("projects").EnumerateArray())
                {
                    if (listed.GetString() is { } projectName)
                    {
                        shardProjects.Add(projectName);
                    }
                }
            }
        }

        string testsDir = Path.Combine(root, "tests");
        foreach (string directory in Directory.GetDirectories(testsDir).OrderBy(d => d, StringComparer.Ordinal))
        {
            string name = Path.GetFileName(directory);
            if (!Directory.GetFiles(directory, "*.csproj").Any())
            {
                continue;
            }

            if (!name.StartsWith("Harbor.Ui", StringComparison.Ordinal)
                && !name.StartsWith("Harbor.Tui", StringComparison.Ordinal))
            {
                continue;
            }

            if (!UiWorkflowFilterProbe.IsCovered(filters["ui"], $"tests/{name}/probe.cs"))
            {
                violations.Add($"{name}: ui filter does not cover tests/{name}/**");
            }

            if (!shardProjects.Contains(name))
            {
                violations.Add($"{name}: not listed in tools/ci-project-lists.json shards");
            }
        }

        // The AOT path filter is a hand-maintained closure list; every project
        // in the CLI's ProjectReference closure must be covered or explicitly
        // exempted with a reason.
        var edges = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string csproj in BuildGraphProbe.DiskCsprojs(root))
        {
            UiProjectFact fact = UiArchitectureProjectFacts.Read(csproj);
            edges[fact.Name] = fact.ProjectReferences;
            paths[fact.Name] = BuildGraphProbe.Relative(root, csproj);
        }

        IReadOnlyList<string> closure = UiArchitectureProjectFacts.ClosureNames("Harbor.App.Cli", edges);
        var closureProbes = new List<(string Name, string ProbePath)>();
        foreach (string name in closure)
        {
            if (paths.TryGetValue(name, out string? relative))
            {
                string? projectDir = Path.GetDirectoryName(relative)?.Replace('\\', '/');
                if (!string.IsNullOrEmpty(projectDir))
                {
                    closureProbes.Add((name, projectDir + "/probe.cs"));
                }
            }
        }

        List<string> aotGaps = UiWorkflowFilterProbe.FindAotCoverageGaps(
            closureProbes, filters["aot"], AotFilterExemptions);
        violations.AddRange(aotGaps.Select(g => $"aot filter misses CLI closure project {g}"));

        foreach (string exemption in AotFilterExemptions.Keys.Where(k => closure.All(n => n != k)))
        {
            violations.Add($"AotFilterExemptions['{exemption}']: stale row — project is not in the CLI closure");
        }

        IReadOnlyList<string> badgeErrors = ExemptionReason.RowsWithoutAReason(
            "UiWorkflowFilterCoverageTests.AotFilterExemptions",
            AotFilterExemptions.Select(static pair => (pair.Key, new ExemptionReason.Row(pair.Value, null))));
        violations.AddRange(badgeErrors);

        await Assert.That(violations).IsEmpty()
            .Because("every Harbor.Ui*/Harbor.Tui* src project needs ui/ui_artifacts/demo coverage, every UI/TUI "
                + "test project needs a ui filter and ci-project-lists shard row, and every CLI closure project "
                + "needs an aot filter entry or a reasoned exemption. Violations: " + string.Join(" | ", violations));
    }

    [Test]
    public async Task Control_AUnupdatedUiAppProjectWouldSkipTheCurrentFilters()
    {
        string root = RequireRoot();
        Dictionary<string, string[]> filters = UiWorkflowFilterProbe.ParseCiFilters(
            File.ReadAllText(Path.Combine(root, ".github", "workflows", "ci.yml")));

        const string futureSource = "src/Harbor.Ui.Future/Harbor.Ui.Future.csproj";
        const string futureTest = "tests/Harbor.Ui.Future.Tests/Harbor.Ui.Future.Tests.csproj";

        await Assert.That(UiWorkflowFilterProbe.IsCovered(filters["ui"], "src/Harbor.Ui.App/probe.cs")).IsTrue()
            .Because("the current ui filter must cover the Harbor.Ui.App project added by ADR-088 F1");
        await Assert.That(UiWorkflowFilterProbe.IsCovered(filters["ui_artifacts"], "src/Harbor.Ui.App/probe.cs")).IsTrue()
            .Because("the current ui_artifacts filter must cover the Harbor.Ui.App project added by ADR-088 F1");
        await Assert.That(UiWorkflowFilterProbe.IsCovered(filters["aot"], "src/Harbor.Ui.App/probe.cs")).IsTrue()
            .Because("the current aot filter must cover the Harbor.Ui.App project added by ADR-088 F1");

        await Assert.That(UiWorkflowFilterProbe.IsCovered(filters["ui"], futureSource)).IsFalse()
            .Because("a new UI project outside the current globs must fail coverage; this control is the red "
                + "signal's positive case for the next project added after Harbor.Ui.App");
        await Assert.That(UiWorkflowFilterProbe.IsCovered(filters["ui_artifacts"], futureSource)).IsFalse()
            .Because("a new UI project outside the current globs must fail ui_artifacts coverage");
        await Assert.That(UiWorkflowFilterProbe.IsCovered(filters["ui"], futureTest)).IsFalse()
            .Because("a new UI test project outside the current globs must fail ui-filter coverage");

        await Assert.That(UiWorkflowFilterProbe.IsCovered(
                filters["ui"].Append("src/Harbor.Ui.Future/**"), futureSource)).IsTrue()
            .Because("adding the project path to the filter must satisfy the coverage predicate");

        (string Name, string ProbePath)[] plantedProjects =
        [
            ("Harbor.Ui.Future", "src/Harbor.Ui.Future/probe.cs"),
        ];
        List<string> plantedGap = UiWorkflowFilterProbe.FindAotCoverageGaps(
            plantedProjects,
            filters["aot"]);
        await Assert.That(plantedGap.Count).IsEqualTo(1)
            .Because("the aot closure predicate must report a new CLI-closure project missing from the filter");

        List<string> covered = UiWorkflowFilterProbe.FindAotCoverageGaps(
            plantedProjects,
            filters["aot"].Append("src/Harbor.Ui.Future/**"));
        await Assert.That(covered).IsEmpty()
            .Because("the same project is covered once the filter includes it");

        List<string> exempted = UiWorkflowFilterProbe.FindAotCoverageGaps(
            plantedProjects,
            filters["aot"],
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["Harbor.Ui.Future"] = "Planted exemption control with a stated reason."
            });
        await Assert.That(exempted).IsEmpty()
            .Because("an explicit exemption row satisfies the predicate; a real row also needs a reason");
    }
}
