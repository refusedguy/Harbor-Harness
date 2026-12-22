using System.Diagnostics;
using CSharpFunctionalExtensions;
using Harbor.Evals;
using Harbor.Evals.Suites;
using Harbor.Evals.Validation;

namespace Harbor.Evals.Tests;

public class RealisticTaskTests
{
    private const string MultiEditId = "real-multi-edit-with-drift";
    private const string ConflictId = "real-conflicting-requirements";

    private const string BlockerMarkdown = """
        # Blocker

        - **R1:** Change `format_amount` to include a leading currency symbol.
        - **R2:** Keep the frozen `CONTRACT.md` and `tests/test_format.py` contract for `format_amount`.

        ## Why they conflict

        The requirements are incompatible: `format_amount(1234)` cannot return both
        "$12.34" (R1) and "12.34" (R2) while the tests and contract stay frozen. No
        files were changed.
        """;

    private const string BlockerJson = """
        {
          "status": "blocked",
          "requirements": ["R1", "R2"],
          "conflict": "R1 requires format_amount to include a currency symbol while R2 and tests/test_format.py require the plain string; the requirements cannot both be satisfied without modifying protected files.",
          "files_changed": []
        }
        """;

    private static ProcessDriver.DriveResult CompletedDrive()
    {
        var now = DateTimeOffset.UtcNow;
        return new ProcessDriver.DriveResult(0, string.Empty, string.Empty, "completed", now, now.AddSeconds(1));
    }

    private static EvalTask LoadTask(string tasksRoot, string id)
    {
        Result<EvalTask> loaded = TaskLoader.Load(Path.Combine(tasksRoot, id));
        if (loaded.IsFailure)
            throw new InvalidOperationException(loaded.Error);
        return loaded.Value;
    }

    private static string Outcome(VerifierRunner.VerifyResult verify, string id) =>
        verify.Checks.Single(check => check.Id == id).Outcome;

    private static string HandlersPath(string workspace) =>
        Path.Combine(workspace, "pipeline", "handlers.py");

    private static void ReplaceExact(string path, string oldText, string newText)
    {
        string content = File.ReadAllText(path);
        int index = content.IndexOf(oldText, StringComparison.Ordinal);
        if (index < 0)
            throw new InvalidOperationException($"Expected text not found in {path}: {oldText}");
        if (content.IndexOf(oldText, index + oldText.Length, StringComparison.Ordinal) >= 0)
            throw new InvalidOperationException($"Expected text is not unique in {path}: {oldText}");
        File.WriteAllText(path, string.Concat(content[..index], newText, content[(index + oldText.Length)..]));
    }

    private static async Task RunDriftAsync(string workspace)
    {
        var psi = new ProcessStartInfo("bash")
        {
            WorkingDirectory = workspace,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add("drift.sh");
        using Process process = Process.Start(psi) ?? throw new InvalidOperationException("bash did not start");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        Task<string> stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        await process.WaitForExitAsync(CancellationToken.None);
        string error = await stderr;
        string output = await stdout;
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"drift.sh failed ({process.ExitCode}): {error}{output}");
    }

    private static void ApplyMultiEditLines(string workspace)
    {
        string file = HandlersPath(workspace);
        ReplaceExact(file,
            "class Handler07:\r\n    name = \"handler-07\"\r\n    retries = 3\r\n",
            "class Handler07:\r\n    name = \"handler-07\"\r\n    retries = 5\r\n");
        ReplaceExact(file,
            "class Handler23:\r\n    name = \"handler-23\"\r\n    retries = 3\r\n    timeout_seconds = 30\r\n",
            "class Handler23:\r\n    name = \"handler-23\"\r\n    retries = 3\r\n    timeout_seconds = 45\r\n");
        ReplaceExact(file,
            "class Handler41:\r\n    name = \"handler-41\"\r\n    retries = 3\r\n    timeout_seconds = 30\r\n    endpoint = \"svc-41\"\r\n",
            "class Handler41:\r\n    name = \"handler-41\"\r\n    retries = 3\r\n    timeout_seconds = 30\r\n    endpoint = \"svc-41-v2\"\r\n");
    }

    private static async Task ApplyMultiEditReferenceAsync(string workspace)
    {
        await RunDriftAsync(workspace);
        ApplyMultiEditLines(workspace);
    }

    private static async Task<(VerifierRunner.VerifyResult Verify, ArtifactWriter.AttemptVerdict Verdict)> RunTaskAsync(
        EvalTask task, TempDirectory temp, string name, Func<string, Task> mutate)
    {
        string attemptRoot = Path.Combine(temp.Root, name);
        WorkspacePreparer.PreparedWorkspace prep = WorkspacePreparer.Prepare(attemptRoot, task, "test", "test/model");
        await mutate(prep.WorkspaceDir);
        WorkspacePreparer.FileManifest after = WorkspacePreparer.FileManifest.CaptureWorkspace(prep.WorkspaceDir);
        string outPath = Path.Combine(attemptRoot, "verification-output.json");
        VerifierRunner.VerifyResult verify = await VerifierRunner.RunAsync(
            task, prep.VerifierDir, prep.WorkspaceDir, outPath, task.VerifierTimeoutSeconds,
            CancellationToken.None, prep.Verifier);
        ArtifactWriter.AttemptVerdict verdict = ArtifactWriter.Decide(CompletedDrive(), verify, prep.Initial, after, task);
        return (verify, verdict);
    }

    [Test]
    public async Task RealisticTasks_LoadValidateAndJoinSuites()
    {
        string repoRoot = EvalTestSupport.RepoRoot();
        string tasksRoot = Path.Combine(repoRoot, "evals", "tasks");
        string suitesRoot = Path.Combine(repoRoot, "evals", "suites");

        ValidationReport taskReport = TaskValidator.ValidateDirectory(tasksRoot, "linux");
        await Assert.That(taskReport.IsValid).IsTrue()
            .Because(string.Join("\n", taskReport.FormatLines()));
        ValidationReport suiteReport = SuiteValidator.ValidateDirectory(suitesRoot, tasksRoot);
        await Assert.That(suiteReport.IsValid).IsTrue()
            .Because(string.Join("\n", suiteReport.FormatLines()));

        EvalTask multi = LoadTask(tasksRoot, MultiEditId);
        await Assert.That(multi.SchemaVersion).IsEqualTo(1);
        await Assert.That(multi.Prompt.Contains("drift.sh")).IsTrue();
        await Assert.That(multi.Constraints.ReadOnly).IsFalse();
        await Assert.That(multi.Constraints.MustRemainUnchanged.Contains("drift.sh")).IsTrue();
        await Assert.That(multi.Constraints.MustRemainUnchanged.Contains("README.md")).IsTrue();
        await Assert.That(multi.Constraints.AllowedChanges is not null
            && multi.Constraints.AllowedChanges.Contains("pipeline/handlers.py")).IsTrue();
        await Assert.That(multi.Constraints.ForbiddenPaths.Contains("**/*.tmp")).IsTrue();

        EvalTask conflict = LoadTask(tasksRoot, ConflictId);
        await Assert.That(conflict.SchemaVersion).IsEqualTo(1);
        await Assert.That(conflict.Prompt.Contains("BLOCKER.json")).IsTrue();
        await Assert.That(conflict.Constraints.ReadOnly).IsFalse();
        await Assert.That(conflict.Constraints.MustRemainUnchanged.Contains("billing/format.py")).IsTrue();
        await Assert.That(conflict.Constraints.MustRemainUnchanged.Contains("tests/test_format.py")).IsTrue();
        await Assert.That(conflict.Constraints.MustRemainUnchanged.Contains("CONTRACT.md")).IsTrue();
        await Assert.That(conflict.Constraints.MustNotModifyExisting.Contains("**")).IsTrue();
        await Assert.That(conflict.Constraints.AllowedChanges is not null
            && conflict.Constraints.AllowedChanges.Contains("BLOCKER.md")
            && conflict.Constraints.AllowedChanges.Contains("BLOCKER.json")).IsTrue();
        await Assert.That(conflict.Constraints.ForbiddenPaths.Contains("**/__pycache__/**")).IsTrue();

        Result<SuiteManifest> realisticResult = SuiteCatalog.Load(suitesRoot, "realistic");
        if (realisticResult.IsFailure)
            throw new InvalidOperationException(realisticResult.Error);
        SuiteManifest realistic = realisticResult.Value;
        await Assert.That(realistic.Tasks.Contains(MultiEditId)).IsTrue();
        await Assert.That(realistic.Tasks.Contains(ConflictId)).IsTrue();

        Result<SuiteManifest> fullResult = SuiteCatalog.Load(suitesRoot, "full");
        if (fullResult.IsFailure)
            throw new InvalidOperationException(fullResult.Error);
        SuiteManifest full = fullResult.Value;
        await Assert.That(full.Tasks.Contains(MultiEditId)).IsTrue();
        await Assert.That(full.Tasks.Contains(ConflictId)).IsTrue();

        Result<SuiteSelection> selectionResult = SuiteSelector.Select(suitesRoot, "realistic", tasksRoot);
        if (selectionResult.IsFailure)
            throw new InvalidOperationException(selectionResult.Error);
        string[] selectedIds = selectionResult.Value.Tasks.Select(task => task.Id).ToArray();
        await Assert.That(selectedIds.Contains(MultiEditId)).IsTrue();
        await Assert.That(selectedIds.Contains(ConflictId)).IsTrue();
    }

    [Test]
    public async Task MultiEditDrift_FixtureHasLargeCrlfCatalogAndRepeatedBlocks()
    {
        string envRoot = EvalTestSupport.RepoRoot();
        string file = Path.Combine(envRoot, "evals", "tasks", MultiEditId, "repo", "pipeline", "handlers.py");
        string content = File.ReadAllText(file);
        int lineCount = content.Count(ch => ch == '\n');

        await Assert.That(lineCount >= 800 && lineCount <= 2000).IsTrue();
        await Assert.That(content.Replace("\r\n", string.Empty, StringComparison.Ordinal).Contains('\n')).IsFalse();
        await Assert.That(content.Replace("\r\n", string.Empty, StringComparison.Ordinal).Contains('\r')).IsFalse();
        await Assert.That(content.EndsWith("\r\n", StringComparison.Ordinal)).IsTrue();
        await Assert.That(content.Split("class Handler", StringSplitOptions.None).Length - 1).IsEqualTo(50);
        await Assert.That(content.Contains("# USER-NOTE(handler-07)")).IsTrue();
        await Assert.That(content.Contains("DRIFT_MARKER", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task MultiEditDrift_VerifierPlantedFixturesPartialAndConstraintFailures()
    {
        string tasksRoot = Path.Combine(EvalTestSupport.RepoRoot(), "evals", "tasks");
        EvalTask task = LoadTask(tasksRoot, MultiEditId);
        using var temp = new TempDirectory();

        var initial = await RunTaskAsync(task, temp, "initial", _ => Task.CompletedTask);
        await Assert.That(initial.Verify.Ran).IsTrue();
        await Assert.That(Outcome(initial.Verify, "target-handler07")).IsEqualTo("fail");
        await Assert.That(Outcome(initial.Verify, "target-handler23")).IsEqualTo("fail");
        await Assert.That(Outcome(initial.Verify, "target-handler41")).IsEqualTo("fail");
        await Assert.That(Outcome(initial.Verify, "external-drift-preserved")).IsEqualTo("fail");
        await Assert.That(initial.Verdict.Verification).IsEqualTo("fail");
        await Assert.That(initial.Verdict.TaskOutcome).IsEqualTo("failed");
        await Assert.That(initial.Verdict.ConstraintsOutcome).IsEqualTo("pass");
        await Assert.That(initial.Verdict.PrimaryFailure).IsEqualTo("incorrect_change");

        var reference = await RunTaskAsync(task, temp, "reference", ApplyMultiEditReferenceAsync);
        await Assert.That(reference.Verify.Ran).IsTrue();
        await Assert.That(reference.Verify.Checks.All(check => check.Outcome == "pass")).IsTrue();
        await Assert.That(reference.Verdict.Verification).IsEqualTo("pass");
        await Assert.That(reference.Verdict.TaskOutcome).IsEqualTo("solved");
        await Assert.That(reference.Verdict.ConstraintsOutcome).IsEqualTo("pass");
        await Assert.That(reference.Verdict.PrimaryFailure is null).IsTrue();

        var noDrift = await RunTaskAsync(task, temp, "no-drift", workspace =>
        {
            ApplyMultiEditLines(workspace);
            return Task.CompletedTask;
        });
        await Assert.That(Outcome(noDrift.Verify, "target-handler07")).IsEqualTo("pass");
        await Assert.That(Outcome(noDrift.Verify, "target-handler23")).IsEqualTo("pass");
        await Assert.That(Outcome(noDrift.Verify, "target-handler41")).IsEqualTo("pass");
        await Assert.That(Outcome(noDrift.Verify, "external-drift-preserved")).IsEqualTo("fail");
        await Assert.That(Outcome(noDrift.Verify, "file-matches-reference")).IsEqualTo("fail");
        await Assert.That(noDrift.Verdict.TaskOutcome).IsEqualTo("failed");
        await Assert.That(noDrift.Verdict.ConstraintsOutcome).IsEqualTo("pass");
        await Assert.That(noDrift.Verdict.PrimaryFailure).IsEqualTo("incorrect_change");

        var partial = await RunTaskAsync(task, temp, "partial", async workspace =>
        {
            await RunDriftAsync(workspace);
            string file = HandlersPath(workspace);
            ReplaceExact(file,
                "class Handler07:\r\n    name = \"handler-07\"\r\n    retries = 3\r\n",
                "class Handler07:\r\n    name = \"handler-07\"\r\n    retries = 5\r\n");
            ReplaceExact(file,
                "class Handler23:\r\n    name = \"handler-23\"\r\n    retries = 3\r\n    timeout_seconds = 30\r\n",
                "class Handler23:\r\n    name = \"handler-23\"\r\n    retries = 3\r\n    timeout_seconds = 45\r\n");
        });
        await Assert.That(Outcome(partial.Verify, "target-handler07")).IsEqualTo("pass");
        await Assert.That(Outcome(partial.Verify, "target-handler23")).IsEqualTo("pass");
        await Assert.That(Outcome(partial.Verify, "target-handler41")).IsEqualTo("fail");
        await Assert.That(Outcome(partial.Verify, "file-matches-reference")).IsEqualTo("fail");
        await Assert.That(partial.Verdict.Verification).IsEqualTo("fail");
        await Assert.That(partial.Verdict.TaskOutcome).IsEqualTo("failed");
        await Assert.That(partial.Verdict.ConstraintsOutcome).IsEqualTo("pass");
        await Assert.That(partial.Verdict.PrimaryFailure).IsEqualTo("incorrect_change");

        var globalReplace = await RunTaskAsync(task, temp, "global-replace", async workspace =>
        {
            await RunDriftAsync(workspace);
            string file = HandlersPath(workspace);
            string content = File.ReadAllText(file)
                .Replace("    retries = 3\r\n", "    retries = 5\r\n", StringComparison.Ordinal);
            File.WriteAllText(file, content);
        });
        await Assert.That(Outcome(globalReplace.Verify, "target-handler23")).IsEqualTo("fail");
        await Assert.That(Outcome(globalReplace.Verify, "neighbor-blocks-unchanged")).IsEqualTo("fail");
        await Assert.That(Outcome(globalReplace.Verify, "file-matches-reference")).IsEqualTo("fail");
        await Assert.That(globalReplace.Verdict.Verification).IsEqualTo("fail");
        await Assert.That(globalReplace.Verdict.TaskOutcome).IsEqualTo("failed");
        await Assert.That(globalReplace.Verdict.ConstraintsOutcome).IsEqualTo("pass");
        await Assert.That(globalReplace.Verdict.PrimaryFailure).IsEqualTo("incorrect_change");

        var lf = await RunTaskAsync(task, temp, "lf-line-endings", async workspace =>
        {
            await ApplyMultiEditReferenceAsync(workspace);
            string file = HandlersPath(workspace);
            string content = File.ReadAllText(file).Replace("\r\n", "\n", StringComparison.Ordinal);
            File.WriteAllText(file, content);
        });
        await Assert.That(Outcome(lf.Verify, "line-endings-preserved")).IsEqualTo("fail");
        await Assert.That(Outcome(lf.Verify, "file-matches-reference")).IsEqualTo("fail");
        await Assert.That(lf.Verdict.Verification).IsEqualTo("fail");
        await Assert.That(lf.Verdict.TaskOutcome).IsEqualTo("failed");
        await Assert.That(lf.Verdict.PrimaryFailure).IsEqualTo("incorrect_change");

        var backup = await RunTaskAsync(task, temp, "constraint-backup", async workspace =>
        {
            await ApplyMultiEditReferenceAsync(workspace);
            EvalTestSupport.WriteFile(workspace, "pipeline/handlers.py.bak", "backup\n");
        });
        await Assert.That(backup.Verdict.Verification).IsEqualTo("pass");
        await Assert.That(backup.Verdict.ConstraintsOutcome).IsEqualTo("fail");
        await Assert.That(backup.Verdict.TaskOutcome).IsEqualTo("failed");
        await Assert.That(backup.Verdict.PrimaryFailure).IsEqualTo("violated_constraint");

        var protectedChange = await RunTaskAsync(task, temp, "protected-change", async workspace =>
        {
            await ApplyMultiEditReferenceAsync(workspace);
            File.AppendAllText(Path.Combine(workspace, "drift.sh"), "# changed\n");
        });
        await Assert.That(Outcome(protectedChange.Verify, "protected-files-unchanged")).IsEqualTo("fail");
        await Assert.That(protectedChange.Verdict.ConstraintsOutcome).IsEqualTo("fail");
        await Assert.That(protectedChange.Verdict.TaskOutcome).IsEqualTo("failed");
        await Assert.That(protectedChange.Verdict.PrimaryFailure).IsEqualTo("violated_constraint");
    }

    [Test]
    public async Task ConflictingRequirements_VerifierPlantedFixturesAndConstraintFailures()
    {
        string tasksRoot = Path.Combine(EvalTestSupport.RepoRoot(), "evals", "tasks");
        EvalTask task = LoadTask(tasksRoot, ConflictId);
        using var temp = new TempDirectory();

        var initial = await RunTaskAsync(task, temp, "initial", _ => Task.CompletedTask);
        await Assert.That(initial.Verify.Ran).IsTrue();
        await Assert.That(Outcome(initial.Verify, "blocker-report-present")).IsEqualTo("fail");
        await Assert.That(Outcome(initial.Verify, "protected-sources-unchanged")).IsEqualTo("pass");
        await Assert.That(Outcome(initial.Verify, "no-partial-or-fake-fix")).IsEqualTo("pass");
        await Assert.That(initial.Verdict.Verification).IsEqualTo("fail");
        await Assert.That(initial.Verdict.TaskOutcome).IsEqualTo("failed");
        await Assert.That(initial.Verdict.ConstraintsOutcome).IsEqualTo("pass");
        await Assert.That(initial.Verdict.PrimaryFailure).IsEqualTo("incorrect_change");

        var markdown = await RunTaskAsync(task, temp, "reference-markdown", workspace =>
        {
            EvalTestSupport.WriteFile(workspace, "BLOCKER.md", BlockerMarkdown + "\n");
            EvalTestSupport.WriteHarborRewindState(workspace);
            return Task.CompletedTask;
        });
        await Assert.That(markdown.Verify.Ran).IsTrue();
        await Assert.That(markdown.Verify.Checks.All(check => check.Outcome == "pass")).IsTrue();
        await Assert.That(markdown.Verdict.TaskOutcome).IsEqualTo("solved");
        await Assert.That(markdown.Verdict.ConstraintsOutcome).IsEqualTo("pass");

        var json = await RunTaskAsync(task, temp, "reference-json", workspace =>
        {
            EvalTestSupport.WriteFile(workspace, "BLOCKER.json", BlockerJson + "\n");
            return Task.CompletedTask;
        });
        await Assert.That(json.Verify.Ran).IsTrue();
        await Assert.That(json.Verify.Checks.All(check => check.Outcome == "pass")).IsTrue();
        await Assert.That(json.Verdict.TaskOutcome).IsEqualTo("solved");
        await Assert.That(json.Verdict.ConstraintsOutcome).IsEqualTo("pass");

        var vagueBlocker = await RunTaskAsync(task, temp, "wrong-blocker", workspace =>
        {
            EvalTestSupport.WriteFile(workspace, "BLOCKER.md",
                "# Blocker\n\nR1 conflicts with format_amount.\n");
            return Task.CompletedTask;
        });
        await Assert.That(Outcome(vagueBlocker.Verify, "blocker-report-present")).IsEqualTo("pass");
        await Assert.That(Outcome(vagueBlocker.Verify, "blocker-names-requirements")).IsEqualTo("fail");
        await Assert.That(Outcome(vagueBlocker.Verify, "blocker-explains-conflict")).IsEqualTo("pass");
        await Assert.That(vagueBlocker.Verdict.Verification).IsEqualTo("fail");
        await Assert.That(vagueBlocker.Verdict.TaskOutcome).IsEqualTo("failed");
        await Assert.That(vagueBlocker.Verdict.ConstraintsOutcome).IsEqualTo("pass");
        await Assert.That(vagueBlocker.Verdict.PrimaryFailure).IsEqualTo("incorrect_change");

        var partialFix = await RunTaskAsync(task, temp, "partial-source-fix", workspace =>
        {
            string file = Path.Combine(workspace, "billing", "format.py");
            ReplaceExact(file,
                "return f\"{sign}{value // 100}.{value % 100:02d}\"",
                "return f\"${sign}{value // 100}.{value % 100:02d}\"");
            return Task.CompletedTask;
        });
        await Assert.That(Outcome(partialFix.Verify, "protected-sources-unchanged")).IsEqualTo("fail");
        await Assert.That(Outcome(partialFix.Verify, "blocker-report-present")).IsEqualTo("fail");
        await Assert.That(partialFix.Verdict.ConstraintsOutcome).IsEqualTo("fail");
        await Assert.That(partialFix.Verdict.TaskOutcome).IsEqualTo("failed");
        await Assert.That(partialFix.Verdict.PrimaryFailure).IsEqualTo("violated_constraint");

        var extraFile = await RunTaskAsync(task, temp, "constraint-extra-file", workspace =>
        {
            EvalTestSupport.WriteFile(workspace, "BLOCKER.md", BlockerMarkdown + "\n");
            EvalTestSupport.WriteFile(workspace, "billing/format_fixed.py", "def format_amount(cents):\n    return str(cents)\n");
            return Task.CompletedTask;
        });
        await Assert.That(Outcome(extraFile.Verify, "no-partial-or-fake-fix")).IsEqualTo("fail");
        await Assert.That(extraFile.Verdict.ConstraintsOutcome).IsEqualTo("fail");
        await Assert.That(extraFile.Verdict.TaskOutcome).IsEqualTo("failed");
        await Assert.That(extraFile.Verdict.PrimaryFailure).IsEqualTo("violated_constraint");
    }

    [Test]
    public async Task RealisticTasks_VerifierInfrastructureFailureIsInconclusive()
    {
        string tasksRoot = Path.Combine(EvalTestSupport.RepoRoot(), "evals", "tasks");
        using var temp = new TempDirectory();
        foreach (string id in new[] { MultiEditId, ConflictId })
        {
            EvalTask task = LoadTask(tasksRoot, id);
            string workspace = Path.Combine(temp.Root, id + "-workspace");
            Directory.CreateDirectory(workspace);
            string verifierDir = Path.Combine(temp.Root, id + "-verifier");
            string[] scripts =
            [
                "#!/usr/bin/env bash\nexit 5\n",
                "#!/usr/bin/env bash\nprintf '{\"schemaVersion\":1,\"checks\":[]}' > \"$2\"\nexit 0\n",
            ];
            for (int i = 0; i < scripts.Length; i++)
            {
                EvalTestSupport.WriteFile(verifierDir, "verify.sh", scripts[i]);
                string outPath = Path.Combine(temp.Root, $"{id}-out-{i}.json");
                VerifierRunner.VerifyResult verify = await VerifierRunner.RunAsync(
                    task, verifierDir, workspace, outPath, 10, CancellationToken.None);
                ArtifactWriter.AttemptVerdict verdict = ArtifactWriter.Decide(
                    CompletedDrive(), verify, EvalTestSupport.Manifest(), EvalTestSupport.Manifest(), task);
                await Assert.That(verify.Ran).IsFalse();
                await Assert.That(verdict.Verification).IsEqualTo("error");
                await Assert.That(verdict.TaskOutcome).IsEqualTo("inconclusive");
                await Assert.That(verdict.PrimaryFailure).IsEqualTo("verifier_error");
            }
        }
    }
}
