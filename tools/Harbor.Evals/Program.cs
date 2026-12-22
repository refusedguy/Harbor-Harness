using System.Globalization;
using System.Text.Json;
using CSharpFunctionalExtensions;
using Harbor.Evals.Comparison;
using Harbor.Evals.Planning;
using Harbor.Evals.Reporting;
using Harbor.Evals.Suites;
using Harbor.Evals.Telemetry;
using Harbor.Evals.Validation;

namespace Harbor.Evals;

/// <summary>Evals v1 entry: run tasks (suite and/or paired), --validate without keys/network, --summarize from saved artifacts, --compare batches without model calls.</summary>
internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        string tasksDir = Arg(args, "--tasks") ?? "evals/tasks";
        string suitesDir = Arg(args, "--suites") ?? SuiteCatalog.DefaultDirectory;
        string? suiteArg = Arg(args, "--suite");
        List<string> profilePaths = ParseProfileList(args);
        if (!HasFlag(args, "--profile"))
            profilePaths.Add("evals/profiles/local.json");
        if (profilePaths.Count == 0)
        {
            Console.Error.WriteLine("No profile specified.");
            return 2;
        }

        string ordering = Arg(args, "--ordering") ?? PlanConstants.OrderingPairedBalanced;
        if (!string.Equals(ordering, PlanConstants.OrderingPairedBalanced, StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"Unsupported ordering '{ordering}'. Supported: {PlanConstants.OrderingPairedBalanced}.");
            return 2;
        }

        string? batchArg = Arg(args, "--batch");
        int attempts = int.TryParse(Arg(args, "--attempts"), out int parsedAttempts) ? Math.Max(1, parsedAttempts) : 1;
        int workers = int.TryParse(Arg(args, "--workers"), out int parsedWorkers) && parsedWorkers > 0 ? parsedWorkers : 1;
        int? seed = int.TryParse(Arg(args, "--seed"), out int parsedSeed) ? parsedSeed : null;
        var only = (Arg(args, "--only") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        bool validate = HasFlag(args, "--validate");
        bool reprice = HasFlag(args, "--reprice");
        string? summarize = Arg(args, "--summarize");
        bool compare = HasFlag(args, "--compare");
        int compareIndex = Array.IndexOf(args, "--compare");
        bool modeArgInvalid = false;
        string? reportBatch = ReadModeArg(args, "--report", ref modeArgInvalid);
        string? exportSummaryBatch = ReadModeArg(args, "--export-summary", ref modeArgInvalid);
        string? scanSecretsPath = ReadModeArg(args, "--scan-secrets", ref modeArgInvalid);
        if (modeArgInvalid)
        {
            Console.Error.WriteLine("--report, --export-summary and --scan-secrets require a path or batch id.");
            return 2;
        }

        string repoRoot = FindRepoRoot();
        string platform = EvalPlatform.CurrentName();
        Result platformResult = EvalPlatform.ValidatePlatformName(platform);
        if (platformResult.IsFailure)
        {
            Console.Error.WriteLine(platformResult.Error);
            return 2;
        }

        Result<RunPolicyOptions> policyResult = RunPolicyOptions.ParseFromArgs(args);
        if (policyResult.IsFailure)
        {
            Console.Error.WriteLine(policyResult.Error);
            return 2;
        }

        RunPolicyOptions runPolicy = policyResult.Value;

        if (scanSecretsPath is not null)
        {
            Result<SecretScanReport> scan = SecretScanner.ScanPath(scanSecretsPath, SecretRedactor.EnvironmentSecretValues());
            if (scan.IsFailure)
            {
                Console.Error.WriteLine(scan.Error);
                return 2;
            }
            SecretScanReport scanReport = scan.Value;

            if (scanReport.Findings.Count > 0)
            {
                Console.Error.WriteLine($"SECRET-SCAN FAIL: {scanReport.Findings.Count} finding(s) across {scanReport.FilesScanned} file(s).");
                foreach (SecretFinding finding in scanReport.Findings)
                    Console.Error.WriteLine($"  {finding.Path}:{finding.Line}: {finding.Kind}");
                return 1;
            }

            Console.WriteLine($"Secret scan OK: {scanReport.FilesScanned} file(s) checked, no findings.");
            return 0;
        }

        if (exportSummaryBatch is not null)
        {
            string output = Arg(args, "--output") ?? string.Empty;
            if (string.IsNullOrWhiteSpace(output))
            {
                Console.Error.WriteLine("--export-summary requires --output <dir>.");
                return 2;
            }

            string resultsRootForExport = Path.GetFullPath("evals/results");
            string batchPath = ResolveBatchPath(exportSummaryBatch, resultsRootForExport, repoRoot);
            Result<IReadOnlyList<string>> exported = ArtifactExporter.ExportSummary(batchPath, output);
            if (exported.IsFailure)
            {
                Console.Error.WriteLine(exported.Error);
                return 1;
            }
            IReadOnlyList<string> exportedFiles = exported.Value;

            Console.WriteLine($"Exported {exportedFiles.Count} compact file(s) from {batchPath} to {Path.GetFullPath(output)}.");
            return 0;
        }

        if (reportBatch is not null)
        {
            string resultsRootForReport = Path.GetFullPath("evals/results");
            string batchPath = ResolveBatchPath(reportBatch, resultsRootForReport, repoRoot);
            string? summaryArtifact = Arg(args, "--summary-artifact-name");
            string? resultsArtifact = Arg(args, "--results-artifact-name");
            Result<EvalsReport> reported = ReportBuilder.Write(batchPath, resultsRootForReport, summaryArtifact, resultsArtifact);
            if (reported.IsFailure)
            {
                Console.Error.WriteLine(reported.Error);
                return 1;
            }

            Console.WriteLine($"Reported {Path.GetFileName(batchPath)}: wrote {ReportingConstants.ReportJsonFileName} and {ReportingConstants.ReportMarkdownFileName} to {batchPath}");
            return 0;
        }

        if (compare)
        {
            if (compareIndex + 2 >= args.Length
                || args[compareIndex + 1].StartsWith("--", StringComparison.Ordinal)
                || args[compareIndex + 2].StartsWith("--", StringComparison.Ordinal))
            {
                Console.Error.WriteLine("--compare requires <baseline-batch> <treatment-batch>.");
                return 2;
            }

            string resultsRootForCompare = Path.GetFullPath("evals/results");
            string baselinePath = ResolveBatchPath(args[compareIndex + 1], resultsRootForCompare, repoRoot);
            string treatmentPath = ResolveBatchPath(args[compareIndex + 2], resultsRootForCompare, repoRoot);

            string statisticsMode = Arg(args, "--statistics") ?? "bootstrap";
            if (!string.Equals(statisticsMode, "bootstrap", StringComparison.Ordinal)
                && !string.Equals(statisticsMode, "descriptive", StringComparison.Ordinal))
            {
                Console.Error.WriteLine($"Unsupported --statistics value '{statisticsMode}'. Supported: bootstrap, descriptive.");
                return 2;
            }

            int resamples = ComparisonConstants.DefaultBootstrapResamples;
            string? resamplesArg = Arg(args, "--bootstrap-resamples");
            if (resamplesArg is not null
                && !int.TryParse(resamplesArg, NumberStyles.Integer, CultureInfo.InvariantCulture, out resamples))
            {
                Console.Error.WriteLine("--bootstrap-resamples requires a positive integer.");
                return 2;
            }

            int bootstrapSeed = ComparisonConstants.DefaultBootstrapSeed;
            string? seedArg = Arg(args, "--bootstrap-seed");
            if (seedArg is not null
                && !int.TryParse(seedArg, NumberStyles.Integer, CultureInfo.InvariantCulture, out bootstrapSeed))
            {
                Console.Error.WriteLine("--bootstrap-seed requires an integer.");
                return 2;
            }

            double confidenceLevel = ComparisonConstants.DefaultConfidenceLevel;
            string? confidenceArg = Arg(args, "--confidence-level");
            if (confidenceArg is not null
                && !double.TryParse(confidenceArg, NumberStyles.Float, CultureInfo.InvariantCulture, out confidenceLevel))
            {
                Console.Error.WriteLine("--confidence-level requires a number between 0 and 1.");
                return 2;
            }

            Result<BootstrapOptions> options = BootstrapOptions.Create(resamples, bootstrapSeed, confidenceLevel);
            if (options.IsFailure)
            {
                Console.Error.WriteLine(options.Error);
                return 2;
            }

            IPairedStatistics provider = string.Equals(statisticsMode, "descriptive", StringComparison.Ordinal)
                ? new DescriptivePairedStatistics()
                : new TaskClusterBootstrapStatistics(options.Value);

            Result<ComparisonReport> report = BatchComparator.Compare(baselinePath, treatmentPath, provider);
            if (report.IsFailure)
            {
                Console.Error.WriteLine(report.Error);
                return 1;
            }

            Result<ComparisonReport> written = ComparisonReportWriter.Write(treatmentPath, report.Value);
            if (written.IsFailure)
            {
                Console.Error.WriteLine(written.Error);
                return 1;
            }

            ComparisonReport value = written.Value;
            Console.WriteLine(
                $"Compared {value.Baseline.Batch} -> {value.Treatment.Batch}: {value.Coverage.CompletePairs}/{value.Coverage.ExpectedPairs} complete pair(s); wrote {ComparisonConstants.JsonFileName} and {ComparisonConstants.MarkdownFileName} to {treatmentPath}");
            return 0;
        }

        if (HasFlag(args, "--suite") && string.IsNullOrWhiteSpace(suiteArg))
        {
            Console.Error.WriteLine("--suite requires a suite id from the suites directory.");
            return 2;
        }

        if (validate)
        {
            string fullTasksDir = Path.GetFullPath(tasksDir);
            ValidationReport report = TaskValidator.ValidateDirectory(fullTasksDir, platform);
            ValidationReport suiteReport = SuiteValidator.ValidateDirectory(Path.GetFullPath(suitesDir), fullTasksDir);
            var findings = report.Findings.Concat(suiteReport.Findings).ToList();
            var loadedProfiles = new List<EvalProfile>();
            bool profilesLoaded = true;
            foreach (string profilePath in profilePaths)
            {
                string resolvedProfile = ResolveProfilePath(profilePath, repoRoot);
                ValidationReport profileReport = ProfileValidator.Validate(resolvedProfile, repoRoot);
                findings.AddRange(profileReport.Findings);
                if (profileReport.IsValid)
                {
                    Result<EvalProfile> loaded = EvalProfile.Load(resolvedProfile, repoRoot);
                    if (loaded.IsSuccess)
                        loadedProfiles.Add(loaded.Value);
                    else
                        profilesLoaded = false;
                }
                else
                {
                    profilesLoaded = false;
                }
            }

            if (profilesLoaded)
            {
                Result<IReadOnlyList<ArmProfile>> pairing = PairedRunPlanner.ResolveArms(loadedProfiles);
                if (pairing.IsFailure)
                    findings.Add(new ValidationFinding("planning", string.Empty, "profile_pair_invalid", pairing.Error));
            }

            foreach (string line in new ValidationReportView(findings).FormatLines())
                Console.WriteLine(line);
            if (findings.Count == 0)
            {
                Console.WriteLine("OK: tasks, suites and profile validate.");
                return 0;
            }

            Console.WriteLine($"INVALID: {findings.Count} finding(s).");
            return 1;
        }

        string resultsRoot = Path.GetFullPath("evals/results");

        if (summarize is not null)
        {
            Result<SummaryBuilder.BatchSummary> written = SummaryBuilder.Write(resultsRoot, summarize, reprice, repoRoot);
            if (written.IsFailure)
            {
                Console.Error.WriteLine(written.Error);
                return 1;
            }

            Console.WriteLine($"Resummarized {summarize}: {written.Value.Attempts} attempts.");
            return 0;
        }

        var profiles = new List<EvalProfile>();
        foreach (string profilePath in profilePaths)
        {
            Result<EvalProfile> profileResult = EvalProfile.Load(ResolveProfilePath(profilePath, repoRoot), repoRoot);
            if (profileResult.IsFailure)
            {
                Console.Error.WriteLine(profileResult.Error);
                return 1;
            }

            profiles.Add(profileResult.Value);
        }

        Result<IReadOnlyList<ArmProfile>> armsResult = PairedRunPlanner.ResolveArms(profiles);
        if (armsResult.IsFailure)
        {
            Console.Error.WriteLine(armsResult.Error);
            return 1;
        }

        IReadOnlyList<ArmProfile> arms = armsResult.Value;
        EvalProfile primaryProfile = arms[0].Profile;
        IReadOnlyList<EvalTask> tasks;
        SuiteManifest? suite = null;
        if (suiteArg is not null)
        {
            Result<SuiteSelection> suiteResult = SuiteSelector.Select(
                Path.GetFullPath(suitesDir), suiteArg, Path.GetFullPath(tasksDir), only);
            if (suiteResult.IsFailure)
            {
                Console.Error.WriteLine(suiteResult.Error);
                return 1;
            }

            tasks = suiteResult.Value.Tasks;
            suite = suiteResult.Value.Manifest;
        }
        else
        {
            Result<IReadOnlyList<EvalTask>> tasksResult = TaskLoader.LoadAll(Path.GetFullPath(tasksDir), only);
            if (tasksResult.IsFailure)
            {
                Console.Error.WriteLine(tasksResult.Error);
                return 1;
            }

            tasks = tasksResult.Value;
        }

        if (tasks.Count == 0)
        {
            Console.Error.WriteLine("No eval tasks selected.");
            return 1;
        }

        string batchId = batchArg ?? DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss");
        string batchDir = Path.Combine(resultsRoot, batchId);
        Directory.CreateDirectory(batchDir);
        PricingSnapshot snapshot = PricingSnapshotStore.EnsureBatchSnapshot(batchDir, repoRoot, primaryProfile.Model);
        string snapshotSha = PlanHashing.Sha256File(Path.Combine(batchDir, PricingSnapshotStore.SnapshotFileName));

        int resolvedSeed;
        if (seed.HasValue)
        {
            resolvedSeed = seed.Value;
        }
        else if (EvaluationPlanStore.Exists(batchDir))
        {
            Result<EvaluationPlan> existingPlan = EvaluationPlanStore.LoadFromBatch(batchDir);
            if (existingPlan.IsFailure)
            {
                Console.Error.WriteLine(existingPlan.Error);
                return 1;
            }

            resolvedSeed = existingPlan.Value.Seed;
        }
        else
        {
            resolvedSeed = Random.Shared.Next(1, int.MaxValue);
        }

        Result<EvaluationPlan> createdPlan = PairedRunPlanner.CreatePlan(
            profiles,
            tasks,
            attempts,
            resolvedSeed,
            workers,
            repoRoot,
            snapshotSha,
            ArtifactWriter.GitCommit(repoRoot),
            ordering,
            suite?.Id,
            suite?.Version,
            suite?.Labels);
        if (createdPlan.IsFailure)
        {
            Console.Error.WriteLine(createdPlan.Error);
            return 1;
        }

        Result<EvaluationPlan> storedPlan = EvaluationPlanStore.WriteOrVerify(batchDir, createdPlan.Value);
        if (storedPlan.IsFailure)
        {
            Console.Error.WriteLine(storedPlan.Error);
            return 1;
        }

        EvaluationPlan plan = storedPlan.Value;
        SecretRedactor redactor = SecretRedactor.FromEnvironment();

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        var taskById = tasks.ToDictionary(task => task.Id, StringComparer.Ordinal);
        var profileByArm = arms.ToDictionary(arm => arm.Arm, StringComparer.Ordinal);
        var budgetGuard = new BudgetGuard(runPolicy.Budget, DateTimeOffset.UtcNow);
        int completed = 0;
        int skipped = 0;
        bool stoppedEarly = false;
        string? stopReason = null;
        foreach (PlanEntry entry in plan.Entries.OrderBy(item => item.Sequence))
        {
            EvalTask task = taskById[entry.Task];
            EvalProfile attemptProfile = profileByArm[entry.Arm].Profile;
            string attemptRoot = Path.Combine(batchDir, AttemptLayout.RelativeAttemptPath(plan, entry));
            if (AttemptLayout.IsComplete(attemptRoot))
            {
                skipped++;
                continue;
            }

            BudgetStop? budgetStop = budgetGuard.CheckBeforeAttempt(DateTimeOffset.UtcNow);
            if (budgetStop is not null)
            {
                stoppedEarly = true;
                stopReason = budgetStop.Reason;
                Console.WriteLine($"Budget stop: {budgetStop.Reason} ({budgetStop.Message})");
                break;
            }

            int effectiveTimeoutSeconds = TimeoutLanePolicy.EffectiveAttemptTimeoutSeconds(runPolicy.TimeoutLane, task.TimeoutSeconds);
            if (Directory.Exists(attemptRoot))
            {
                Result<string> archived = AttemptArchive.ArchiveIncomplete(batchDir, attemptRoot);
                if (archived.IsFailure)
                {
                    Console.Error.WriteLine(archived.Error);
                    return 1;
                }
            }

            Directory.CreateDirectory(attemptRoot);
            try
            {
                AttemptUsage? usage = await RunAttemptAsync(attemptProfile, task, plan, entry, suite, batchId, attemptRoot,
                    snapshot, redactor, resolvedSeed, workers, effectiveTimeoutSeconds, runPolicy, cts.Token);
                completed++;
                if (usage is not null)
                {
                    bool priced = usage.Coverage == "complete"
                        && usage.Cost.Total.HasValue
                        && !string.Equals(usage.Cost.Source, CostCalculator.Unknown, StringComparison.Ordinal);
                    budgetGuard.RecordAttempt(priced ? usage.Cost.Total : null, priced);
                }
                else
                {
                    budgetGuard.RecordAttempt(null, priced: false);
                }
            }
            catch (OperationCanceledException)
            {
                Console.WriteLine("Cancelled.");
                budgetGuard.RecordAttempt(null, priced: false);
                WriteRunStatus(batchDir, runPolicy, budgetGuard, skipped, true, BudgetStopReasons.Cancelled, workers);
                _ = TryWriteSummary(resultsRoot, batchId, repoRoot);
                return 130;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"HARNESS-ERROR {task.Id} {entry.Arm} attempt {entry.Attempt}: {ex.Message}");
                ArtifactWriter.WriteHarnessError(attemptRoot, task, attemptProfile, batchId, entry.Attempt, resolvedSeed, workers,
                    suite, entry.PairId, entry.Arm, plan.Ordering, runPolicy.InfrastructureRetryLimit, runPolicy.TimeoutLane, effectiveTimeoutSeconds);
                budgetGuard.RecordAttempt(null, priced: false);
            }
        }

        WriteRunStatus(batchDir, runPolicy, budgetGuard, skipped, stoppedEarly, stopReason, workers);
        Result<SummaryBuilder.BatchSummary> summaryResult = TryWriteSummary(resultsRoot, batchId, repoRoot);
        if (summaryResult.IsFailure)
            return 1;

        Console.WriteLine($"Done: {batchDir} ({completed} attempt(s), {skipped} skipped){(stoppedEarly ? $", stopped early: {stopReason}" : string.Empty)}");
        return 0;
    }

    private static void WriteRunStatus(
        string batchDir,
        RunPolicyOptions policy,
        BudgetGuard budgetGuard,
        int skipped,
        bool stoppedEarly,
        string? stopReason,
        int workers)
    {
        try
        {
            RunStatusArtifact status = budgetGuard.BuildRunStatus(
                skipped,
                DateTimeOffset.UtcNow,
                stoppedEarly,
                stopReason,
                policy.TimeoutLane,
                policy.InfrastructureRetryLimit,
                workers);
            File.WriteAllText(
                Path.Combine(batchDir, ReportingConstants.RunStatusFileName),
                JsonSerializer.Serialize(status, ArtifactJsonContext.Default.RunStatusArtifact));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Console.Error.WriteLine($"Cannot write {ReportingConstants.RunStatusFileName}: {ex.Message}");
        }
    }

    private static Result<SummaryBuilder.BatchSummary> TryWriteSummary(string resultsRoot, string batchId, string repoRoot)
    {
        Result<SummaryBuilder.BatchSummary> written = SummaryBuilder.Write(resultsRoot, batchId, reprice: false, repoRoot);
        if (written.IsFailure)
            Console.Error.WriteLine(written.Error);
        return written;
    }

    private static async Task<AttemptUsage> RunAttemptAsync(
        EvalProfile profile,
        EvalTask task,
        EvaluationPlan plan,
        PlanEntry entry,
        SuiteManifest? suite,
        string batchId,
        string attemptRoot,
        PricingSnapshot snapshot,
        SecretRedactor redactor,
        int? seed,
        int workers,
        int effectiveTimeoutSeconds,
        RunPolicyOptions policy,
        CancellationToken ct)
    {
        Console.WriteLine($"== {task.Id} {entry.Arm} attempt {entry.Attempt}");
        var prep = WorkspacePreparer.Prepare(attemptRoot, task, profile.Provider, profile.Model);
        var drive = await ProcessDriver.RunAsync(profile, task.Prompt, prep.WorkspaceDir, prep.HomeDir,
            effectiveTimeoutSeconds, ct, policy.InfrastructureRetryLimit);
        var events = EventParser.Parse(drive.Stdout);
        var after = WorkspacePreparer.FileManifest.CaptureWorkspace(prep.WorkspaceDir);

        string verificationOut = Path.Combine(attemptRoot, "verification-output.json");
        var verify = await VerifierRunner.RunAsync(task, prep.VerifierDir, prep.WorkspaceDir,
            verificationOut, task.VerifierTimeoutSeconds, ct, prep.Verifier, prep.Root);

        var verdict = ArtifactWriter.Decide(drive, verify, prep.Initial, after, task);
        AttemptUsage usage = UsageAccumulator.Build(attemptRoot, profile.Provider, profile.Model, snapshot);
        TraceStatsArtifact traceStats = TraceMetricsBuilder.Build(attemptRoot);
        ArtifactWriter.WriteAll(attemptRoot, task, profile, drive, events, prep.Initial, after,
            verify, verdict, batchId, entry.Attempt, usage, traceStats, redactor, seed, workers,
            suite, entry.PairId, entry.Arm, plan.Ordering,
            drive.InfrastructureRetries, policy.TimeoutLane, effectiveTimeoutSeconds);

        Console.WriteLine($"   {verdict.TaskOutcome} (exec={verdict.Execution}, verify={verdict.Verification}, constraints={verdict.ConstraintsOutcome})");
        return usage;
    }

    private static string ResolveProfilePath(string profilePath, string repoRoot)
    {
        string full = Path.GetFullPath(profilePath);
        if (File.Exists(full))
            return full;
        return Path.IsPathRooted(profilePath) ? full : Path.GetFullPath(Path.Combine(repoRoot, profilePath));
    }

    private static string ResolveBatchPath(string batchArg, string resultsRoot, string repoRoot)
    {
        string full = Path.GetFullPath(batchArg);
        if (Directory.Exists(full))
            return full;
        string underResults = Path.GetFullPath(Path.Combine(resultsRoot, batchArg));
        if (Directory.Exists(underResults))
            return underResults;
        string underRepo = Path.GetFullPath(Path.Combine(repoRoot, batchArg));
        return Directory.Exists(underRepo) ? underRepo : underResults;
    }

    private static bool HasFlag(string[] args, string name) => Array.IndexOf(args, name) >= 0;

    private static string? Arg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static string? ReadModeArg(string[] args, string name, ref bool invalid)
    {
        int i = Array.IndexOf(args, name);
        if (i < 0)
            return null;
        if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
        {
            invalid = true;
            return null;
        }

        return args[i + 1];
    }

    private static List<string> ParseProfileList(string[] args)
    {
        var values = new List<string>();
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (!string.Equals(args[i], "--profile", StringComparison.Ordinal))
                continue;
            foreach (string part in args[i + 1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                values.Add(part);
        }

        return values;
    }

    private static string FindRepoRoot()
    {
        string? dir = Path.GetDirectoryName(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir, "Harbor.slnx")))
            dir = Path.GetDirectoryName(dir);
        return dir ?? Directory.GetCurrentDirectory();
    }

    private sealed class ValidationReportView
    {
        private readonly List<ValidationFinding> _findings;

        public ValidationReportView(IEnumerable<ValidationFinding> findings) => _findings = findings.ToList();

        public IReadOnlyList<string> FormatLines() => _findings
            .OrderBy(f => f.Scope, StringComparer.Ordinal)
            .ThenBy(f => f.Path, StringComparer.Ordinal)
            .ThenBy(f => f.Code, StringComparer.Ordinal)
            .ThenBy(f => f.Message, StringComparer.Ordinal)
            .Select(f => $"{f.Scope}: {f.Path}: {f.Code}: {f.Message}")
            .ToList();
    }
}
