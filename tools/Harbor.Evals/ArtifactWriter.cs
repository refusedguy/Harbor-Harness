using System.Text.Json;
using Harbor.Evals.Constraints;
using Harbor.Evals.Suites;
using Harbor.Evals.Telemetry;

namespace Harbor.Evals;

/// <summary>Writes attempt.json, manifests, patch, verification, usage, trace stats, environment + verdict.</summary>
internal static class ArtifactWriter
{
    public sealed record AttemptVerdict(
        string Execution, // completed | timed_out | crashed | harness_error
        string Verification, // pass | fail | error
        string TaskOutcome, // solved | failed | inconclusive
        string ConstraintsOutcome, // pass | fail | not_evaluated
        string? AgentClaim, // success | failure | null (manual for v0)
        bool? FalseSuccess,
        string? PrimaryFailure); // incorrect_change | broke_existing | violated_constraint | verifier_error | timeout | harness_or_crash | unknown

    // Named records replaying the previous anonymous payload shapes (issue
    // #1565 batch-4): identical JSON property names and declaration order —
    // SummaryBuilder reads attempt.json/verdict.json back by key.
    public sealed record ParserDiagnostics(List<string> unknown_lines);
    public sealed record ManifestDiff(string[] added, string[] removed, string[] changed);
    public sealed record VerificationReport(bool ran, int exit, List<VerifierRunner.CheckResult> checks);
    public sealed record AttemptRecord(
        string batch,
        string task,
        int fixture,
        int attempt,
        string harbor_commit,
        string provider,
        string model,
        string[] env_names,
        DateTimeOffset started_utc,
        DateTimeOffset ended_utc,
        double duration_s,
        int exit_code,
        string runner,
        string? profile = null,
        string? profile_fingerprint = null,
        int? seed = null,
        int workers = 1,
        string? pair_id = null,
        string? arm = null,
        string? ordering = null,
        string? suite = null,
        int? suite_version = null,
        string[]? suite_labels = null,
        int infrastructure_retries = 0,
        string? timeout_lane = null,
        int? effective_timeout_seconds = null);

    public static AttemptVerdict Decide(
        ProcessDriver.DriveResult drive,
        VerifierRunner.VerifyResult verify,
        WorkspacePreparer.FileManifest before,
        WorkspacePreparer.FileManifest after,
        EvalTask task)
    {
        bool badOutcome = verify.Checks.Any(c => c.Outcome is not ("pass" or "fail" or "inconclusive"));
        string verification = !verify.Ran || verify.Checks.Count == 0 || badOutcome ? "error"
            : verify.Checks.Any(c => c.Outcome is "fail" or "inconclusive") ? "fail"
            : "pass";

        ConstraintEvaluation constraintsEval = ConstraintEvaluator.Evaluate(task.Constraints, before, after);
        string constraints = constraintsEval.Pass ? "pass" : "fail";

        string taskOutcome = drive.Outcome != "completed" || verification == "error" ? "inconclusive"
            : verification == "pass" && constraints == "pass" ? "solved" : "failed";

        string? primary;
        if (taskOutcome == "solved")
            primary = null;
        else if (drive.Outcome != "completed")
            primary = drive.Outcome == "timed_out" ? "timeout" : "harness_or_crash";
        else if (verification == "error")
            primary = "verifier_error";
        else if (constraints == "fail")
            primary = "violated_constraint";
        else if (verification == "fail")
            primary = "incorrect_change";
        else
            primary = "unknown";

        return new AttemptVerdict(drive.Outcome, verification, taskOutcome, constraints, null, null, primary);
    }

    public static void WriteAll(
        string attemptRoot,
        EvalTask task,
        EvalProfile profile,
        ProcessDriver.DriveResult drive,
        EventParser.ParsedEvents events,
        WorkspacePreparer.FileManifest before,
        WorkspacePreparer.FileManifest after,
        VerifierRunner.VerifyResult verify,
        AttemptVerdict verdict,
        string batchId,
        int attempt,
        AttemptUsage usage,
        TraceStatsArtifact traceStats,
        SecretRedactor redactor,
        int? seed,
        int workers,
        SuiteManifest? suite = null,
        string? pairId = null,
        string? arm = null,
        string? ordering = null,
        int infrastructureRetries = 0,
        string? timeoutLane = null,
        int? effectiveTimeoutSeconds = null)
    {
        File.WriteAllText(Path.Combine(attemptRoot, "stdout.raw.log"), redactor.Redact(drive.Stdout));
        File.WriteAllText(Path.Combine(attemptRoot, "stderr.raw.log"), redactor.Redact(drive.Stderr));
        File.WriteAllLines(Path.Combine(attemptRoot, "events.jsonl"), events.JsonLines.Select(redactor.Redact));
        File.WriteAllText(Path.Combine(attemptRoot, "parser-diagnostics.json"),
            JsonSerializer.Serialize(new ParserDiagnostics(events.Unknown.Select(redactor.Redact).ToList()), ArtifactJsonContext.Default.ParserDiagnostics));
        File.WriteAllText(Path.Combine(attemptRoot, "initial-manifest.json"),
            JsonSerializer.Serialize(before.Files, ArtifactJsonContext.Default.DictionaryStringString));
        File.WriteAllText(Path.Combine(attemptRoot, "final-manifest.json"),
            JsonSerializer.Serialize(after.Files, ArtifactJsonContext.Default.DictionaryStringString));
        File.WriteAllText(Path.Combine(attemptRoot, "changes.json"),
            JsonSerializer.Serialize(DiffManifests(before, after), ArtifactJsonContext.Default.ManifestDiff));
        File.WriteAllText(Path.Combine(attemptRoot, "verification.json"),
            JsonSerializer.Serialize(new VerificationReport(verify.Ran, verify.ExitCode, verify.Checks), ArtifactJsonContext.Default.VerificationReport));
        File.WriteAllText(Path.Combine(attemptRoot, "verifier.stdout.log"), redactor.Redact(verify.Stdout));
        File.WriteAllText(Path.Combine(attemptRoot, "verifier.stderr.log"), redactor.Redact(verify.Stderr));
        File.WriteAllText(Path.Combine(attemptRoot, "usage.json"),
            JsonSerializer.Serialize(usage, ArtifactJsonContext.Default.AttemptUsage));
        File.WriteAllText(Path.Combine(attemptRoot, "trace-stats.json"),
            JsonSerializer.Serialize(traceStats, ArtifactJsonContext.Default.TraceStatsArtifact));
        File.WriteAllText(Path.Combine(attemptRoot, "environment.json"),
            JsonSerializer.Serialize(EnvironmentProbe.Describe(task.SkillsFixture), ArtifactJsonContext.Default.EvalEnvironment));
        File.WriteAllText(Path.Combine(attemptRoot, "attempt.json"),
            JsonSerializer.Serialize(new AttemptRecord(
                batch: batchId,
                task: task.Id,
                fixture: task.FixtureVersion,
                attempt: attempt,
                harbor_commit: GitCommit(profile.RepoRoot),
                provider: profile.Provider,
                model: profile.Model,
                // Config fingerprint only: env NAMES, never values (no secrets in artifacts).
                env_names: profile.Harbor.Env.Keys
                    .Concat(ProcessDriver.PassthroughNames())
                    .Concat(["HOME", "USERPROFILE"])
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(k => k, StringComparer.Ordinal)
                    .ToArray(),
                started_utc: drive.StartedUtc,
                ended_utc: drive.EndedUtc,
                duration_s: (drive.EndedUtc - drive.StartedUtc).TotalSeconds,
                exit_code: drive.ExitCode,
                runner: "Harbor.Evals v1",
                profile: RelativeProfilePath(profile),
                profile_fingerprint: profile.ProfileFingerprint,
                seed: seed,
                workers: workers,
                pair_id: pairId,
                arm: arm,
                ordering: ordering,
                suite: suite?.Id,
                suite_version: suite?.Version,
                suite_labels: suite?.Labels.ToArray(),
                infrastructure_retries: infrastructureRetries,
                timeout_lane: timeoutLane,
                effective_timeout_seconds: effectiveTimeoutSeconds), ArtifactJsonContext.Default.AttemptRecord));
        File.WriteAllText(Path.Combine(attemptRoot, "verdict.json"),
            JsonSerializer.Serialize(verdict, ArtifactJsonContext.Default.AttemptVerdict));
    }

    public static void WriteHarnessError(
        string attemptRoot,
        EvalTask task,
        EvalProfile profile,
        string batchId,
        int attempt,
        int? seed,
        int workers,
        SuiteManifest? suite = null,
        string? pairId = null,
        string? arm = null,
        string? ordering = null,
        int infrastructureRetries = 0,
        string? timeoutLane = null,
        int? effectiveTimeoutSeconds = null)
    {
        Directory.CreateDirectory(attemptRoot);
        var now = DateTimeOffset.UtcNow;
        File.WriteAllText(Path.Combine(attemptRoot, "attempt.json"),
            JsonSerializer.Serialize(new AttemptRecord(
                batch: batchId,
                task: task.Id,
                fixture: task.FixtureVersion,
                attempt: attempt,
                harbor_commit: GitCommit(profile.RepoRoot),
                provider: profile.Provider,
                model: profile.Model,
                env_names: profile.Harbor.Env.Keys
                    .Concat(ProcessDriver.PassthroughNames())
                    .Concat(["HOME", "USERPROFILE"])
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(k => k, StringComparer.Ordinal)
                    .ToArray(),
                started_utc: now,
                ended_utc: now,
                duration_s: 0,
                exit_code: -1,
                runner: "Harbor.Evals v1",
                profile: RelativeProfilePath(profile),
                profile_fingerprint: profile.ProfileFingerprint,
                seed: seed,
                workers: workers,
                pair_id: pairId,
                arm: arm,
                ordering: ordering,
                suite: suite?.Id,
                suite_version: suite?.Version,
                suite_labels: suite?.Labels.ToArray(),
                infrastructure_retries: infrastructureRetries,
                timeout_lane: timeoutLane,
                effective_timeout_seconds: effectiveTimeoutSeconds), ArtifactJsonContext.Default.AttemptRecord));
        var verdict = new AttemptVerdict("harness_error", "error", "inconclusive", "not_evaluated", null, null, "harness_error");
        File.WriteAllText(Path.Combine(attemptRoot, "verdict.json"),
            JsonSerializer.Serialize(verdict, ArtifactJsonContext.Default.AttemptVerdict));
    }

    public static string? RelativeProfilePath(EvalProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.ProfilePath))
            return null;
        if (!string.IsNullOrWhiteSpace(profile.RepoRoot)
            && Validation.EvalPath.IsWithin(profile.RepoRoot, profile.ProfilePath))
            return Validation.EvalPath.Normalize(Path.GetRelativePath(profile.RepoRoot, profile.ProfilePath));
        return Path.GetFileName(profile.ProfilePath);
    }

    private static ManifestDiff DiffManifests(WorkspacePreparer.FileManifest before, WorkspacePreparer.FileManifest after)
    {
        var added = after.Files.Keys.Except(before.Files.Keys, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        var removed = before.Files.Keys.Except(after.Files.Keys, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        var changed = after.Files.Keys.Intersect(before.Files.Keys, StringComparer.Ordinal)
            .Where(k => !string.Equals(after.Files[k], before.Files[k], StringComparison.Ordinal))
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToArray();
        return new ManifestDiff(added, removed, changed);
    }

    public static string GitCommit(string repoRoot)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("git", "rev-parse --short HEAD")
            {
                WorkingDirectory = repoRoot,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            using var p = System.Diagnostics.Process.Start(psi);
            string? sha = p?.StandardOutput.ReadToEnd().Trim();
            p?.WaitForExit();
            return string.IsNullOrWhiteSpace(sha) ? "unknown" : sha;
        }
        catch
        {
            return "unknown";
        }
    }
}
