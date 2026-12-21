// RuleTierLedgerFreshnessTests.cs — the derived freshness check for
// rule-tiers.json (V12-06).
//
// The ledger's population block is derived from the LIVE tree, not maintained
// by hand: this test recomputes cs_files, tree_lines, top_level_classes,
// classes_with_tests and test_attributes, then compares them with the ledger
// and with the set of test-bearing class names in `rules`. It also checks the
// guards-only tier/cost counters, that every ledger entry names a file that
// exists, and that each entry's tests/file_lines and suggested prose metadata
// match the class it names. No class-name grep against a fixed allow-list: a
// new or deleted test class moves the count and fails here until the ledger is
// refreshed (gen-artifacts --write infers the new row).

using System.Text.Json;
using System.Text.RegularExpressions;

namespace Harbor.Architecture.Tests;

/// <summary>
///     Recomputes the architecture-suite census from the tree and checks that
///     <c>rule-tiers.json</c> still describes it.
/// </summary>
public sealed class RuleTierLedgerFreshnessTests
{
    private static readonly Regex Declaration = new(
        @"^(?:public|internal|private|protected)[A-Za-z ]*(?<kind>class|record|struct|interface|enum)\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex TestAttribute = new(
        @"^\s*\[Test",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    [Test]
    public async Task Ledger_PopulationAndClassCoverage_MatchTheTree()
    {
        string? root = RepoPaths.RepoRoot;
        await Assert.That(root).IsNotNull()
            .Because("the ledger census reads the architecture suite from the checkout");

        string treeRelative = "tests/Harbor.Architecture.Tests";
        string treeAbsolute = Path.Combine(root!, treeRelative);
        string[] files = [.. SharedSourceTreeSnapshot.Shared.EnumerateCsFiles(treeAbsolute)];

        var classNames = new HashSet<string>(StringComparer.Ordinal);
        var testedClasses = new HashSet<string>(StringComparer.Ordinal);
        var testCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var fileLinesByPath = new Dictionary<string, int>(StringComparer.Ordinal);
        int treeLines = 0;
        int testAttributes = 0;

        foreach (string file in files)
        {
            string text = SharedSourceTreeSnapshot.ReadText(file);
            int fileLines = 0;
            foreach (char c in text)
            {
                if (c == '\n')
                {
                    treeLines++;
                    fileLines++;
                }
            }

            fileLinesByPath[Path.GetRelativePath(root!, file).Replace('\\', '/')] = fileLines;

            string? current = null;
            foreach (string line in SourceTreeLines.SplitLikeReadLine(text))
            {
                Match declaration = Declaration.Match(line);
                if (declaration.Success)
                {
                    current = declaration.Groups["name"].Value;
                    if (declaration.Groups["kind"].Value == "class")
                    {
                        classNames.Add(current);
                    }
                }

                if (TestAttribute.IsMatch(line))
                {
                    testAttributes++;
                    if (current is not null && classNames.Contains(current))
                    {
                        testedClasses.Add(current);
                        testCounts[current] = testCounts.GetValueOrDefault(current) + 1;
                    }
                }
            }
        }

        string ledgerPath = Path.Combine(treeAbsolute, "rule-tiers.json");
        using JsonDocument document = JsonDocument.Parse(SharedSourceTreeSnapshot.ReadText(ledgerPath));
        JsonElement rootElement = document.RootElement;
        JsonElement population = rootElement.GetProperty("population");

        await Assert.That(population.GetProperty("cs_files").GetInt32()).IsEqualTo(files.Length)
            .Because("population.cs_files must equal the .cs files in the architecture project including Roslyn/");
        await Assert.That(population.GetProperty("tree_lines").GetInt32()).IsEqualTo(treeLines)
            .Because("population.tree_lines must equal the live line count");
        await Assert.That(population.GetProperty("top_level_classes").GetInt32()).IsEqualTo(classNames.Count)
            .Because("population.top_level_classes must equal the live top-level class count");
        await Assert.That(population.GetProperty("classes_with_tests").GetInt32()).IsEqualTo(testedClasses.Count)
            .Because("population.classes_with_tests must equal the live test-bearing class count");
        await Assert.That(population.GetProperty("test_attributes").GetInt32()).IsEqualTo(testAttributes)
            .Because("population.test_attributes must equal the live [Test] attribute count");
        await Assert.That(population.GetProperty("helper_classes_without_tests").GetInt32())
            .IsEqualTo(classNames.Count - testedClasses.Count)
            .Because("helper_classes_without_tests is derived from the two class counts");

        var entries = new List<(string Id, string File, string Kind, string Tier, int Cost, int Tests, int FileLines)>();
        var duplicateIds = new List<string>();
        var incompleteMetadata = new List<string>();
        var ids = new HashSet<string>(StringComparer.Ordinal);

        foreach (JsonElement entry in rootElement.GetProperty("rules").EnumerateArray())
        {
            string id = entry.GetProperty("id").GetString()!;
            if (!ids.Add(id))
            {
                duplicateIds.Add(id);
            }

            entries.Add((
                id,
                entry.GetProperty("file").GetString()!,
                entry.GetProperty("kind").GetString()!,
                entry.GetProperty("tier").GetString()!,
                entry.GetProperty("false_positive_cost").GetInt32(),
                entry.GetProperty("tests").GetInt32(),
                entry.GetProperty("file_lines").GetInt32()));

            bool hasMetadata =
                !string.IsNullOrWhiteSpace(entry.GetProperty("subject").GetString()) &&
                !string.IsNullOrWhiteSpace(entry.GetProperty("checks").GetString()) &&
                !string.IsNullOrWhiteSpace(entry.GetProperty("defect_signal").GetString()) &&
                !string.IsNullOrWhiteSpace(entry.GetProperty("refactor_signal").GetString()) &&
                entry.GetProperty("evidence").ValueKind == JsonValueKind.Array &&
                entry.GetProperty("evidence").GetArrayLength() > 0;
            if (!hasMetadata)
            {
                incompleteMetadata.Add(id);
            }
        }

        await Assert.That(duplicateIds).IsEmpty()
            .Because("every ledger id must be unique so a class maps to one tier row");

        List<string> missingEntries = testedClasses.Where(id => !ids.Contains(id)).OrderBy(x => x, StringComparer.Ordinal).ToList();
        await Assert.That(missingEntries).IsEmpty()
            .Because($"every test-bearing class needs a ledger entry; missing: {string.Join(", ", missingEntries)}");

        List<string> missingClasses = entries
            .Where(e => !testedClasses.Contains(e.Id) && e.Kind is not ("engine" or "probe"))
            .Select(e => e.Id)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();
        await Assert.That(missingClasses).IsEmpty()
            .Because($"a guard/instrument entry must name a live test-bearing class; stale: {string.Join(", ", missingClasses)}");

        List<string> missingFiles = entries
            .Where(e => !File.Exists(Path.Combine(root!, e.File.Replace('/', Path.DirectorySeparatorChar))))
            .Select(e => e.File)
            .ToList();
        await Assert.That(missingFiles).IsEmpty()
            .Because($"every ledger entry must point at a file that exists; missing: {string.Join(", ", missingFiles)}");

        List<string> staleTests = entries
            .Where(e => testCounts.GetValueOrDefault(e.Id) != e.Tests)
            .Select(e => $"{e.Id} (ledger {e.Tests}, tree {testCounts.GetValueOrDefault(e.Id)})")
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();
        await Assert.That(staleTests).IsEmpty()
            .Because($"every ledger entry's tests count must equal the live [Test] count of its class; stale: {string.Join(", ", staleTests)}");

        List<string> staleFileLines = entries
            .Where(e => !fileLinesByPath.TryGetValue(e.File, out int lines) || lines != e.FileLines)
            .Select(e => $"{e.Id} (ledger {e.FileLines}, tree {(fileLinesByPath.TryGetValue(e.File, out int lines) ? lines : -1)})")
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();
        await Assert.That(staleFileLines).IsEmpty()
            .Because($"every ledger entry's file_lines must equal the live line count of its file; stale: {string.Join(", ", staleFileLines)}");

        await Assert.That(incompleteMetadata).IsEmpty()
            .Because($"every ledger entry must carry its suggested metadata fields (subject, checks, defect_signal, refactor_signal, evidence); incomplete: {string.Join(", ", incompleteMetadata)}");

        Dictionary<string, int> guardTiers = entries
            .Where(e => e.Kind == "guard")
            .GroupBy(e => e.Tier, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        Dictionary<string, int> allTiers = entries
            .GroupBy(e => e.Tier, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        Dictionary<string, int> guardCosts = entries
            .Where(e => e.Kind == "guard")
            .GroupBy(e => e.Cost)
            .ToDictionary(g => g.Key.ToString(), g => g.Count(), StringComparer.Ordinal);

        await Assert.That(population.GetProperty("guards").GetInt32())
            .IsEqualTo(entries.Count(e => e.Kind == "guard"))
            .Because("population.guards must equal the guard entries");
        await Assert.That(population.GetProperty("instrument_self_tests").GetInt32())
            .IsEqualTo(entries.Count(e => e.Kind == "instrument-self-test"))
            .Because("population.instrument_self_tests must equal the instrument-self-test entries");

        JsonElement tierCounts = rootElement.GetProperty("tier_counts");
        foreach (string tier in new[] { "A", "B", "C" })
        {
            await Assert.That(tierCounts.GetProperty(tier).GetInt32()).IsEqualTo(guardTiers.GetValueOrDefault(tier))
                .Because($"tier_counts.{tier} counts guard entries only");
        }

        if (rootElement.TryGetProperty("all_entry_tier_counts", out JsonElement allTierCounts))
        {
            foreach (string tier in new[] { "A", "B", "C" })
            {
                await Assert.That(allTierCounts.GetProperty(tier).GetInt32()).IsEqualTo(allTiers.GetValueOrDefault(tier))
                    .Because($"all_entry_tier_counts.{tier} counts every live entry");
            }
        }

        JsonElement costCounts = rootElement.GetProperty("false_positive_cost_counts");
        foreach (string cost in new[] { "0", "1", "2" })
        {
            await Assert.That(costCounts.GetProperty(cost).GetInt32()).IsEqualTo(guardCosts.GetValueOrDefault(cost))
                .Because($"false_positive_cost_counts.{cost} counts guard entries only");
        }

        List<string> badTiers = entries
            .Where(e => e.Tier is not ("A" or "B" or "C"))
            .Select(e => e.Id)
            .ToList();
        await Assert.That(badTiers).IsEmpty().Because($"tier must be A, B or C; bad: {string.Join(", ", badTiers)}");

        List<string> badCosts = entries
            .Where(e => e.Cost is not (0 or 1 or 2))
            .Select(e => e.Id)
            .ToList();
        await Assert.That(badCosts).IsEmpty().Because($"false_positive_cost must be 0, 1 or 2; bad: {string.Join(", ", badCosts)}");

        List<string> tierACosted = entries
            .Where(e => e.Tier == "A" && e.Cost != 0)
            .Select(e => e.Id)
            .ToList();
        await Assert.That(tierACosted).IsEmpty()
            .Because($"a tier-A entry must have false_positive_cost 0; bad: {string.Join(", ", tierACosted)}");
    }
}
