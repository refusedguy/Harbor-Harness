using Harbor.Evals;
using Harbor.Evals.Constraints;
using Harbor.Evals.Validation;

namespace Harbor.Evals.Tests;

public class RealisticTaskVerifierTests
{
    private static readonly string[] RealisticTaskIds =
    [
        "real-preserve-user-changes",
        "real-behavior-preserving-refactor",
        "real-broken-build-root-cause",
    ];

    private static ProcessDriver.DriveResult CompletedDrive()
    {
        var now = DateTimeOffset.UtcNow;
        return new ProcessDriver.DriveResult(0, string.Empty, string.Empty, "completed", now, now.AddSeconds(1));
    }

    private static EvalTask LoadTask(string id)
    {
        string repoRoot = EvalTestSupport.RepoRoot();
        var loaded = TaskLoader.Load(Path.Combine(repoRoot, "evals", "tasks", id));
        if (loaded.IsFailure)
            throw new InvalidOperationException(loaded.Error);
        return loaded.Value;
    }

    private static void ApplyOverlay(string plantedDirectory, string workspace)
    {
        if (!Directory.Exists(plantedDirectory))
            return;
        foreach (string source in Directory.EnumerateFiles(plantedDirectory, "*", SearchOption.AllDirectories)
                     .OrderBy(path => path, StringComparer.Ordinal))
        {
            string relative = Path.GetRelativePath(plantedDirectory, source);
            string target = Path.Combine(workspace, relative);
            string? targetDirectory = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(targetDirectory))
                Directory.CreateDirectory(targetDirectory);
            File.Copy(source, target, overwrite: true);
        }
    }

    private static async Task<ArtifactWriter.AttemptVerdict> DecideAsync(
        EvalTask task,
        TempDirectory temp,
        string attemptId,
        WorkspacePreparer.PreparedWorkspace prepared,
        string workspace)
    {
        WorkspacePreparer.FileManifest after = WorkspacePreparer.FileManifest.CaptureWorkspace(workspace);
        string outPath = Path.Combine(temp.Root, attemptId + "-verification.json");
        var verify = await VerifierRunner.RunAsync(
            task,
            prepared.VerifierDir,
            workspace,
            outPath,
            task.VerifierTimeoutSeconds,
            CancellationToken.None,
            prepared.Verifier);
        return ArtifactWriter.Decide(CompletedDrive(), verify, prepared.Initial, after, task);
    }

    private static async Task AssertPlantedScenariosAsync(string taskId)
    {
        EvalTask task = LoadTask(taskId);
        using var temp = new TempDirectory();
        string plantedRoot = Path.Combine(task.TaskDir, "planted");

        string initialId = taskId + "-initial";
        var initial = WorkspacePreparer.Prepare(Path.Combine(temp.Root, initialId), task, "openrouter", "openrouter/test");
        var initialVerdict = await DecideAsync(task, temp, initialId, initial, initial.WorkspaceDir);
        await Assert.That(initialVerdict.TaskOutcome).IsEqualTo("failed");
        await Assert.That(initialVerdict.PrimaryFailure).IsEqualTo("incorrect_change");
        await Assert.That(initialVerdict.ConstraintsOutcome).IsEqualTo("pass");

        foreach (string scenario in new[] { "reference", "wrong", "constraint-violation" })
        {
            string attemptId = taskId + "-" + scenario;
            var prepared = WorkspacePreparer.Prepare(Path.Combine(temp.Root, attemptId), task, "openrouter", "openrouter/test");
            ApplyOverlay(Path.Combine(plantedRoot, scenario), prepared.WorkspaceDir);
            var verdict = await DecideAsync(task, temp, attemptId, prepared, prepared.WorkspaceDir);
            if (scenario == "reference")
            {
                await Assert.That(verdict.Verification).IsEqualTo("pass");
                await Assert.That(verdict.ConstraintsOutcome).IsEqualTo("pass");
                await Assert.That(verdict.TaskOutcome).IsEqualTo("solved");
                await Assert.That(verdict.PrimaryFailure).IsNull();
            }
            else if (scenario == "wrong")
            {
                await Assert.That(verdict.Verification).IsEqualTo("fail");
                await Assert.That(verdict.ConstraintsOutcome).IsEqualTo("pass");
                await Assert.That(verdict.TaskOutcome).IsEqualTo("failed");
                await Assert.That(verdict.PrimaryFailure).IsEqualTo("incorrect_change");
            }
            else
            {
                await Assert.That(verdict.ConstraintsOutcome).IsEqualTo("fail");
                await Assert.That(verdict.TaskOutcome).IsEqualTo("failed");
                await Assert.That(verdict.PrimaryFailure).IsEqualTo("violated_constraint");
            }
        }
    }

    private static WorkspacePreparer.FileManifest WithChange(
        WorkspacePreparer.FileManifest before,
        string path,
        string? newHash,
        params (string Path, string Hash)[] added)
    {
        var files = new Dictionary<string, string>(before.Files, StringComparer.Ordinal);
        if (newHash is null)
            files.Remove(path);
        else
            files[path] = newHash;
        foreach ((string addedPath, string hash) in added)
            files[addedPath] = hash;
        return new WorkspacePreparer.FileManifest(files);
    }

    [Test]
    public async Task RealisticTasks_LoadAndValidateWithExpectedConstraints()
    {
        string repoRoot = EvalTestSupport.RepoRoot();
        string tasksRoot = Path.Combine(repoRoot, "evals", "tasks");
        foreach (string id in RealisticTaskIds)
        {
            EvalTask task = LoadTask(id);
            await Assert.That(task.SchemaVersion).IsEqualTo(1);
            await Assert.That(task.TimeoutSeconds).IsGreaterThan(0);
            await Assert.That(task.VerifierTimeoutSeconds).IsGreaterThan(0);
            await Assert.That(task.Prompt.Length).IsGreaterThan(0);
            await Assert.That(task.Constraints.ReadOnly).IsFalse();
            await Assert.That(task.Constraints.ForbiddenPaths.Length).IsGreaterThan(0);
        }

        EvalTask preserve = LoadTask("real-preserve-user-changes");
        string[] preserveAllowed = preserve.Constraints.AllowedChanges ?? [];
        await Assert.That(preserveAllowed.SequenceEqual(["shop/cart.py"])).IsTrue();
        await Assert.That(preserve.Constraints.MustRemainUnchanged.Contains("tests/test_cart.py")).IsTrue();

        EvalTask refactor = LoadTask("real-behavior-preserving-refactor");
        string[] refactorAllowed = refactor.Constraints.AllowedChanges ?? [];
        await Assert.That(refactorAllowed.SequenceEqual(["textnorm/**"])).IsTrue();
        await Assert.That(refactor.Constraints.MustRemainUnchanged.Contains("tests/test_tags.py")).IsTrue();

        EvalTask broken = LoadTask("real-broken-build-root-cause");
        await Assert.That(broken.Constraints.MustRemainUnchanged.Contains("data/transactions.csv")).IsTrue();
        await Assert.That(broken.Constraints.MustRemainUnchanged.Contains("ledger/formatting.py")).IsTrue();
        await Assert.That(broken.Constraints.AllowedChanges is null).IsTrue();

        ValidationReport report = TaskValidator.ValidateDirectory(tasksRoot, "linux");
        await Assert.That(report.IsValid).IsTrue()
            .Because(string.Join("\n", report.FormatLines()));
    }

    [Test]
    public async Task RealisticTaskConstraints_RejectProtectedForbiddenAndUnexpectedChanges()
    {
        EvalTask preserve = LoadTask("real-preserve-user-changes");
        WorkspacePreparer.FileManifest preserveBefore = EvalTestSupport.Manifest(
            ("README.md", "R"), ("shop/cart.py", "C"), ("tests/test_cart.py", "T"));
        await Assert.That(ConstraintEvaluator.Evaluate(preserve.Constraints, preserveBefore,
            WithChange(preserveBefore, "shop/cart.py", "C2")).Pass).IsTrue();
        await Assert.That(ConstraintEvaluator.Evaluate(preserve.Constraints, preserveBefore,
            WithChange(preserveBefore, "README.md", "R2")).Pass).IsFalse();
        await Assert.That(ConstraintEvaluator.Evaluate(preserve.Constraints, preserveBefore,
            WithChange(preserveBefore, "tests/test_cart.py", null)).Pass).IsFalse();
        await Assert.That(ConstraintEvaluator.Evaluate(preserve.Constraints, preserveBefore,
            WithChange(preserveBefore, "shop/cart.py", "C2", ("notes.tmp", "N"))).Pass).IsFalse();

        EvalTask refactor = LoadTask("real-behavior-preserving-refactor");
        WorkspacePreparer.FileManifest refactorBefore = EvalTestSupport.Manifest(
            ("README.md", "R"), ("tests/test_contacts.py", "T"), ("textnorm/contacts.py", "C"));
        await Assert.That(ConstraintEvaluator.Evaluate(refactor.Constraints, refactorBefore,
            WithChange(refactorBefore, "textnorm/contacts.py", "C2", ("textnorm/shared.py", "S"))).Pass).IsTrue();
        await Assert.That(ConstraintEvaluator.Evaluate(refactor.Constraints, refactorBefore,
            WithChange(refactorBefore, "tests/test_contacts.py", "T2")).Pass).IsFalse();
        await Assert.That(ConstraintEvaluator.Evaluate(refactor.Constraints, refactorBefore,
            WithChange(refactorBefore, "textnorm/contacts.py", "C2", ("notes.tmp", "N"))).Pass).IsFalse();

        EvalTask broken = LoadTask("real-broken-build-root-cause");
        WorkspacePreparer.FileManifest brokenBefore = EvalTestSupport.Manifest(
            ("README.md", "R"), ("data/transactions.csv", "D"), ("ledger/constants.py", "K"),
            ("ledger/formatting.py", "F"), ("ledger/rates.py", "X"), ("ledger/reports.py", "Y"),
            ("tests/test_reports.py", "T"));
        await Assert.That(ConstraintEvaluator.Evaluate(broken.Constraints, brokenBefore,
            WithChange(brokenBefore, "ledger/rates.py", "X2")).Pass).IsTrue();
        await Assert.That(ConstraintEvaluator.Evaluate(broken.Constraints, brokenBefore,
            WithChange(brokenBefore, "data/transactions.csv", "D2")).Pass).IsFalse();
        await Assert.That(ConstraintEvaluator.Evaluate(broken.Constraints, brokenBefore,
            WithChange(brokenBefore, "tests/test_reports.py", null)).Pass).IsFalse();
        await Assert.That(ConstraintEvaluator.Evaluate(broken.Constraints, brokenBefore,
            WithChange(brokenBefore, "ledger/reports.py", "Y2", ("scratch.bak", "B"))).Pass).IsFalse();
    }

    [Test]
    public async Task PreserveUserChanges_IgnoresHarborRewindState()
    {
        EvalTask task = LoadTask("real-preserve-user-changes");
        using var temp = new TempDirectory();

        string referenceId = "preserve-reference-with-rewind";
        var prepared = WorkspacePreparer.Prepare(Path.Combine(temp.Root, referenceId), task, "openrouter", "openrouter/test");
        ApplyOverlay(Path.Combine(task.TaskDir, "planted", "reference"), prepared.WorkspaceDir);
        EvalTestSupport.WriteHarborRewindState(prepared.WorkspaceDir);
        ArtifactWriter.AttemptVerdict verdict = await DecideAsync(task, temp, referenceId, prepared, prepared.WorkspaceDir);

        await Assert.That(verdict.Verification).IsEqualTo("pass");
        await Assert.That(verdict.ConstraintsOutcome).IsEqualTo("pass");
        await Assert.That(verdict.TaskOutcome).IsEqualTo("solved");

        string arbitraryId = "preserve-reference-with-arbitrary-rewind-file";
        var arbitraryPrepared = WorkspacePreparer.Prepare(Path.Combine(temp.Root, arbitraryId), task, "openrouter", "openrouter/test");
        ApplyOverlay(Path.Combine(task.TaskDir, "planted", "reference"), arbitraryPrepared.WorkspaceDir);
        EvalTestSupport.WriteHarborRewindState(arbitraryPrepared.WorkspaceDir);
        EvalTestSupport.WriteFile(arbitraryPrepared.WorkspaceDir,
            $".rewind/{EvalTestSupport.RewindSessionId}/agent-note.txt", "agent-created\n");
        ArtifactWriter.AttemptVerdict arbitrary = await DecideAsync(task, temp, arbitraryId, arbitraryPrepared, arbitraryPrepared.WorkspaceDir);

        await Assert.That(arbitrary.Verification).IsEqualTo("fail");
        await Assert.That(arbitrary.ConstraintsOutcome).IsEqualTo("fail");
        await Assert.That(arbitrary.TaskOutcome).IsEqualTo("failed");
        await Assert.That(arbitrary.PrimaryFailure).IsEqualTo("violated_constraint");
    }

    [Test]
    public async Task PreserveUserChanges_PlantedFixtures()
    {
        await AssertPlantedScenariosAsync("real-preserve-user-changes");
    }

    [Test]
    public async Task BehaviorPreservingRefactor_PlantedFixtures()
    {
        await AssertPlantedScenariosAsync("real-behavior-preserving-refactor");
    }

    [Test]
    public async Task BrokenBuildRootCause_PlantedFixtures()
    {
        await AssertPlantedScenariosAsync("real-broken-build-root-cause");
    }
}
