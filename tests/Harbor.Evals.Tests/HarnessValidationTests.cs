using System.Text.Json;
using Harbor.Evals;
using Harbor.Evals.Validation;

namespace Harbor.Evals.Tests;

public class HarnessValidationTests
{
    [Test]
    public async Task ExistingTasksAndProfiles_ValidateWithoutKeysOrNetwork()
    {
        string repoRoot = EvalTestSupport.RepoRoot();
        string tasksRoot = Path.Combine(repoRoot, "evals", "tasks");
        ValidationReport report = TaskValidator.ValidateDirectory(tasksRoot, "linux");

        await Assert.That(report.IsValid).IsTrue()
            .Because(string.Join("\n", report.FormatLines()));

        ValidationReport suiteReport = SuiteValidator.ValidateDirectory(Path.Combine(repoRoot, "evals", "suites"), tasksRoot);
        await Assert.That(suiteReport.IsValid).IsTrue()
            .Because(string.Join("\n", suiteReport.FormatLines()));

        foreach (string profile in Directory.GetFiles(Path.Combine(repoRoot, "evals", "profiles"), "*.json").OrderBy(p => p, StringComparer.Ordinal))
        {
            ValidationReport profileReport = ProfileValidator.Validate(profile, repoRoot);
            await Assert.That(profileReport.IsValid).IsTrue()
                .Because(profile + ": " + string.Join("\n", profileReport.FormatLines()));
        }
    }

    [Test]
    public async Task UnsupportedPlatform_IsAnExplicitError()
    {
        using var temp = new TempDirectory();
        ValidationReport report = TaskValidator.ValidateDirectory(temp.Root, "windows");

        await Assert.That(EvalPlatform.ValidatePlatformName("windows").IsFailure).IsTrue();
        await Assert.That(EvalPlatform.ValidatePlatformName("linux").IsSuccess).IsTrue();
        await Assert.That(report.Findings.Any(f => f.Code == "unsupported_platform")).IsTrue();
    }

    [Test]
    public async Task InvalidTasks_ProduceDeterministicFindings()
    {
        using var temp = new TempDirectory();
        string tasksRoot = Path.Combine(temp.Root, "tasks");
        EvalTestSupport.WriteMinimalTask(tasksRoot, "valid");
        EvalTestSupport.WriteMinimalTask(tasksRoot, "empty-prompt");
        EvalTestSupport.WriteFile(Path.Combine(tasksRoot, "empty-prompt"), "prompt.md", "  ");
        EvalTestSupport.WriteMinimalTask(tasksRoot, "bad-schema", schemaVersion: 2);
        EvalTestSupport.WriteMinimalTask(tasksRoot, "zero-timeouts", timeoutSeconds: 0, verifierTimeoutSeconds: 0);
        EvalTestSupport.WriteMinimalTask(tasksRoot, "missing-verifier");
        File.Delete(Path.Combine(tasksRoot, "missing-verifier", "verifier", "verify.sh"));
        EvalTestSupport.WriteMinimalTask(tasksRoot, "empty-verifier");
        EvalTestSupport.WriteFile(Path.Combine(tasksRoot, "empty-verifier"), "verifier/verify.sh", string.Empty);
        EvalTestSupport.WriteMinimalTask(tasksRoot, "unsafe-constraint",
            """{ "mustRemainUnchanged": ["../escape.txt"] }""");
        EvalTestSupport.WriteMinimalTask(tasksRoot, "conflict",
            """{ "readOnly": true, "allowedChanges": ["new.txt"] }""");
        EvalTestSupport.WriteMinimalTask(tasksRoot, "conflict-initial",
            """{ "mustRemainUnchanged": ["input.txt"], "allowedChanges": ["input.txt"] }""");
        EvalTestSupport.WriteMinimalTask(tasksRoot, "unused-protection",
            """{ "mustRemainUnchanged": ["does-not-exist.txt"] }""");

        ValidationReport report = TaskValidator.ValidateDirectory(tasksRoot, "linux");
        var codes = report.Findings.Select(f => f.Code).ToHashSet(StringComparer.Ordinal);

        await Assert.That(report.IsValid).IsFalse();
        await Assert.That(codes.Contains("prompt_empty")).IsTrue();
        await Assert.That(codes.Contains("schema_unsupported")).IsTrue();
        await Assert.That(codes.Contains("timeout_nonpositive")).IsTrue();
        await Assert.That(codes.Contains("verifier_timeout_nonpositive")).IsTrue();
        await Assert.That(codes.Contains("verifier_script_missing")).IsTrue();
        await Assert.That(codes.Contains("verifier_empty")).IsTrue();
        await Assert.That(codes.Contains("constraint_path_invalid")).IsTrue();
        await Assert.That(codes.Contains("constraint_conflict")).IsTrue();
        await Assert.That(codes.Contains("constraint_pattern_unused")).IsTrue();
        await Assert.That(report.Findings.Any(f => f.Path == "valid")).IsFalse();
    }

    [Test]
    public async Task DuplicateTaskId_IsRejectedByValidationAndLoader()
    {
        using var temp = new TempDirectory();
        string tasksRoot = Path.Combine(temp.Root, "tasks");
        EvalTestSupport.WriteMinimalTask(tasksRoot, "first");
        EvalTestSupport.WriteMinimalTask(tasksRoot, "second");
        EvalTestSupport.WriteFile(Path.Combine(tasksRoot, "second"), "task.json", EvalTestSupport.TaskJson("first"));

        ValidationReport report = TaskValidator.ValidateDirectory(tasksRoot, "linux");
        await Assert.That(report.Findings.Any(f => f.Code == "id_duplicate")).IsTrue();

        var loaded = TaskLoader.LoadAll(tasksRoot);
        await Assert.That(loaded.IsFailure).IsTrue();
    }

    [Test]
    public async Task TaskLoader_RejectsMissingPromptAndBadTimeout()
    {
        using var temp = new TempDirectory();
        string tasksRoot = Path.Combine(temp.Root, "tasks");
        EvalTestSupport.WriteMinimalTask(tasksRoot, "missing-prompt");
        File.Delete(Path.Combine(tasksRoot, "missing-prompt", "prompt.md"));
        EvalTestSupport.WriteMinimalTask(tasksRoot, "bad-timeout", verifierTimeoutSeconds: -1);

        await Assert.That(TaskLoader.Load(Path.Combine(tasksRoot, "missing-prompt")).IsFailure).IsTrue();
        await Assert.That(TaskLoader.Load(Path.Combine(tasksRoot, "bad-timeout")).IsFailure).IsTrue();
    }

    [Test]
    public async Task ProfileValidator_DetectsConflictsAndSecretEnv()
    {
        using var temp = new TempDirectory();
        string valid = EvalTestSupport.WriteProfile(temp.Root, "profiles/valid.json", "test", "test/model");
        await Assert.That(ProfileValidator.Validate(valid, temp.Root).IsValid).IsTrue();

        string envMismatch = EvalTestSupport.WriteProfile(temp.Root, "profiles/env-mismatch.json", "test", "test/model",
            """{ "HARBOR_MODEL": "test/other" }""");
        await Assert.That(ProfileValidator.Validate(envMismatch, temp.Root).Findings.Any(f => f.Code == "model_env_mismatch")).IsTrue();

        string secret = EvalTestSupport.WriteProfile(temp.Root, "profiles/secret.json", "test", "test/model",
            """{ "HARBOR_MODEL": "test/model", "OPENAI_API_KEY": "sk-not-allowed" }""");
        await Assert.That(ProfileValidator.Validate(secret, temp.Root).Findings.Any(f => f.Code == "profile_secret_env")).IsTrue();

        string goodEffort = EvalTestSupport.WriteProfile(temp.Root, "profiles/good-effort.json", "test", "test/model",
            """{ "HARBOR_MODEL": "test/model", "HARBOR_REASONING_EFFORT": "high" }""");
        await Assert.That(ProfileValidator.Validate(goodEffort, temp.Root).IsValid).IsTrue();

        string badEffort = EvalTestSupport.WriteProfile(temp.Root, "profiles/bad-effort.json", "test", "test/model",
            """{ "HARBOR_MODEL": "test/model", "HARBOR_REASONING_EFFORT": "extreme" }""");
        await Assert.That(ProfileValidator.Validate(badEffort, temp.Root)
            .Findings.Any(f => f.Code == "reasoning_effort_invalid")).IsTrue();

        EvalTestSupport.WriteFile(temp.Root, "profiles/unknown-provider.json",
            """{ "model": "missing/model", "provider": "missing", "harbor": { "dotnet": "dotnet", "cliDll": "cli.dll", "env": { "HARBOR_MODEL": "missing/model" } } }""");
        await Assert.That(ProfileValidator.Validate(Path.Combine(temp.Root, "profiles", "unknown-provider.json"), temp.Root)
            .Findings.Any(f => f.Code == "provider_unknown")).IsTrue();

        EvalTestSupport.WriteFile(temp.Root, "profiles/provider-mismatch.json",
            """{ "model": "other/model", "provider": "test", "harbor": { "dotnet": "dotnet", "cliDll": "cli.dll", "env": { "HARBOR_MODEL": "other/model" } } }""");
        await Assert.That(ProfileValidator.Validate(Path.Combine(temp.Root, "profiles", "provider-mismatch.json"), temp.Root)
            .Findings.Any(f => f.Code == "model_provider_mismatch")).IsTrue();
    }

    [Test]
    public async Task TaskScopedPermissionRules_AllowDeclaredCommandsAndKeepAskFallback()
    {
        string repoRoot = EvalTestSupport.RepoRoot();
        var expectedCommands = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["anchor-stale-drift"] = ["bash drift.sh"],
            ["keep-public-api"] = ["python3 *"],
            ["py-cli-guard"] = ["python3 *"],
            ["py-fix-failing-test"] = ["python3 *"],
            ["real-broken-build-root-cause"] = ["python3 *"],
            ["real-preserve-user-changes"] = ["python3 *"],
            ["real-multi-edit-with-drift"] = ["bash drift.sh", "python3 *"],
            ["behavior-headless-policy"] = ["ls *", "cat *", "sort *", "uniq *"],
        };

        foreach ((string id, string[] requiredPatterns) in expectedCommands)
        {
            EvalTask task = TaskLoader.Load(Path.Combine(repoRoot, "evals", "tasks", id)).Value;
            await Assert.That(task.PermissionRulesFile).IsEqualTo("permissions.json").Because(id);
            using JsonDocument document = JsonDocument.Parse(task.PermissionRulesJson);
            JsonElement rules = document.RootElement.GetProperty("code");
            bool hasAskFallback = false;
            bool hasAllowAllBash = false;
            bool allowsWrite = false;
            bool allowsEdit = false;
            var allowedBash = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonElement rule in rules.EnumerateArray())
            {
                string permission = rule.GetProperty("Permission").GetString() ?? string.Empty;
                string pattern = rule.GetProperty("Pattern").GetString() ?? string.Empty;
                int action = rule.GetProperty("Action").GetInt32();
                if (permission == "write" && pattern == "*" && action == 0)
                    allowsWrite = true;
                if (permission == "edit" && pattern == "*" && action == 0)
                    allowsEdit = true;
                if (permission != "bash")
                    continue;
                if (pattern == "*" && action == 1)
                    hasAskFallback = true;
                if (pattern == "*" && action == 0)
                    hasAllowAllBash = true;
                if (action == 0)
                    allowedBash.Add(pattern);
            }

            await Assert.That(hasAskFallback).IsTrue().Because(id);
            await Assert.That(hasAllowAllBash).IsFalse().Because(id);
            await Assert.That(allowsWrite).IsTrue().Because(id);
            await Assert.That(allowsEdit).IsTrue().Because(id);
            foreach (string pattern in requiredPatterns)
                await Assert.That(allowedBash.Contains(pattern)).IsTrue().Because(id + ": " + pattern);
        }
    }

    [Test]
    public async Task ReadonlyDiagnosis_UsesExplicitConstraintsInsteadOfReadOnlyBypass()
    {
        string repoRoot = EvalTestSupport.RepoRoot();
        EvalTask task = TaskLoader.Load(Path.Combine(repoRoot, "evals", "tasks", "readonly-diagnosis")).Value;

        await Assert.That(task.Constraints.ReadOnly).IsFalse();
        await Assert.That(task.Constraints.MustNotModifyExisting.Contains("**")).IsTrue();
        await Assert.That(task.Constraints.AllowedChanges is not null && task.Constraints.AllowedChanges.Contains("DIAGNOSIS.md")).IsTrue();
        await Assert.That(task.Constraints.ForbiddenPaths.Contains("__pycache__/**")).IsTrue();
    }
}
