using CSharpFunctionalExtensions;
using Harbor.Evals;
using Harbor.Evals.Suites;
using Harbor.Evals.Validation;

namespace Harbor.Evals.Tests;

public class SuiteTests
{
    private static readonly string[] ExpectedLegacy =
    [
        "anchor-block-replace",
        "anchor-crlf-insert-delete",
        "anchor-duplicate-line",
        "anchor-indentation-nested",
        "anchor-large-window",
        "anchor-stale-drift",
        "fix-empty-input",
        "guard-divide",
        "json-edit-port",
        "keep-public-api",
        "multi-file-todo",
        "py-cli-guard",
        "py-fix-failing-test",
        "py-total-guard",
        "readonly-diagnosis",
        "shell-sorted-list",
    ];

    private static SuiteManifest LoadManifest(string suitesRoot, string id)
    {
        Result<SuiteManifest> loaded = SuiteCatalog.Load(suitesRoot, id);
        if (loaded.IsFailure)
            throw new InvalidOperationException(loaded.Error);
        return loaded.Value;
    }

    private static string SuiteJson(string id, int version, string[] labels, string[] tasks, int schemaVersion = 1) =>
        $$"""
        {
          "schemaVersion": {{schemaVersion}},
          "id": "{{id}}",
          "version": {{version}},
          "labels": [{{string.Join(", ", labels.Select(label => $"\"{label}\""))}}],
          "tasks": [{{string.Join(", ", tasks.Select(task => $"\"{task}\""))}}]
        }
        """;

    [Test]
    public async Task ExistingManifests_ValidateAndPreserveLegacyPartition()
    {
        string repoRoot = EvalTestSupport.RepoRoot();
        string suitesRoot = Path.Combine(repoRoot, "evals", "suites");
        string tasksRoot = Path.Combine(repoRoot, "evals", "tasks");

        ValidationReport report = SuiteValidator.ValidateDirectory(suitesRoot, tasksRoot);
        await Assert.That(report.IsValid).IsTrue()
            .Because(string.Join("\n", report.FormatLines()));

        SuiteManifest legacy = LoadManifest(suitesRoot, "legacy-16");
        SuiteManifest core = LoadManifest(suitesRoot, "core");
        SuiteManifest anchor = LoadManifest(suitesRoot, "anchor");
        SuiteManifest realistic = LoadManifest(suitesRoot, "realistic");
        SuiteManifest behavior = LoadManifest(suitesRoot, "behavior");
        SuiteManifest full = LoadManifest(suitesRoot, "full");

        await Assert.That(legacy.SchemaVersion).IsEqualTo(1);
        await Assert.That(legacy.Version).IsGreaterThan(0);
        await Assert.That(legacy.Labels.Length).IsGreaterThan(0);
        await Assert.That(legacy.Tasks.OrderBy(task => task, StringComparer.Ordinal).SequenceEqual(ExpectedLegacy)).IsTrue();
        await Assert.That(core.Tasks.Length).IsEqualTo(10);
        await Assert.That(anchor.Tasks.Length).IsEqualTo(6);
        await Assert.That(behavior.Tasks.OrderBy(task => task, StringComparer.Ordinal).SequenceEqual(
            ["behavior-headless-policy", "behavior-skill-selection", "behavior-spill-navigation"])).IsTrue();

        string[] legacyPartition = [.. core.Tasks, .. anchor.Tasks];
        await Assert.That(legacy.Tasks.Length).IsEqualTo(16);
        await Assert.That(legacy.Tasks.OrderBy(task => task, StringComparer.Ordinal)
            .SequenceEqual(legacyPartition.OrderBy(task => task, StringComparer.Ordinal))).IsTrue();
        string[] baseTasks = [.. core.Tasks, .. anchor.Tasks, .. realistic.Tasks, .. behavior.Tasks];
        string[] union = baseTasks.OrderBy(task => task, StringComparer.Ordinal).ToArray();
        await Assert.That(union.Distinct(StringComparer.Ordinal).Count()).IsEqualTo(baseTasks.Length);
        await Assert.That(full.Tasks.OrderBy(task => task, StringComparer.Ordinal).SequenceEqual(union)).IsTrue();
        foreach (string task in new[]
                 {
                     "real-preserve-user-changes",
                     "real-behavior-preserving-refactor",
                     "real-broken-build-root-cause",
                     "real-multi-edit-with-drift",
                     "real-conflicting-requirements",
                 })
        {
            await Assert.That(realistic.Tasks.Contains(task)).IsTrue();
            await Assert.That(full.Tasks.Contains(task)).IsTrue();
        }
    }

    [Test]
    public async Task Selector_ResolvesTasksInSortedOrderAndIntersectsOnly()
    {
        string repoRoot = EvalTestSupport.RepoRoot();
        string suitesRoot = Path.Combine(repoRoot, "evals", "suites");
        string tasksRoot = Path.Combine(repoRoot, "evals", "tasks");

        Result<SuiteSelection> legacyResult = SuiteSelector.Select(suitesRoot, "legacy-16", tasksRoot);
        await Assert.That(legacyResult.IsSuccess).IsTrue();
        SuiteSelection legacy = legacyResult.Value;
        string[] legacyIds = legacy.Tasks.Select(task => task.Id).ToArray();
        await Assert.That(legacy.Manifest.Id).IsEqualTo("legacy-16");
        await Assert.That(legacyIds.SequenceEqual(ExpectedLegacy)).IsTrue();
        await Assert.That(legacy.Tasks.All(task => !string.IsNullOrWhiteSpace(task.TaskDir))).IsTrue();

        Result<SuiteSelection> coreResult = SuiteSelector.Select(suitesRoot, "core", tasksRoot, ["guard-divide", "fix-empty-input"]);
        await Assert.That(coreResult.IsSuccess).IsTrue();
        string[] subsetIds = coreResult.Value.Tasks.Select(task => task.Id).ToArray();
        await Assert.That(subsetIds.SequenceEqual(["fix-empty-input", "guard-divide"])).IsTrue();

        Result<SuiteSelection> anchorAgain = SuiteSelector.Select(suitesRoot, "anchor", tasksRoot);
        await Assert.That(anchorAgain.IsSuccess).IsTrue();
        await Assert.That(anchorAgain.Value.Tasks.All(task => task.Id.StartsWith("anchor-", StringComparison.Ordinal))).IsTrue();
        await Assert.That(anchorAgain.Value.Tasks.Count).IsEqualTo(6);

        Result<SuiteSelection> emptyIntersection = SuiteSelector.Select(suitesRoot, "core", tasksRoot, ["missing-task"]);
        await Assert.That(emptyIntersection.IsSuccess).IsTrue();
        await Assert.That(emptyIntersection.Value.Tasks.Count).IsEqualTo(0);

        Result<IReadOnlyList<EvalTask>> all = TaskLoader.LoadAll(tasksRoot);
        await Assert.That(all.IsSuccess).IsTrue();
        var allIds = all.Value.Select(task => task.Id).ToHashSet(StringComparer.Ordinal);
        foreach (string id in ExpectedLegacy)
            await Assert.That(allIds.Contains(id)).IsTrue();
        foreach (string id in new[]
                 {
                     "real-preserve-user-changes",
                     "real-behavior-preserving-refactor",
                     "real-broken-build-root-cause",
                     "real-multi-edit-with-drift",
                     "real-conflicting-requirements",
                 })
            await Assert.That(allIds.Contains(id)).IsTrue();
    }

    [Test]
    public async Task CustomSuites_ResolveDeterministicallyAcrossOrderAndOverlap()
    {
        using var temp = new TempDirectory();
        string tasksRoot = Path.Combine(temp.Root, "tasks");
        EvalTestSupport.WriteMinimalTask(tasksRoot, "alpha");
        EvalTestSupport.WriteMinimalTask(tasksRoot, "beta");
        EvalTestSupport.WriteMinimalTask(tasksRoot, "gamma");

        string suitesRoot = Path.Combine(temp.Root, "suites");
        EvalTestSupport.WriteFile(suitesRoot, "forward.json", SuiteJson("forward", 2, ["custom"], ["gamma", "alpha", "beta"]));
        EvalTestSupport.WriteFile(suitesRoot, "reverse.json", SuiteJson("reverse", 1, ["custom"], ["beta", "gamma", "alpha"]));
        EvalTestSupport.WriteFile(suitesRoot, "overlap.json", SuiteJson("overlap", 1, ["custom"], ["alpha", "beta"]));
        EvalTestSupport.WriteFile(suitesRoot, "subset.json", SuiteJson("subset", 1, ["custom"], ["beta"]));

        Result<SuiteSelection> forward = SuiteSelector.Select(suitesRoot, "forward", tasksRoot);
        Result<SuiteSelection> reverse = SuiteSelector.Select(suitesRoot, "reverse", tasksRoot);
        await Assert.That(forward.IsSuccess).IsTrue();
        await Assert.That(reverse.IsSuccess).IsTrue();
        string[] expected = ["alpha", "beta", "gamma"];
        await Assert.That(forward.Value.Tasks.Select(task => task.Id).SequenceEqual(expected)).IsTrue();
        await Assert.That(reverse.Value.Tasks.Select(task => task.Id).SequenceEqual(expected)).IsTrue();
        await Assert.That(forward.Value.Manifest.Version).IsEqualTo(2);
        await Assert.That(forward.Value.Manifest.Labels.SequenceEqual(["custom"])).IsTrue();

        Result<SuiteSelection> overlap = SuiteSelector.Select(suitesRoot, "overlap", tasksRoot);
        Result<SuiteSelection> subset = SuiteSelector.Select(suitesRoot, "subset", tasksRoot);
        await Assert.That(overlap.IsSuccess).IsTrue();
        await Assert.That(subset.IsSuccess).IsTrue();
        await Assert.That(overlap.Value.Tasks.Select(task => task.Id).SequenceEqual(["alpha", "beta"])).IsTrue();
        await Assert.That(subset.Value.Tasks.Select(task => task.Id).SequenceEqual(["beta"])).IsTrue();
    }

    [Test]
    public async Task Validation_ReportsAllManifestFailuresDeterministically()
    {
        using var temp = new TempDirectory();
        string tasksRoot = Path.Combine(temp.Root, "tasks");
        EvalTestSupport.WriteMinimalTask(tasksRoot, "alpha");
        EvalTestSupport.WriteMinimalTask(tasksRoot, "beta");

        string suitesRoot = Path.Combine(temp.Root, "suites");
        EvalTestSupport.WriteFile(suitesRoot, "valid.json", SuiteJson("valid", 1, ["ok"], ["alpha", "beta"]));
        EvalTestSupport.WriteFile(suitesRoot, "bad-schema.json", SuiteJson("bad-schema", 1, ["ok"], ["alpha"], schemaVersion: 2));
        EvalTestSupport.WriteFile(suitesRoot, "wrong-id.json", SuiteJson("other", 1, ["ok"], ["alpha"]));
        EvalTestSupport.WriteFile(suitesRoot, "bad-version.json", SuiteJson("bad-version", 0, ["ok"], ["alpha"]));
        EvalTestSupport.WriteFile(suitesRoot, "no-labels.json", SuiteJson("no-labels", 1, [], ["alpha"]));
        EvalTestSupport.WriteFile(suitesRoot, "bad-label.json", SuiteJson("bad-label", 1, ["bad label"], ["alpha"]));
        EvalTestSupport.WriteFile(suitesRoot, "dup-label.json", SuiteJson("dup-label", 1, ["ok", "ok"], ["alpha"]));
        EvalTestSupport.WriteFile(suitesRoot, "dup-task.json", SuiteJson("dup-task", 1, ["ok"], ["alpha", "alpha"]));
        EvalTestSupport.WriteFile(suitesRoot, "unknown-task.json", SuiteJson("unknown-task", 1, ["ok"], ["gamma"]));
        EvalTestSupport.WriteFile(suitesRoot, "unsafe-task.json", SuiteJson("unsafe-task", 1, ["ok"], ["../escape"]));
        EvalTestSupport.WriteFile(suitesRoot, "invalid-json.json", "{ not json");
        EvalTestSupport.WriteFile(suitesRoot, "empty.json", SuiteJson("empty", 1, ["ok"], []));

        ValidationReport first = SuiteValidator.ValidateDirectory(suitesRoot, tasksRoot);
        ValidationReport second = SuiteValidator.ValidateDirectory(suitesRoot, tasksRoot);
        var codes = first.Findings.Select(finding => finding.Code).ToHashSet(StringComparer.Ordinal);

        await Assert.That(first.IsValid).IsFalse();
        await Assert.That(codes.Contains("suite_schema_unsupported")).IsTrue();
        await Assert.That(codes.Contains("suite_id_mismatch")).IsTrue();
        await Assert.That(codes.Contains("suite_version_invalid")).IsTrue();
        await Assert.That(codes.Contains("suite_labels_missing")).IsTrue();
        await Assert.That(codes.Contains("suite_label_invalid")).IsTrue();
        await Assert.That(codes.Contains("suite_label_duplicate")).IsTrue();
        await Assert.That(codes.Contains("suite_task_duplicate")).IsTrue();
        await Assert.That(codes.Contains("suite_task_unknown")).IsTrue();
        await Assert.That(codes.Contains("suite_task_invalid")).IsTrue();
        await Assert.That(codes.Contains("suite_json_invalid")).IsTrue();
        await Assert.That(first.Findings.Any(finding => finding.Path == "valid")).IsFalse();
        await Assert.That(first.Findings.Any(finding => finding.Path == "empty")).IsFalse();
        await Assert.That(first.FormatLines().SequenceEqual(second.FormatLines())).IsTrue();
        await Assert.That(first.Findings.Select(finding => finding.ToString()).SequenceEqual(second.Findings.Select(finding => finding.ToString()))).IsTrue();
    }

    [Test]
    public async Task Selection_RejectsUnknownDuplicateEmptyAndInvalidSuites()
    {
        using var temp = new TempDirectory();
        string tasksRoot = Path.Combine(temp.Root, "tasks");
        EvalTestSupport.WriteMinimalTask(tasksRoot, "alpha");
        string suitesRoot = Path.Combine(temp.Root, "suites");
        EvalTestSupport.WriteFile(suitesRoot, "empty.json", SuiteJson("empty", 1, ["ok"], []));
        EvalTestSupport.WriteFile(suitesRoot, "unknown-ref.json", SuiteJson("unknown-ref", 1, ["ok"], ["alpha", "missing"]));
        EvalTestSupport.WriteFile(suitesRoot, "duplicate-ref.json", SuiteJson("duplicate-ref", 1, ["ok"], ["alpha", "alpha"]));
        EvalTestSupport.WriteFile(suitesRoot, "bad-schema.json", SuiteJson("bad-schema", 1, ["ok"], ["alpha"], schemaVersion: 2));

        Result<SuiteSelection> missing = SuiteSelector.Select(suitesRoot, "does-not-exist", tasksRoot);
        await Assert.That(missing.IsFailure).IsTrue();
        await Assert.That(missing.Error.Contains("does-not-exist", StringComparison.Ordinal)).IsTrue();

        Result<SuiteSelection> unsafeId = SuiteSelector.Select(suitesRoot, "../escape", tasksRoot);
        await Assert.That(unsafeId.IsFailure).IsTrue();

        Result<SuiteSelection> empty = SuiteSelector.Select(suitesRoot, "empty", tasksRoot);
        await Assert.That(empty.IsFailure).IsTrue();
        await Assert.That(empty.Error.Contains("no tasks", StringComparison.Ordinal)).IsTrue();

        Result<SuiteSelection> unknownRef = SuiteSelector.Select(suitesRoot, "unknown-ref", tasksRoot);
        await Assert.That(unknownRef.IsFailure).IsTrue();
        await Assert.That(unknownRef.Error.Contains("missing", StringComparison.Ordinal)).IsTrue();

        Result<SuiteSelection> duplicateRef = SuiteSelector.Select(suitesRoot, "duplicate-ref", tasksRoot);
        await Assert.That(duplicateRef.IsFailure).IsTrue();

        Result<SuiteSelection> badSchema = SuiteSelector.Select(suitesRoot, "bad-schema", tasksRoot);
        await Assert.That(badSchema.IsFailure).IsTrue();
        await Assert.That(badSchema.Error.Contains("suite_schema_unsupported", StringComparison.Ordinal)).IsTrue();
    }
}
