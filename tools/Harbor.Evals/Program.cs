using CSharpFunctionalExtensions;
using Harbor.Evals.Suites;
using Harbor.Evals.Telemetry;
using Harbor.Evals.Validation;

namespace Harbor.Evals;

/// <summary>Evals v1 entry: run tasks, --validate without keys/network, --summarize from saved artifacts.</summary>
internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        string tasksDir = Arg(args, "--tasks") ?? "evals/tasks";
        string suitesDir = Arg(args, "--suites") ?? SuiteCatalog.DefaultDirectory;
        string? suiteArg = Arg(args, "--suite");
        string profilePath = Arg(args, "--profile") ?? "evals/profiles/local.json";
        string? batchArg = Arg(args, "--batch");
        int attempts = int.TryParse(Arg(args, "--attempts"), out int parsedAttempts) ? Math.Max(1, parsedAttempts) : 1;
        int workers = int.TryParse(Arg(args, "--workers"), out int parsedWorkers) && parsedWorkers > 0 ? parsedWorkers : 1;
        int? seed = int.TryParse(Arg(args, "--seed"), out int parsedSeed) ? parsedSeed : null;
        var only = (Arg(args, "--only") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        bool validate = HasFlag(args, "--validate");
        bool reprice = HasFlag(args, "--reprice");
        string? summarize = Arg(args, "--summarize");

        string repoRoot = FindRepoRoot();
        string platform = EvalPlatform.CurrentName();
        Result platformResult = EvalPlatform.ValidatePlatformName(platform);
        if (platformResult.IsFailure)
        {
            Console.Error.WriteLine(platformResult.Error);
            return 2;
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
            ValidationReport profileReport = ProfileValidator.Validate(ResolveProfilePath(profilePath, repoRoot), repoRoot);
            ValidationReport suiteReport = SuiteValidator.ValidateDirectory(Path.GetFullPath(suitesDir), fullTasksDir);
            var findings = report.Findings.Concat(profileReport.Findings).Concat(suiteReport.Findings).ToList();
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

        Result<EvalProfile> profileResult = EvalProfile.Load(Path.GetFullPath(profilePath), repoRoot);
        if (profileResult.IsFailure)
        {
            Console.Error.WriteLine(profileResult.Error);
            return 1;
        }

        EvalProfile profile = profileResult.Value;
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

        string batchId = batchArg ?? DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss");
        string batchDir = Path.Combine(resultsRoot, batchId);
        Directory.CreateDirectory(batchDir);
        PricingSnapshot snapshot = PricingSnapshotStore.EnsureBatchSnapshot(batchDir, repoRoot, profile.Model);
        SecretRedactor redactor = SecretRedactor.FromEnvironment();

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        int completed = 0;
        foreach (EvalTask task in tasks)
        {
            for (int i = 1; i <= attempts; i++)
            {
                string attemptRoot = Path.Combine(batchDir, task.Id, $"attempt-{i}");
                Directory.CreateDirectory(attemptRoot);
                try
                {
                    await RunAttemptAsync(profile, task, suite, batchId, i, attemptRoot, snapshot, redactor, seed, workers, cts.Token);
                    completed++;
                }
                catch (OperationCanceledException)
                {
                    Console.WriteLine("Cancelled.");
                    _ = TryWriteSummary(resultsRoot, batchId, repoRoot);
                    return 130;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"HARNESS-ERROR {task.Id} attempt {i}: {ex.Message}");
                    ArtifactWriter.WriteHarnessError(attemptRoot, task, profile, batchId, i, seed, workers, suite);
                }
            }
        }

        Result<SummaryBuilder.BatchSummary> summaryResult = TryWriteSummary(resultsRoot, batchId, repoRoot);
        if (summaryResult.IsFailure)
            return 1;

        Console.WriteLine($"Done: {batchDir} ({completed} attempt(s))");
        return 0;
    }

    private static Result<SummaryBuilder.BatchSummary> TryWriteSummary(string resultsRoot, string batchId, string repoRoot)
    {
        Result<SummaryBuilder.BatchSummary> written = SummaryBuilder.Write(resultsRoot, batchId, reprice: false, repoRoot);
        if (written.IsFailure)
            Console.Error.WriteLine(written.Error);
        return written;
    }

    private static async Task RunAttemptAsync(
        EvalProfile profile,
        EvalTask task,
        SuiteManifest? suite,
        string batchId,
        int attempt,
        string attemptRoot,
        PricingSnapshot snapshot,
        SecretRedactor redactor,
        int? seed,
        int workers,
        CancellationToken ct)
    {
        Console.WriteLine($"== {task.Id} attempt {attempt}");
        var prep = WorkspacePreparer.Prepare(attemptRoot, task, profile.Provider, profile.Model);
        var drive = await ProcessDriver.RunAsync(profile, task.Prompt, prep.WorkspaceDir, prep.HomeDir, task.TimeoutSeconds, ct);
        var events = EventParser.Parse(drive.Stdout);
        var after = WorkspacePreparer.FileManifest.Capture(prep.WorkspaceDir);

        string verificationOut = Path.Combine(attemptRoot, "verification-output.json");
        var verify = await VerifierRunner.RunAsync(task, prep.VerifierDir, prep.WorkspaceDir,
            verificationOut, task.VerifierTimeoutSeconds, ct, prep.Verifier, prep.Root);

        var verdict = ArtifactWriter.Decide(drive, verify, prep.Initial, after, task);
        AttemptUsage usage = UsageAccumulator.Build(attemptRoot, profile.Provider, profile.Model, snapshot);
        TraceStatsArtifact traceStats = TraceMetricsBuilder.Build(attemptRoot);
        ArtifactWriter.WriteAll(attemptRoot, task, profile, drive, events, prep.Initial, after,
            verify, verdict, batchId, attempt, usage, traceStats, redactor, seed, workers, suite);

        Console.WriteLine($"   {verdict.TaskOutcome} (exec={verdict.Execution}, verify={verdict.Verification}, constraints={verdict.ConstraintsOutcome})");
    }

    private static string ResolveProfilePath(string profilePath, string repoRoot)
    {
        string full = Path.GetFullPath(profilePath);
        if (File.Exists(full))
            return full;
        return Path.IsPathRooted(profilePath) ? full : Path.GetFullPath(Path.Combine(repoRoot, profilePath));
    }

    private static bool HasFlag(string[] args, string name) => Array.IndexOf(args, name) >= 0;

    private static string? Arg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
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
