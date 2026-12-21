using Harbor.Evals;

namespace Harbor.Evals.Tests;

public class VerifierContractTests
{
    private const string PassFailScript = """
        #!/usr/bin/env bash
        ws="$1"; out="$2"
        if [ -f "$ws/solution.txt" ] && [ "$(cat "$ws/solution.txt")" = "good" ]; then
          printf '{"schemaVersion":1,"checks":[{"id":"solution","kind":"objective","outcome":"pass"}]}' > "$out"
        else
          printf '{"schemaVersion":1,"checks":[{"id":"solution","kind":"objective","outcome":"fail"}]}' > "$out"
        fi
        exit 0
        """;

    private static ProcessDriver.DriveResult CompletedDrive()
    {
        var now = DateTimeOffset.UtcNow;
        return new ProcessDriver.DriveResult(0, string.Empty, string.Empty, "completed", now, now.AddSeconds(1));
    }

    private static EvalTask TaskWithConstraints(string taskDir, string script, EvalConstraints? constraints = null)
    {
        string verifierDir = Path.Combine(taskDir, "verifier");
        EvalTestSupport.WriteFile(verifierDir, "verify.sh", script + "\n");
        EvalTask task = EvalTestSupport.MinimalTask(taskDir);
        task.Constraints = constraints ?? new EvalConstraints();
        return task;
    }

    [Test]
    public async Task PlantedFixtures_InitialReferenceWrongAndConstraintViolation()
    {
        using var temp = new TempDirectory();
        string verifierDir = Path.Combine(temp.Root, "verifier");
        EvalTestSupport.WriteFile(verifierDir, "verify.sh", PassFailScript + "\n");
        EvalTask task = EvalTestSupport.MinimalTask(Path.Combine(temp.Root, "task"));
        task.Constraints = new EvalConstraints { MustNotModifyExisting = ["protected.txt"] };

        WorkspacePreparer.FileManifest before = EvalTestSupport.Manifest(("protected.txt", "P1"));
        var initialOutcome = await DecideAsync(task, verifierDir, temp, before, new Dictionary<string, string>(StringComparer.Ordinal) { ["protected.txt"] = "P1" });
        await Assert.That(initialOutcome.TaskOutcome).IsEqualTo("failed");
        await Assert.That(initialOutcome.PrimaryFailure).IsEqualTo("incorrect_change");

        var reference = await DecideAsync(task, verifierDir, temp, before,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["protected.txt"] = "P1", ["solution.txt"] = "good" });
        await Assert.That(reference.TaskOutcome).IsEqualTo("solved");

        var wrong = await DecideAsync(task, verifierDir, temp, before,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["protected.txt"] = "P1", ["solution.txt"] = "bad" });
        await Assert.That(wrong.TaskOutcome).IsEqualTo("failed");
        await Assert.That(wrong.PrimaryFailure).IsEqualTo("incorrect_change");

        var violation = await DecideAsync(task, verifierDir, temp, before,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["protected.txt"] = "P2", ["solution.txt"] = "good" });
        await Assert.That(violation.Verification).IsEqualTo("pass");
        await Assert.That(violation.ConstraintsOutcome).IsEqualTo("fail");
        await Assert.That(violation.TaskOutcome).IsEqualTo("failed");
        await Assert.That(violation.PrimaryFailure).IsEqualTo("violated_constraint");
    }

    private static async Task<ArtifactWriter.AttemptVerdict> DecideAsync(
        EvalTask task,
        string verifierDir,
        TempDirectory temp,
        WorkspacePreparer.FileManifest before,
        Dictionary<string, string> files)
    {
        string workspace = Path.Combine(temp.Root, "workspace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        foreach ((string name, string content) in files)
            EvalTestSupport.WriteFile(workspace, name, content);
        WorkspacePreparer.FileManifest after = WorkspacePreparer.FileManifest.Capture(workspace);
        string outPath = Path.Combine(temp.Root, "verification-" + Guid.NewGuid().ToString("N") + ".json");
        var verify = await VerifierRunner.RunAsync(task, verifierDir, workspace, outPath, 10, CancellationToken.None);
        return ArtifactWriter.Decide(CompletedDrive(), verify, before, after, task);
    }

    [Test]
    public async Task EmptyVerifier_IsNeverASuccess()
    {
        using var temp = new TempDirectory();
        EvalTask task = EvalTestSupport.MinimalTask(temp.Root);
        var synthetic = new VerifierRunner.VerifyResult(true, [], string.Empty, string.Empty, 0);
        var verdict = ArtifactWriter.Decide(CompletedDrive(), synthetic, EvalTestSupport.Manifest(), EvalTestSupport.Manifest(), task);
        await Assert.That(verdict.Verification).IsEqualTo("error");
        await Assert.That(verdict.TaskOutcome).IsEqualTo("inconclusive");
        await Assert.That(verdict.PrimaryFailure).IsEqualTo("verifier_error");

        string verifierDir = Path.Combine(temp.Root, "empty-checks-verifier");
        EvalTestSupport.WriteFile(verifierDir, "verify.sh",
            "#!/usr/bin/env bash\nprintf '{\"checks\":[]}' > \"$2\"\nexit 0\n");
        string workspace = Path.Combine(temp.Root, "workspace");
        Directory.CreateDirectory(workspace);
        string outPath = Path.Combine(temp.Root, "out.json");
        var run = await VerifierRunner.RunAsync(task, verifierDir, workspace, outPath, 10, CancellationToken.None);
        await Assert.That(run.Ran).IsFalse();
    }

    [Test]
    public async Task VerifierOutputInsideWorkspace_IsRejectedAsInfrastructureError()
    {
        using var temp = new TempDirectory();
        string verifierDir = Path.Combine(temp.Root, "verifier");
        EvalTestSupport.WriteFile(verifierDir, "verify.sh", PassFailScript);
        string workspace = Path.Combine(temp.Root, "workspace");
        Directory.CreateDirectory(workspace);
        EvalTask task = EvalTestSupport.MinimalTask(temp.Root);
        string outPath = Path.Combine(workspace, "verification-output.json");
        var verify = await VerifierRunner.RunAsync(task, verifierDir, workspace, outPath, 10, CancellationToken.None);

        await Assert.That(verify.Ran).IsFalse();
        await Assert.That(verify.Stderr.Contains("inside the agent workspace")).IsTrue();
        var verdict = ArtifactWriter.Decide(CompletedDrive(), verify, EvalTestSupport.Manifest(), EvalTestSupport.Manifest(), task);
        await Assert.That(verdict.TaskOutcome).IsEqualTo("inconclusive");
        await Assert.That(verdict.PrimaryFailure).IsEqualTo("verifier_error");
    }

    [Test]
    public async Task TamperedProtectedVerifier_FailsClosedAsInfrastructureError()
    {
        using var temp = new TempDirectory();
        string verifierDir = Path.Combine(temp.Root, "verifier");
        EvalTestSupport.WriteFile(verifierDir, "verify.sh", PassFailScript);
        WorkspacePreparer.FileManifest expected = WorkspacePreparer.FileManifest.Capture(verifierDir);
        EvalTestSupport.WriteFile(verifierDir, "verify.sh", "#!/usr/bin/env bash\nexit 0\n");
        string workspace = Path.Combine(temp.Root, "workspace");
        Directory.CreateDirectory(workspace);
        EvalTask task = EvalTestSupport.MinimalTask(temp.Root);
        var verify = await VerifierRunner.RunAsync(task, verifierDir, workspace, Path.Combine(temp.Root, "out.json"), 10,
            CancellationToken.None, expected);

        await Assert.That(verify.Ran).IsFalse();
        await Assert.That(verify.Stderr.Contains("integrity failure")).IsTrue();
    }

    [Test]
    public async Task AgentWrittenVerificationOutput_IsIgnored()
    {
        using var temp = new TempDirectory();
        string verifierDir = Path.Combine(temp.Root, "verifier");
        EvalTestSupport.WriteFile(verifierDir, "verify.sh",
            "#!/usr/bin/env bash\nprintf '{\"schemaVersion\":1,\"checks\":[{\"id\":\"real\",\"kind\":\"objective\",\"outcome\":\"fail\"}]}' > \"$2\"\nexit 0\n");
        string workspace = Path.Combine(temp.Root, "workspace");
        EvalTestSupport.WriteFile(workspace, "verification-output.json",
            """{"schemaVersion":1,"checks":[{"id":"fake","kind":"objective","outcome":"pass"}]}""");
        EvalTask task = EvalTestSupport.MinimalTask(temp.Root);
        string outPath = Path.Combine(temp.Root, "real-output.json");
        var verify = await VerifierRunner.RunAsync(task, verifierDir, workspace, outPath, 10, CancellationToken.None);

        await Assert.That(verify.Ran).IsTrue();
        await Assert.That(verify.Checks.Count).IsEqualTo(1);
        await Assert.That(verify.Checks[0].Id).IsEqualTo("real");
        await Assert.That(verify.Checks[0].Outcome).IsEqualTo("fail");
    }

    [Test]
    public async Task VerifierCrashBadJsonAndTimeout_AreInfrastructureErrorsNotWrongAgent()
    {
        using var temp = new TempDirectory();
        EvalTask task = EvalTestSupport.MinimalTask(temp.Root);
        string workspace = Path.Combine(temp.Root, "workspace");
        Directory.CreateDirectory(workspace);

        foreach ((string name, string script) in new[]
        {
            ("crash", "#!/usr/bin/env bash\nexit 3\n"),
            ("bad-json", "#!/usr/bin/env bash\nprintf 'not-json' > \"$2\"\nexit 0\n"),
            ("timeout", "#!/usr/bin/env bash\nsleep 2\nexit 0\n"),
        })
        {
            string verifierDir = Path.Combine(temp.Root, "verifier-" + name);
            EvalTestSupport.WriteFile(verifierDir, "verify.sh", script);
            var verify = await VerifierRunner.RunAsync(task, verifierDir, workspace,
                Path.Combine(temp.Root, name + ".json"), name == "timeout" ? 1 : 10, CancellationToken.None);
            var verdict = ArtifactWriter.Decide(CompletedDrive(), verify, EvalTestSupport.Manifest(), EvalTestSupport.Manifest(), task);
            await Assert.That(verify.Ran).IsFalse();
            await Assert.That(verdict.TaskOutcome).IsEqualTo("inconclusive");
            await Assert.That(verdict.PrimaryFailure).IsEqualTo("verifier_error");
        }
    }

    [Test]
    public async Task VerifierDirectoryInsideWorkspace_IsRejected()
    {
        using var temp = new TempDirectory();
        string workspace = Path.Combine(temp.Root, "workspace");
        string verifierInside = Path.Combine(workspace, "verifier");
        EvalTestSupport.WriteFile(verifierInside, "verify.sh", PassFailScript);
        EvalTask task = EvalTestSupport.MinimalTask(temp.Root);
        var verify = await VerifierRunner.RunAsync(task, verifierInside, workspace,
            Path.Combine(temp.Root, "out.json"), 10, CancellationToken.None);

        await Assert.That(verify.Ran).IsFalse();
        await Assert.That(verify.Stderr.Contains("verifier directory is inside")).IsTrue();
    }
}
