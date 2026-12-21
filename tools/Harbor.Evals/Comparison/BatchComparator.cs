using CSharpFunctionalExtensions;
using Harbor.Evals.Planning;
using Harbor.Evals.Telemetry;

namespace Harbor.Evals.Comparison;

internal static class BatchComparator
{
    public static Result<ComparisonReport> Compare(
        string baselineDirectory,
        string treatmentDirectory,
        IPairedStatistics? statistics = null)
    {
        Result<BatchArtifacts> baselineLoad = BatchArtifactsLoader.Load(baselineDirectory);
        if (baselineLoad.IsFailure)
            return Result.Failure<ComparisonReport>($"Baseline: {baselineLoad.Error}");
        Result<BatchArtifacts> treatmentLoad = BatchArtifactsLoader.Load(treatmentDirectory);
        if (treatmentLoad.IsFailure)
            return Result.Failure<ComparisonReport>($"Treatment: {treatmentLoad.Error}");

        BatchArtifacts baselineBatch = baselineLoad.Value;
        BatchArtifacts treatmentBatch = treatmentLoad.Value;
        bool sameBatch = string.Equals(baselineBatch.Directory, treatmentBatch.Directory, StringComparison.Ordinal);

        if (sameBatch && !(baselineBatch.Plan is not null && baselineBatch.Plan.Arms.Length > 1))
        {
            bool hasBothArms = baselineBatch.Attempts.Any(a => a.Arm == PlanConstants.ArmBaseline)
                && baselineBatch.Attempts.Any(a => a.Arm == PlanConstants.ArmTreatment);
            if (!hasBothArms)
                return Result.Failure<ComparisonReport>(
                    "The same batch can only be compared with itself when it contains both baseline and treatment arms.");
        }

        Result<RoleSelection> baselineRole = SelectRole(baselineBatch, PlanConstants.ArmBaseline);
        if (baselineRole.IsFailure)
            return Result.Failure<ComparisonReport>(baselineRole.Error);
        Result<RoleSelection> treatmentRole = SelectRole(treatmentBatch, PlanConstants.ArmTreatment);
        if (treatmentRole.IsFailure)
            return Result.Failure<ComparisonReport>(treatmentRole.Error);

        RoleSelection baseline = baselineRole.Value;
        RoleSelection treatment = treatmentRole.Value;

        ValidationState validation = ValidateCompatibility(baselineBatch, treatmentBatch, baseline, treatment);
        if (validation.Errors.Count > 0)
            return Result.Failure<ComparisonReport>(string.Join(" | ", validation.Errors.Distinct(StringComparer.Ordinal)));

        var plannedTargets = new Dictionary<string, (string Task, int Attempt)>(StringComparer.Ordinal);
        Result planTargetsResult = AddPlannedTargets(baseline, plannedTargets);
        if (planTargetsResult.IsFailure)
            return Result.Failure<ComparisonReport>(planTargetsResult.Error);
        planTargetsResult = AddPlannedTargets(treatment, plannedTargets);
        if (planTargetsResult.IsFailure)
            return Result.Failure<ComparisonReport>(planTargetsResult.Error);

        var expectedKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (string key in baseline.ByKey.Keys)
            expectedKeys.Add(key);
        foreach (string key in treatment.ByKey.Keys)
            expectedKeys.Add(key);
        foreach (string key in plannedTargets.Keys)
            expectedKeys.Add(key);

        var pairRows = new List<PairComparison>();
        var completePairs = new List<(string Key, string Task, int Attempt, AttemptArtifact Baseline, AttemptArtifact Treatment)>();
        var taskIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (AttemptArtifact artifact in baseline.Attempts)
            taskIds.Add(artifact.Task);
        foreach (AttemptArtifact artifact in treatment.Attempts)
            taskIds.Add(artifact.Task);
        foreach (var planned in plannedTargets.Values)
            taskIds.Add(planned.Task);

        foreach (string key in expectedKeys.OrderBy(k => k, StringComparer.Ordinal))
        {
            bool hasBaseline = baseline.ByKey.TryGetValue(key, out AttemptArtifact? baselineAttempt);
            bool hasTreatment = treatment.ByKey.TryGetValue(key, out AttemptArtifact? treatmentAttempt);
            if (hasBaseline && hasTreatment)
            {
                AttemptArtifact b = baselineAttempt!;
                AttemptArtifact t = treatmentAttempt!;
                if (!string.Equals(b.Task, t.Task, StringComparison.Ordinal) || b.Attempt != t.Attempt)
                {
                    return Result.Failure<ComparisonReport>(
                        $"Pair '{key}' maps to different task/attempt between batches: baseline={b.Task}:{b.Attempt}, treatment={t.Task}:{t.Attempt}.");
                }
            }

            string task;
            int attempt;
            if (hasBaseline)
            {
                AttemptArtifact b = baselineAttempt!;
                task = b.Task;
                attempt = b.Attempt;
            }
            else if (hasTreatment)
            {
                AttemptArtifact t = treatmentAttempt!;
                task = t.Task;
                attempt = t.Attempt;
            }
            else
            {
                (task, attempt) = plannedTargets[key];
            }

            PairComparison row;
            if (!hasBaseline && !hasTreatment)
            {
                row = MissingPair(task, key, attempt, "missing_both", baseline: null, treatment: null);
            }
            else if (!hasBaseline)
            {
                row = MissingPair(task, key, attempt, "missing_baseline", baseline: null, treatment: treatmentAttempt!);
            }
            else if (!hasTreatment)
            {
                row = MissingPair(task, key, attempt, "missing_treatment", baseline: baselineAttempt!, treatment: null);
            }
            else
            {
                AttemptArtifact b = baselineAttempt!;
                AttemptArtifact t = treatmentAttempt!;
                if (b.Complete && t.Complete)
                {
                    string category = PairCategory(b.TaskOutcome, t.TaskOutcome);
                    row = CompletePairRow(task, key, attempt, b, t, category);
                    completePairs.Add((key, task, attempt, b, t));
                }
                else
                {
                    string status = !b.Complete && !t.Complete ? "partial_both"
                        : !b.Complete ? "partial_baseline" : "partial_treatment";
                    row = PartialPair(task, key, attempt, status, b, t);
                }
            }

            pairRows.Add(row);
        }

        if (completePairs.Count == 0)
            return Result.Failure<ComparisonReport>(
                $"No complete paired attempts could be compared between '{baselineBatch.BatchName}' and '{treatmentBatch.BatchName}'.");

        pairRows.Sort((left, right) =>
        {
            int byTask = string.Compare(left.Task, right.Task, StringComparison.Ordinal);
            if (byTask != 0)
                return byTask;
            int byAttempt = left.Attempt.CompareTo(right.Attempt);
            return byAttempt != 0 ? byAttempt : string.Compare(left.PairId, right.PairId, StringComparison.Ordinal);
        });

        var categories = new PairCategoryCounts();
        var coverage = new ComparisonCoverage
        {
            BaselineSelectedAttempts = baseline.Attempts.Count,
            TreatmentSelectedAttempts = treatment.Attempts.Count,
            BaselineCompleteAttempts = baseline.Attempts.Count(a => a.Complete),
            TreatmentCompleteAttempts = treatment.Attempts.Count(a => a.Complete),
            ExpectedPairs = pairRows.Count,
            CompletePairs = completePairs.Count,
        };
        foreach (PairComparison pair in pairRows)
        {
            CountCategory(categories, pair.Category);
            CountStatus(coverage, pair.Status);
        }

        coverage.MissingPairs = coverage.MissingBaselinePairs + coverage.MissingTreatmentPairs + coverage.MissingBothPairs;
        coverage.PartialPairs = coverage.PartialBaselinePairs + coverage.PartialTreatmentPairs + coverage.PartialBothPairs;
        coverage.PairCoverage = coverage.ExpectedPairs == 0 ? null : (double)coverage.CompletePairs / coverage.ExpectedPairs;

        ArmRollup baselineRollup = BuildRollup(completePairs.Select(pair => pair.Baseline).ToList());
        ArmRollup treatmentRollup = BuildRollup(completePairs.Select(pair => pair.Treatment).ToList());
        coverage.BaselineCostCoverage = baselineRollup.CostCoverage;
        coverage.TreatmentCostCoverage = treatmentRollup.CostCoverage;
        coverage.BaselineUsageCoverage = baselineRollup.TokensCoverage;
        coverage.TreatmentUsageCoverage = treatmentRollup.TokensCoverage;
        coverage.BaselineTraceCoverage = baselineRollup.TraceCoverage;
        coverage.TreatmentTraceCoverage = treatmentRollup.TraceCoverage;

        var taskComparisons = new List<TaskComparison>();
        foreach (string task in taskIds.OrderBy(t => t, StringComparer.Ordinal))
        {
            List<(string Key, string Task, int Attempt, AttemptArtifact Baseline, AttemptArtifact Treatment)> taskPairs = completePairs
                .Where(pair => string.Equals(pair.Task, task, StringComparison.Ordinal))
                .ToList();
            List<PairComparison> taskRows = pairRows
                .Where(pair => string.Equals(pair.Task, task, StringComparison.Ordinal))
                .ToList();
            ArmRollup taskBaseline = BuildRollup(taskPairs.Select(pair => pair.Baseline).ToList());
            ArmRollup taskTreatment = BuildRollup(taskPairs.Select(pair => pair.Treatment).ToList());
            taskBaseline.Reliable = taskBaseline.Attempts > 0 && taskBaseline.Solved == taskBaseline.Attempts;
            taskTreatment.Reliable = taskTreatment.Attempts > 0 && taskTreatment.Solved == taskTreatment.Attempts;

            var taskCategories = new PairCategoryCounts();
            foreach (PairComparison row in taskRows)
                CountCategory(taskCategories, row.Category);

            bool critical = IsCriticalTask(task);
            var reasons = new List<string>();
            if (taskBaseline.Solved > taskTreatment.Solved)
                reasons.Add($"solved_attempts_decreased: {taskBaseline.Solved}->{taskTreatment.Solved}");
            if (taskBaseline.Reliable && !taskTreatment.Reliable)
                reasons.Add("reliable_task_dropped");
            if (taskTreatment.ConstraintViolations > taskBaseline.ConstraintViolations)
                reasons.Add($"constraint_violations_increased: {taskBaseline.ConstraintViolations}->{taskTreatment.ConstraintViolations}");

            taskComparisons.Add(new TaskComparison
            {
                Task = task,
                CompletePairs = taskPairs.Count,
                MissingPairs = taskRows.Count(row => row.Category == "missing_pair"),
                PartialPairs = taskRows.Count(row => row.Category == "partial_pair"),
                Categories = taskCategories,
                Baseline = ToTaskMetrics(taskBaseline),
                Treatment = ToTaskMetrics(taskTreatment),
                Delta = ToTaskDelta(taskBaseline, taskTreatment),
                Regression = reasons.Count > 0,
                Critical = critical,
                RegressionReasons = reasons.ToArray(),
            });
        }

        var observations = completePairs.Select(pair => ToObservation(pair.Baseline, pair.Treatment, pair.Key, pair.Task, pair.Attempt)).ToList();
        ReliabilityReport reliability = ReliabilityMetrics.Compute(observations);
        var metrics = BuildMetrics(
            baselineRollup,
            treatmentRollup,
            taskComparisons,
            reliability);
        IPairedStatistics statisticsProvider = statistics ?? new TaskClusterBootstrapStatistics();
        IReadOnlyDictionary<string, ConfidenceInfo> confidence = statisticsProvider.Evaluate(observations, metrics);
        foreach (MetricComparison metric in metrics)
        {
            if (confidence.TryGetValue(metric.Id, out ConfidenceInfo? info) && info is not null)
                metric.Confidence = info;
        }

        int bootstrapTaskCount = observations.Select(observation => observation.Task).Distinct(StringComparer.Ordinal).Count();
        bool bootstrapEnabled = statisticsProvider is TaskClusterBootstrapStatistics;
        StatisticsMetadata statisticsMetadata = DescribeStatistics(statisticsProvider, bootstrapTaskCount, completePairs.Count);

        var regressions = taskComparisons
            .Where(task => task.Regression)
            .Select(task => new RegressionEntry
            {
                Task = task.Task,
                Critical = task.Critical,
                Reasons = task.RegressionReasons,
            })
            .ToList();
        var criticalRegressions = regressions.Where(entry => entry.Critical).ToList();

        var warnings = BuildWarnings(
            baselineRollup,
            treatmentRollup,
            completePairs.Count,
            taskComparisons,
            categories,
            coverage,
            validation.PricingCompared,
            criticalRegressions,
            metrics,
            bootstrapEnabled,
            bootstrapTaskCount);
        var limitations = BuildLimitations(
            sameBatch,
            baselineBatch,
            treatmentBatch,
            baseline,
            treatment,
            validation.PlanCompared,
            validation.PricingCompared,
            bootstrapEnabled);

        var report = new ComparisonReport
        {
            SchemaVersion = ComparisonConstants.SchemaVersion,
            Baseline = DescribeBatch(baselineBatch, baseline, PlanConstants.ArmBaseline),
            Treatment = DescribeBatch(treatmentBatch, treatment, PlanConstants.ArmTreatment),
            Compatibility = new CompatibilityMetadata
            {
                Mode = sameBatch ? ComparisonConstants.ModeSameBatch : ComparisonConstants.ModeSeparateBatches,
                SameBatch = sameBatch,
                PairedDesign = sameBatch,
                MatchedBy = "pair_id_or_task_attempt",
                PlanCompared = validation.PlanCompared,
                PricingCompared = validation.PricingCompared,
                Limitations = limitations.ToList(),
            },
            Statistics = statisticsMetadata,
            Coverage = coverage,
            Categories = categories,
            Reliability = reliability,
            Metrics = metrics,
            Tasks = taskComparisons,
            Pairs = pairRows,
            Regressions = regressions,
            CriticalRegressions = criticalRegressions,
            Warnings = warnings,
            Limitations = limitations,
        };
        return Result.Success(report);
    }

    private static Result<RoleSelection> SelectRole(BatchArtifacts batch, string role)
    {
        if (batch.Attempts.Count == 0)
            return Result.Failure<RoleSelection>($"Batch '{batch.BatchName}' has no attempt directories.");

        foreach (AttemptArtifact attempt in batch.Attempts)
        {
            if (string.IsNullOrWhiteSpace(attempt.Task) || attempt.Attempt <= 0)
                return Result.Failure<RoleSelection>(
                    $"Batch '{batch.BatchName}' has an attempt directory without task/attempt metadata: {attempt.RelativePath}.");
            if (string.IsNullOrWhiteSpace(attempt.PairId))
                return Result.Failure<RoleSelection>(
                    $"Batch '{batch.BatchName}' has an attempt without a pair key: {attempt.RelativePath}.");
        }

        bool hasBaseline = batch.Attempts.Any(attempt => attempt.Arm == PlanConstants.ArmBaseline);
        bool hasTreatment = batch.Attempts.Any(attempt => attempt.Arm == PlanConstants.ArmTreatment);
        string selectedArm;
        List<AttemptArtifact> selected;
        if (hasBaseline && hasTreatment)
        {
            selectedArm = role;
            selected = batch.Attempts.Where(attempt => attempt.Arm == role).ToList();
            if (selected.Count == 0)
                return Result.Failure<RoleSelection>($"Batch '{batch.BatchName}' has no attempts for arm '{role}'.");
        }
        else if (hasBaseline || hasTreatment)
        {
            string onlyArm = hasBaseline ? PlanConstants.ArmBaseline : PlanConstants.ArmTreatment;
            if (!string.Equals(onlyArm, role, StringComparison.Ordinal))
                return Result.Failure<RoleSelection>(
                    $"Batch '{batch.BatchName}' contains only '{onlyArm}' arm attempts; expected '{role}' for the {role} side.");
            selectedArm = onlyArm;
            selected = batch.Attempts.ToList();
        }
        else
        {
            if (batch.Plan is not null && batch.Plan.Arms.Length > 1)
                return Result.Failure<RoleSelection>(
                    $"Batch '{batch.BatchName}' has a paired plan but its attempts do not declare baseline/treatment arms.");
            foreach (AttemptArtifact attempt in batch.Attempts)
            {
                if (attempt.Arm is not null && !string.Equals(attempt.Arm, PlanConstants.ArmSingle, StringComparison.Ordinal))
                    return Result.Failure<RoleSelection>(
                        $"Batch '{batch.BatchName}' uses unsupported arm '{attempt.Arm}' in {attempt.RelativePath}.");
            }

            selectedArm = PlanConstants.ArmSingle;
            selected = batch.Attempts.ToList();
        }

        var byKey = new Dictionary<string, AttemptArtifact>(StringComparer.Ordinal);
        foreach (AttemptArtifact attempt in selected)
        {
            string key = attempt.PairId ?? AttemptLayout.PairId(attempt.Task, attempt.Attempt);
            if (!byKey.TryAdd(key, attempt))
                return Result.Failure<RoleSelection>(
                    $"Batch '{batch.BatchName}' has duplicate pair key '{key}' for arm '{selectedArm}'.");
        }

        return Result.Success(new RoleSelection
        {
            Batch = batch,
            Role = role,
            SelectedArm = selectedArm,
            Attempts = selected,
            ByKey = byKey,
        });
    }

    private static ValidationState ValidateCompatibility(
        BatchArtifacts baselineBatch,
        BatchArtifacts treatmentBatch,
        RoleSelection baseline,
        RoleSelection treatment)
    {
        var state = new ValidationState();
        string bName = baselineBatch.BatchName;
        string tName = treatmentBatch.BatchName;

        string? bModel = SingleAttemptValue(baseline.Attempts, a => a.Model, $"Batch '{bName}' mixes models", state);
        string? tModel = SingleAttemptValue(treatment.Attempts, a => a.Model, $"Batch '{tName}' mixes models", state);
        if (string.IsNullOrWhiteSpace(bModel))
            state.Errors.Add($"Batch '{bName}' has no model metadata.");
        if (string.IsNullOrWhiteSpace(tModel))
            state.Errors.Add($"Batch '{tName}' has no model metadata.");
        if (!string.IsNullOrWhiteSpace(bModel) && !string.IsNullOrWhiteSpace(tModel)
            && !string.Equals(bModel, tModel, StringComparison.Ordinal))
            state.Errors.Add($"Model mismatch: baseline='{bModel}', treatment='{tModel}'.");

        string? bProvider = SingleAttemptValue(baseline.Attempts, a => a.Provider, $"Batch '{bName}' mixes providers", state);
        string? tProvider = SingleAttemptValue(treatment.Attempts, a => a.Provider, $"Batch '{tName}' mixes providers", state);
        if (string.IsNullOrWhiteSpace(bProvider))
            state.Errors.Add($"Batch '{bName}' has no provider metadata.");
        if (string.IsNullOrWhiteSpace(tProvider))
            state.Errors.Add($"Batch '{tName}' has no provider metadata.");
        if (!string.IsNullOrWhiteSpace(bProvider) && !string.IsNullOrWhiteSpace(tProvider)
            && !string.Equals(bProvider, tProvider, StringComparison.Ordinal))
            state.Errors.Add($"Provider mismatch: baseline='{bProvider}', treatment='{tProvider}'.");

        string? bCommit = SingleKnownCommit(baseline.Attempts, bName, state);
        string? tCommit = SingleKnownCommit(treatment.Attempts, tName, state);
        if (!string.IsNullOrWhiteSpace(bCommit) && !string.IsNullOrWhiteSpace(tCommit)
            && !string.Equals(bCommit, tCommit, StringComparison.Ordinal))
            state.Errors.Add($"Harbor commit mismatch: baseline='{bCommit}', treatment='{tCommit}'.");

        ValidateFixtureVersions(baseline, treatment, state);

        string? bSuite = SingleAttemptValue(baseline.Attempts, a => a.Suite, $"Batch '{bName}' mixes suites", state);
        string? tSuite = SingleAttemptValue(treatment.Attempts, a => a.Suite, $"Batch '{tName}' mixes suites", state);
        if (!string.Equals(bSuite ?? string.Empty, tSuite ?? string.Empty, StringComparison.Ordinal))
            state.Errors.Add($"Suite mismatch: baseline='{bSuite ?? "none"}', treatment='{tSuite ?? "none"}'.");

        int? bSuiteVersion = SingleIntValue(baseline.Attempts, a => a.SuiteVersion, $"Batch '{bName}' mixes suite versions", state);
        int? tSuiteVersion = SingleIntValue(treatment.Attempts, a => a.SuiteVersion, $"Batch '{tName}' mixes suite versions", state);
        if (bSuiteVersion.HasValue && tSuiteVersion.HasValue && bSuiteVersion.Value != tSuiteVersion.Value)
            state.Errors.Add($"Suite version mismatch: baseline={bSuiteVersion.Value}, treatment={tSuiteVersion.Value}.");

        string? bOrdering = SingleAttemptValue(baseline.Attempts, a => a.Ordering, $"Batch '{bName}' mixes orderings", state);
        string? tOrdering = SingleAttemptValue(treatment.Attempts, a => a.Ordering, $"Batch '{tName}' mixes orderings", state);
        if (!string.IsNullOrWhiteSpace(bOrdering) && !string.IsNullOrWhiteSpace(tOrdering)
            && !string.Equals(bOrdering, tOrdering, StringComparison.Ordinal))
            state.Errors.Add($"Ordering mismatch: baseline='{bOrdering}', treatment='{tOrdering}'.");

        string? bProfileFingerprint = SingleAttemptValue(baseline.Attempts, a => a.ProfileFingerprint, $"Batch '{bName}' mixes profile fingerprints", state);
        string? tProfileFingerprint = SingleAttemptValue(treatment.Attempts, a => a.ProfileFingerprint, $"Batch '{tName}' mixes profile fingerprints", state);

        if (baselineBatch.Plan is not null && treatmentBatch.Plan is not null)
        {
            state.PlanCompared = true;
            ValidatePlans(baselineBatch, treatmentBatch, baseline, treatment, state);
        }
        else
        {
            state.PlanCompared = false;
        }

        PlanProfile? bPlanProfile = PlanProfileForArm(baselineBatch.Plan, baseline.SelectedArm);
        PlanProfile? tPlanProfile = PlanProfileForArm(treatmentBatch.Plan, treatment.SelectedArm);
        bProfileFingerprint ??= bPlanProfile?.ProfileFingerprint;
        tProfileFingerprint ??= tPlanProfile?.ProfileFingerprint;
        if (!string.IsNullOrWhiteSpace(bProfileFingerprint) && !string.IsNullOrWhiteSpace(tProfileFingerprint)
            && string.Equals(bProfileFingerprint, tProfileFingerprint, StringComparison.Ordinal))
            state.Errors.Add($"Baseline and treatment use the same profile fingerprint '{bProfileFingerprint}'.");

        ValidatePricing(baselineBatch, treatmentBatch, bModel, tModel, state);

        string[] bTasks = baseline.Attempts.Select(a => a.Task).Distinct(StringComparer.Ordinal).OrderBy(t => t, StringComparer.Ordinal).ToArray();
        string[] tTasks = treatment.Attempts.Select(a => a.Task).Distinct(StringComparer.Ordinal).OrderBy(t => t, StringComparer.Ordinal).ToArray();
        if (!bTasks.SequenceEqual(tTasks, StringComparer.Ordinal))
            state.Errors.Add($"Task sets differ between batches: baseline=[{string.Join(",", bTasks)}], treatment=[{string.Join(",", tTasks)}].");

        return state;
    }

    private static void ValidatePlans(
        BatchArtifacts baselineBatch,
        BatchArtifacts treatmentBatch,
        RoleSelection baseline,
        RoleSelection treatment,
        ValidationState state)
    {
        EvaluationPlan bPlan = baselineBatch.Plan!;
        EvaluationPlan tPlan = treatmentBatch.Plan!;

        if (!string.Equals(bPlan.Model, tPlan.Model, StringComparison.Ordinal))
            state.Errors.Add($"Evaluation plan model mismatch: baseline='{bPlan.Model}', treatment='{tPlan.Model}'.");
        if (!string.Equals(bPlan.Provider, tPlan.Provider, StringComparison.Ordinal))
            state.Errors.Add($"Evaluation plan provider mismatch: baseline='{bPlan.Provider}', treatment='{tPlan.Provider}'.");
        if (!string.Equals(bPlan.HarborCommit, tPlan.HarborCommit, StringComparison.Ordinal))
            state.Errors.Add($"Evaluation plan harbor commit mismatch: baseline='{bPlan.HarborCommit}', treatment='{tPlan.HarborCommit}'.");
        if (!string.Equals(bPlan.Suite ?? string.Empty, tPlan.Suite ?? string.Empty, StringComparison.Ordinal))
            state.Errors.Add($"Evaluation plan suite mismatch: baseline='{bPlan.Suite ?? "none"}', treatment='{tPlan.Suite ?? "none"}'.");
        if (bPlan.SuiteVersion != tPlan.SuiteVersion)
            state.Errors.Add($"Evaluation plan suite version mismatch: baseline={bPlan.SuiteVersion?.ToString() ?? "none"}, treatment={tPlan.SuiteVersion?.ToString() ?? "none"}.");
        string[] bLabels = (bPlan.SuiteLabels ?? []).OrderBy(l => l, StringComparer.Ordinal).ToArray();
        string[] tLabels = (tPlan.SuiteLabels ?? []).OrderBy(l => l, StringComparer.Ordinal).ToArray();
        if (!bLabels.SequenceEqual(tLabels, StringComparer.Ordinal))
            state.Errors.Add("Evaluation plan suite labels differ between batches.");
        if (bPlan.AttemptsPerTask != tPlan.AttemptsPerTask)
            state.Errors.Add($"Evaluation plan attempts_per_task mismatch: baseline={bPlan.AttemptsPerTask}, treatment={tPlan.AttemptsPerTask}.");
        if (!string.Equals(bPlan.PermissionProfile, tPlan.PermissionProfile, StringComparison.Ordinal))
            state.Errors.Add("Evaluation plan permission_profile differs between batches.");
        if (!string.Equals(bPlan.SkillsFixture, tPlan.SkillsFixture, StringComparison.Ordinal))
            state.Errors.Add("Evaluation plan skills_fixture differs between batches.");
        if (!string.Equals(bPlan.SkillsFixtureFingerprint, tPlan.SkillsFixtureFingerprint, StringComparison.Ordinal))
            state.Errors.Add("Evaluation plan skills_fixture_fingerprint differs between batches.");
        if (!string.Equals(bPlan.PricingSnapshot, tPlan.PricingSnapshot, StringComparison.Ordinal))
            state.Errors.Add("Evaluation plan pricing_snapshot name differs between batches.");
        if (!string.Equals(bPlan.PricingSnapshotSha256, tPlan.PricingSnapshotSha256, StringComparison.Ordinal))
            state.Errors.Add("Evaluation plan pricing_snapshot_sha256 differs between batches.");
        if (!RoutingEquivalent(bPlan.Routing, tPlan.Routing))
            state.Errors.Add("Evaluation plan routing differs between batches.");

        CheckPlanInternalMetadata(baselineBatch, bPlan, baseline, state);
        CheckPlanInternalMetadata(treatmentBatch, tPlan, treatment, state);

        string[] bTaskIds = bPlan.Tasks.Select(t => t.Id).OrderBy(t => t, StringComparer.Ordinal).ToArray();
        string[] tTaskIds = tPlan.Tasks.Select(t => t.Id).OrderBy(t => t, StringComparer.Ordinal).ToArray();
        if (!bTaskIds.SequenceEqual(tTaskIds, StringComparer.Ordinal))
        {
            state.Errors.Add($"Evaluation plan tasks differ between batches: baseline=[{string.Join(",", bTaskIds)}], treatment=[{string.Join(",", tTaskIds)}].");
            return;
        }

        var bTasks = bPlan.Tasks.ToDictionary(t => t.Id, StringComparer.Ordinal);
        foreach (PlanTask tTask in tPlan.Tasks)
        {
            PlanTask bTask = bTasks[tTask.Id];
            if (bTask.FixtureVersion != tTask.FixtureVersion)
                state.Errors.Add($"Evaluation plan fixture_version differs for task '{tTask.Id}'.");
            if (!string.Equals(bTask.ConfigHash, tTask.ConfigHash, StringComparison.Ordinal))
                state.Errors.Add($"Evaluation plan config_hash differs for task '{tTask.Id}'.");
            if (!string.Equals(bTask.FixtureHash, tTask.FixtureHash, StringComparison.Ordinal))
                state.Errors.Add($"Evaluation plan fixture_hash differs for task '{tTask.Id}'.");
            if (!string.Equals(bTask.VerifierHash, tTask.VerifierHash, StringComparison.Ordinal))
                state.Errors.Add($"Evaluation plan verifier_hash differs for task '{tTask.Id}'.");
        }
    }

    private static void CheckPlanInternalMetadata(
        BatchArtifacts batch,
        EvaluationPlan plan,
        RoleSelection selection,
        ValidationState state)
    {
        string? attemptModel = SingleAttemptValue(selection.Attempts, a => a.Model, string.Empty, state);
        string? attemptProvider = SingleAttemptValue(selection.Attempts, a => a.Provider, string.Empty, state);
        if (!string.IsNullOrWhiteSpace(attemptModel) && !string.Equals(attemptModel, plan.Model, StringComparison.Ordinal))
            state.Errors.Add($"Batch '{batch.BatchName}' attempt model '{attemptModel}' does not match evaluation plan model '{plan.Model}'.");
        if (!string.IsNullOrWhiteSpace(attemptProvider) && !string.Equals(attemptProvider, plan.Provider, StringComparison.Ordinal))
            state.Errors.Add($"Batch '{batch.BatchName}' attempt provider '{attemptProvider}' does not match evaluation plan provider '{plan.Provider}'.");

        string? attemptCommit = SingleKnownCommit(selection.Attempts, batch.BatchName, state);
        if (!string.IsNullOrWhiteSpace(attemptCommit) && !string.Equals(attemptCommit, "unknown", StringComparison.Ordinal)
            && !string.Equals(attemptCommit, plan.HarborCommit, StringComparison.Ordinal))
            state.Errors.Add($"Batch '{batch.BatchName}' attempt commit '{attemptCommit}' does not match evaluation plan commit '{plan.HarborCommit}'.");

        if (!string.IsNullOrWhiteSpace(plan.PricingSnapshotSha256))
        {
            if (string.IsNullOrEmpty(batch.PricingSnapshotSha256))
                state.Errors.Add($"Batch '{batch.BatchName}' evaluation plan references pricing snapshot but the file is missing.");
            else if (!string.Equals(plan.PricingSnapshotSha256, batch.PricingSnapshotSha256, StringComparison.Ordinal))
                state.Errors.Add($"Batch '{batch.BatchName}' pricing snapshot hash does not match evaluation plan.");
        }

        PlanProfile? profile = PlanProfileForArm(plan, selection.SelectedArm);
        if (profile is not null)
        {
            string? attemptFingerprint = SingleAttemptValue(selection.Attempts, a => a.ProfileFingerprint, string.Empty, state);
            if (!string.IsNullOrWhiteSpace(attemptFingerprint)
                && !string.Equals(attemptFingerprint, profile.ProfileFingerprint, StringComparison.Ordinal))
                state.Errors.Add($"Batch '{batch.BatchName}' selected arm profile fingerprint does not match its evaluation plan.");
        }
    }

    private static void ValidateFixtureVersions(RoleSelection baseline, RoleSelection treatment, ValidationState state)
    {
        var bTasks = baseline.Attempts.GroupBy(a => a.Task, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(a => a.FixtureVersion).Where(v => v.HasValue).Select(v => v!.Value).Distinct().OrderBy(v => v).ToArray(), StringComparer.Ordinal);
        var tTasks = treatment.Attempts.GroupBy(a => a.Task, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(a => a.FixtureVersion).Where(v => v.HasValue).Select(v => v!.Value).Distinct().OrderBy(v => v).ToArray(), StringComparer.Ordinal);
        foreach ((string task, int[] versions) in bTasks)
        {
            if (versions.Length > 1)
                state.Errors.Add($"Task '{task}' mixes fixture versions in batch '{baseline.Batch.BatchName}'.");
        }

        foreach ((string task, int[] versions) in tTasks)
        {
            if (versions.Length > 1)
                state.Errors.Add($"Task '{task}' mixes fixture versions in batch '{treatment.Batch.BatchName}'.");
        }

        foreach (string task in bTasks.Keys.Intersect(tTasks.Keys, StringComparer.Ordinal).OrderBy(t => t, StringComparer.Ordinal))
        {
            int[] bVersions = bTasks[task];
            int[] tVersions = tTasks[task];
            if (bVersions.Length == 1 && tVersions.Length == 1 && bVersions[0] != tVersions[0])
                state.Errors.Add($"Fixture version mismatch for task '{task}': baseline={bVersions[0]}, treatment={tVersions[0]}.");
        }
    }

    private static void ValidatePricing(
        BatchArtifacts baselineBatch,
        BatchArtifacts treatmentBatch,
        string? bModel,
        string? tModel,
        ValidationState state)
    {
        PricingSnapshot? bSnapshot = baselineBatch.PricingSnapshot;
        PricingSnapshot? tSnapshot = treatmentBatch.PricingSnapshot;
        string bName = baselineBatch.BatchName;
        string tName = treatmentBatch.BatchName;

        if (bSnapshot is null && tSnapshot is null)
        {
            state.PricingCompared = false;
            return;
        }

        if (bSnapshot is null || tSnapshot is null)
        {
            state.Errors.Add(bSnapshot is null
                ? $"Pricing snapshot mismatch: missing in baseline batch '{bName}', present in treatment batch '{tName}'."
                : $"Pricing snapshot mismatch: present in baseline batch '{bName}', missing in treatment batch '{tName}'.");
            return;
        }

        state.PricingCompared = true;
        if (!string.Equals(bSnapshot.Currency, tSnapshot.Currency, StringComparison.Ordinal))
            state.Errors.Add($"Pricing currency mismatch: baseline='{bSnapshot.Currency}', treatment='{tSnapshot.Currency}'.");
        if (!string.Equals(bSnapshot.Model, tSnapshot.Model, StringComparison.Ordinal))
            state.Errors.Add($"Pricing snapshot model mismatch: baseline='{bSnapshot.Model}', treatment='{tSnapshot.Model}'.");
        if (!string.Equals(bSnapshot.Source, tSnapshot.Source, StringComparison.Ordinal))
            state.Errors.Add($"Pricing snapshot source mismatch: baseline='{bSnapshot.Source}', treatment='{tSnapshot.Source}'.");

        SortedDictionary<string, decimal>? bRates = bSnapshot.RatesPerToken;
        SortedDictionary<string, decimal>? tRates = tSnapshot.RatesPerToken;
        bool ratesEqual = (bRates is null && tRates is null)
            || (bRates is not null && tRates is not null && RatesEqual(bRates, tRates));
        if (!ratesEqual)
            state.Errors.Add("Pricing snapshot rates differ between batches.");

        if (!string.IsNullOrWhiteSpace(bSnapshot.Model) && !string.IsNullOrWhiteSpace(bModel)
            && !string.Equals(bSnapshot.Model, bModel, StringComparison.Ordinal))
            state.Errors.Add($"Baseline pricing snapshot model '{bSnapshot.Model}' does not match attempt model '{bModel}'.");
        if (!string.IsNullOrWhiteSpace(tSnapshot.Model) && !string.IsNullOrWhiteSpace(tModel)
            && !string.Equals(tSnapshot.Model, tModel, StringComparison.Ordinal))
            state.Errors.Add($"Treatment pricing snapshot model '{tSnapshot.Model}' does not match attempt model '{tModel}'.");
    }

    private static bool RatesEqual(SortedDictionary<string, decimal> baseline, SortedDictionary<string, decimal> treatment)
    {
        if (baseline.Count != treatment.Count)
            return false;
        foreach ((string key, decimal rate) in baseline)
        {
            if (!treatment.TryGetValue(key, out decimal other) || other != rate)
                return false;
        }

        return true;
    }

    private static Result AddPlannedTargets(RoleSelection selection, Dictionary<string, (string Task, int Attempt)> targets)
    {
        if (selection.Batch.Plan is null)
            return Result.Success();
        foreach (PlanEntry entry in SelectedPlanEntries(selection.Batch.Plan, selection.SelectedArm))
        {
            if (targets.TryGetValue(entry.PairId, out (string Task, int Attempt) existing)
                && (!string.Equals(existing.Task, entry.Task, StringComparison.Ordinal) || existing.Attempt != entry.Attempt))
                return Result.Failure($"Evaluation plans disagree on task/attempt for pair '{entry.PairId}'.");
            targets[entry.PairId] = (entry.Task, entry.Attempt);
        }

        return Result.Success();
    }

    private static IEnumerable<PlanEntry> SelectedPlanEntries(EvaluationPlan plan, string selectedArm)
    {
        return plan.Arms.Length > 1
            ? plan.Entries.Where(entry => string.Equals(entry.Arm, selectedArm, StringComparison.Ordinal))
            : plan.Entries;
    }

    private static PlanProfile? PlanProfileForArm(EvaluationPlan? plan, string selectedArm)
    {
        if (plan is null)
            return null;
        if (plan.Arms.Length > 1)
            return plan.Profiles.FirstOrDefault(profile => string.Equals(profile.Arm, selectedArm, StringComparison.Ordinal));
        return plan.Profiles.FirstOrDefault();
    }

    private static bool RoutingEquivalent(PlanRouting? left, PlanRouting? right)
    {
        PlanRouting baseline = left ?? new PlanRouting();
        PlanRouting treatment = right ?? new PlanRouting();
        return string.Equals(baseline.Provider ?? string.Empty, treatment.Provider ?? string.Empty, StringComparison.Ordinal)
            && string.Equals(baseline.Model ?? string.Empty, treatment.Model ?? string.Empty, StringComparison.Ordinal)
            && string.Equals(baseline.BaseUrl ?? string.Empty, treatment.BaseUrl ?? string.Empty, StringComparison.Ordinal);
    }

    private static string? SingleAttemptValue(
        IReadOnlyList<AttemptArtifact> attempts,
        Func<AttemptArtifact, string?> selector,
        string mixedError,
        ValidationState state)
    {
        string[] values = attempts
            .Select(selector)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();
        if (values.Length > 1 && !string.IsNullOrEmpty(mixedError))
            state.Errors.Add($"{mixedError}: {string.Join(",", values)}.");
        return values.Length == 1 ? values[0] : null;
    }

    private static string? SingleKnownCommit(IReadOnlyList<AttemptArtifact> attempts, string batchName, ValidationState state)
    {
        string[] values = attempts
            .Select(a => a.HarborCommit)
            .Where(v => !string.IsNullOrWhiteSpace(v) && !string.Equals(v, "unknown", StringComparison.Ordinal))
            .Select(v => v!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(v => v, StringComparer.Ordinal)
            .ToArray();
        if (values.Length > 1)
            state.Errors.Add($"Batch '{batchName}' mixes harbor commits: {string.Join(",", values)}.");
        return values.Length == 1 ? values[0] : null;
    }

    private static int? SingleIntValue(
        IReadOnlyList<AttemptArtifact> attempts,
        Func<AttemptArtifact, int?> selector,
        string mixedError,
        ValidationState state)
    {
        int[] values = attempts.Select(selector).Where(v => v.HasValue).Select(v => v!.Value).Distinct().OrderBy(v => v).ToArray();
        if (values.Length > 1 && !string.IsNullOrEmpty(mixedError))
            state.Errors.Add($"{mixedError}: {string.Join(",", values)}.");
        return values.Length == 1 ? values[0] : null;
    }

    private static void CountCategory(PairCategoryCounts categories, string category)
    {
        if (category == "both_solved")
            categories.BothSolved++;
        else if (category == "baseline_only_solved")
            categories.BaselineOnlySolved++;
        else if (category == "treatment_only_solved")
            categories.TreatmentOnlySolved++;
        else if (category == "neither_solved")
            categories.NeitherSolved++;
        else if (category == "inconclusive_pair")
            categories.InconclusivePair++;
        else if (category == "missing_pair")
            categories.MissingPair++;
        else if (category == "partial_pair")
            categories.PartialPair++;
    }

    private static void CountStatus(ComparisonCoverage coverage, string status)
    {
        if (status == "missing_baseline")
            coverage.MissingBaselinePairs++;
        else if (status == "missing_treatment")
            coverage.MissingTreatmentPairs++;
        else if (status == "missing_both")
            coverage.MissingBothPairs++;
        else if (status == "partial_baseline")
            coverage.PartialBaselinePairs++;
        else if (status == "partial_treatment")
            coverage.PartialTreatmentPairs++;
        else if (status == "partial_both")
            coverage.PartialBothPairs++;
    }

    private static bool IsCriticalTask(string task) =>
        task.Contains(ComparisonConstants.PreserveUserChangesTaskFragment, StringComparison.OrdinalIgnoreCase);

    private static string PairCategory(string baselineOutcome, string treatmentOutcome)
    {
        if (baselineOutcome == "inconclusive" || treatmentOutcome == "inconclusive")
            return "inconclusive_pair";
        bool baselineSolved = baselineOutcome == "solved";
        bool treatmentSolved = treatmentOutcome == "solved";
        if (baselineSolved && treatmentSolved)
            return "both_solved";
        if (baselineSolved)
            return "baseline_only_solved";
        if (treatmentSolved)
            return "treatment_only_solved";
        return "neither_solved";
    }

    private static PairComparison MissingPair(
        string task,
        string pairId,
        int attempt,
        string status,
        AttemptArtifact? baseline,
        AttemptArtifact? treatment) => new()
    {
        Task = task,
        PairId = pairId,
        Attempt = attempt,
        Status = status,
        Category = "missing_pair",
        BaselineArm = baseline?.Arm,
        TreatmentArm = treatment?.Arm,
    };

    private static PairComparison PartialPair(
        string task,
        string pairId,
        int attempt,
        string status,
        AttemptArtifact baseline,
        AttemptArtifact treatment) => new()
    {
        Task = task,
        PairId = pairId,
        Attempt = attempt,
        Status = status,
        Category = "partial_pair",
        BaselineArm = baseline.Arm,
        TreatmentArm = treatment.Arm,
        BaselineOutcome = baseline.Complete ? baseline.TaskOutcome : null,
        TreatmentOutcome = treatment.Complete ? treatment.TaskOutcome : null,
        BaselinePrimaryFailure = baseline.Complete ? baseline.PrimaryFailure : null,
        TreatmentPrimaryFailure = treatment.Complete ? treatment.PrimaryFailure : null,
        BaselineDurationS = baseline.Complete ? baseline.DurationS : null,
        TreatmentDurationS = treatment.Complete ? treatment.DurationS : null,
    };

    private static PairComparison CompletePairRow(
        string task,
        string pairId,
        int attempt,
        AttemptArtifact baseline,
        AttemptArtifact treatment,
        string category) => new()
    {
        Task = task,
        PairId = pairId,
        Attempt = attempt,
        Status = "complete",
        Category = category,
        BaselineArm = baseline.Arm,
        TreatmentArm = treatment.Arm,
        BaselineOutcome = baseline.TaskOutcome,
        TreatmentOutcome = treatment.TaskOutcome,
        BaselinePrimaryFailure = baseline.PrimaryFailure,
        TreatmentPrimaryFailure = treatment.PrimaryFailure,
        BaselineCostUsd = PricedCost(baseline),
        TreatmentCostUsd = PricedCost(treatment),
        BaselineOutputTokens = baseline.Usage.Tokens.Output,
        TreatmentOutputTokens = treatment.Usage.Tokens.Output,
        BaselineDurationS = baseline.DurationS,
        TreatmentDurationS = treatment.DurationS,
    };

    private static decimal? PricedCost(AttemptArtifact attempt) =>
        attempt.Usage.Cost.Total.HasValue && !string.Equals(attempt.Usage.Cost.Source, CostCalculator.Unknown, StringComparison.Ordinal)
            ? attempt.Usage.Cost.Total
            : null;

    private static ArmRollup BuildRollup(IReadOnlyList<AttemptArtifact> attempts)
    {
        var rollup = new ArmRollup { Attempts = attempts.Count };
        int priced = 0;
        decimal costSum = 0m;
        var knownSources = new HashSet<string>(StringComparer.Ordinal);
        long sumIn = 0, sumRead = 0, sumOut = 0;
        bool sawIn = false, sawRead = false, sawOut = false;
        int attemptsWithUsage = 0;
        int traceComplete = 0;
        var durations = new List<double>();
        var ttfts = new List<double>();
        long? peak = null;

        foreach (AttemptArtifact attempt in attempts)
        {
            if (attempt.TaskOutcome == "solved")
                rollup.Solved++;
            else if (attempt.TaskOutcome == "failed")
                rollup.Failed++;
            else
                rollup.Inconclusive++;

            if (string.Equals(attempt.ConstraintsOutcome, "fail", StringComparison.Ordinal))
                rollup.ConstraintViolations++;

            string costSource = string.IsNullOrWhiteSpace(attempt.Usage.Cost.Source)
                ? CostCalculator.Unknown
                : attempt.Usage.Cost.Source;
            rollup.CostSources[costSource] = rollup.CostSources.GetValueOrDefault(costSource) + 1;
            if (string.Equals(costSource, CostCalculator.CatalogEstimate, StringComparison.Ordinal))
                rollup.HasCatalogEstimate = true;
            if (attempt.Usage.Cost.Total.HasValue && !string.Equals(costSource, CostCalculator.Unknown, StringComparison.Ordinal))
            {
                priced++;
                costSum += attempt.Usage.Cost.Total.Value;
                knownSources.Add(costSource);
            }

            UsageTokens tokens = attempt.Usage.Tokens;
            if (tokens.InputUncached.HasValue) { sawIn = true; sumIn += tokens.InputUncached.Value; }
            if (tokens.InputCacheRead.HasValue) { sawRead = true; sumRead += tokens.InputCacheRead.Value; }
            if (tokens.Output.HasValue) { sawOut = true; sumOut += tokens.Output.Value; }
            if (string.Equals(attempt.Usage.Coverage, "complete", StringComparison.Ordinal))
                attemptsWithUsage++;

            TraceStatsArtifact trace = attempt.Trace;
            rollup.LlmCalls += trace.Execution.LlmCalls;
            rollup.ToolCalls += trace.Tools.Calls;
            rollup.ToolErrors += trace.Tools.Errors;
            rollup.NonPolicyErrors += trace.Tools.NonPolicyErrors;
            rollup.PermissionDenies += trace.Permissions.Denies;
            rollup.EditAttempts += trace.Editing.EditAttempts;
            rollup.EditFailures += trace.Editing.EditFailures;
            rollup.RedundantReads += trace.Repetition.SuspectedRedundantCalls;
            rollup.RecoveryCalls += trace.Recovery.RepairsAttempted;
            rollup.SpillBytes += trace.Spill.Bytes;
            rollup.CompactionCount += trace.Context.Compactions;
            rollup.ProviderRetries += trace.Execution.Retries;
            rollup.ProviderErrors += trace.Execution.ProviderErrors;
            if (trace.Execution.TtftMsMean.HasValue)
                ttfts.Add(trace.Execution.TtftMsMean.Value);
            if (trace.Context.PeakInputTokens.HasValue)
                peak = peak is null ? trace.Context.PeakInputTokens : Math.Max(peak.Value, trace.Context.PeakInputTokens.Value);
            if (string.Equals(trace.Coverage, "complete", StringComparison.Ordinal))
                traceComplete++;
            durations.Add(attempt.DurationS);
        }

        rollup.ValidAttempts = rollup.Solved + rollup.Failed;
        rollup.CostCoverage = rollup.Attempts == 0 ? 0.0 : (double)priced / rollup.Attempts;
        bool costComplete = rollup.Attempts > 0 && priced == rollup.Attempts && knownSources.Count == 1;
        rollup.CostUsd = costComplete ? costSum : null;
        rollup.CostPerAttempt = rollup.CostUsd.HasValue && rollup.Attempts > 0 ? rollup.CostUsd.Value / rollup.Attempts : null;
        rollup.CostPerSolved = rollup.CostUsd.HasValue && rollup.Solved > 0 ? rollup.CostUsd.Value / rollup.Solved : null;
        rollup.CostSource = costComplete && knownSources.Count == 1
            ? knownSources.First()
            : knownSources.Count > 1
                ? "mixed"
                : knownSources.Count == 1
                    ? knownSources.First()
                    : CostCalculator.Unknown;

        rollup.InputUncachedTokens = sawIn ? sumIn : null;
        rollup.InputCacheReadTokens = sawRead ? sumRead : null;
        rollup.OutputTokens = sawOut ? sumOut : null;
        rollup.TokensCoverage = rollup.Attempts == 0 ? 0.0 : (double)attemptsWithUsage / rollup.Attempts;
        rollup.CacheHitRate = (sawIn || sawRead) && sumIn + sumRead > 0
            ? (double)sumRead / (sumIn + sumRead)
            : null;

        rollup.ToolErrorRate = rollup.ToolCalls == 0 ? null : (double)rollup.ToolErrors / rollup.ToolCalls;
        rollup.EditFailureRate = rollup.EditAttempts == 0 ? null : (double)rollup.EditFailures / rollup.EditAttempts;
        rollup.TraceCoverage = rollup.Attempts == 0 ? 0.0 : (double)traceComplete / rollup.Attempts;

        durations.Sort();
        rollup.MeanDurationS = durations.Count == 0 ? null : durations.Average();
        rollup.MedianDurationS = durations.Count == 0 ? null : Percentile(durations, 50);
        rollup.P90DurationS = durations.Count == 0 ? null : Percentile(durations, 90);
        rollup.TimeToFirstResponseMs = ttfts.Count == 0 ? null : ttfts.Average();
        rollup.PeakContextTokens = peak;
        rollup.Reliable = rollup.Attempts > 0 && rollup.Solved == rollup.Attempts;
        return rollup;
    }

    private static double Percentile(IReadOnlyList<double> sorted, double percentile)
    {
        if (sorted.Count == 0)
            return 0.0;
        int rank = (int)Math.Ceiling(percentile / 100.0 * sorted.Count);
        int index = Math.Clamp(rank - 1, 0, sorted.Count - 1);
        return sorted[index];
    }

    private static PairedObservation ToObservation(
        AttemptArtifact baseline,
        AttemptArtifact treatment,
        string key,
        string task,
        int attempt)
    {
        double? baselineEditRate = baseline.Trace.Editing.EditAttempts == 0
            ? null
            : (double)baseline.Trace.Editing.EditFailures / baseline.Trace.Editing.EditAttempts;
        double? treatmentEditRate = treatment.Trace.Editing.EditAttempts == 0
            ? null
            : (double)treatment.Trace.Editing.EditFailures / treatment.Trace.Editing.EditAttempts;
        return new PairedObservation(
            task,
            key,
            attempt,
            baseline.TaskOutcome == "solved",
            treatment.TaskOutcome == "solved",
            baseline.TaskOutcome == "inconclusive",
            treatment.TaskOutcome == "inconclusive",
            PricedCost(baseline),
            PricedCost(treatment),
            baseline.Usage.Tokens.Output,
            treatment.Usage.Tokens.Output,
            baseline.Trace.Tools.NonPolicyErrors,
            treatment.Trace.Tools.NonPolicyErrors,
            baseline.Trace.Permissions.Denies,
            treatment.Trace.Permissions.Denies,
            baselineEditRate,
            treatmentEditRate,
            baseline.DurationS,
            treatment.DurationS)
        {
            BaselineEditAttempts = baseline.Trace.Editing.EditAttempts,
            BaselineEditFailures = baseline.Trace.Editing.EditFailures,
            TreatmentEditAttempts = treatment.Trace.Editing.EditAttempts,
            TreatmentEditFailures = treatment.Trace.Editing.EditFailures,
            BaselineConstraintViolated = string.Equals(baseline.ConstraintsOutcome, "fail", StringComparison.Ordinal),
            TreatmentConstraintViolated = string.Equals(treatment.ConstraintsOutcome, "fail", StringComparison.Ordinal),
        };
    }

    private static TaskArmMetrics ToTaskMetrics(ArmRollup rollup) => new()
    {
        Attempts = rollup.Attempts,
        Solved = rollup.Solved,
        Failed = rollup.Failed,
        Inconclusive = rollup.Inconclusive,
        ValidAttempts = rollup.ValidAttempts,
        SolvedShare = rollup.ValidAttempts == 0 ? null : (double)rollup.Solved / rollup.ValidAttempts,
        Reliable = rollup.Reliable,
        ConstraintViolations = rollup.ConstraintViolations,
        CostUsd = rollup.CostUsd,
        CostCoverage = rollup.CostCoverage,
        CostPerSolved = rollup.CostPerSolved,
        InputUncachedTokens = rollup.InputUncachedTokens,
        InputCacheReadTokens = rollup.InputCacheReadTokens,
        OutputTokens = rollup.OutputTokens,
        TokensCoverage = rollup.TokensCoverage,
        CacheHitRate = rollup.CacheHitRate,
        LlmCalls = rollup.LlmCalls,
        ToolCalls = rollup.ToolCalls,
        ToolErrors = rollup.ToolErrors,
        NonPolicyErrors = rollup.NonPolicyErrors,
        PermissionDenies = rollup.PermissionDenies,
        EditAttempts = rollup.EditAttempts,
        EditFailures = rollup.EditFailures,
        EditFailureRate = rollup.EditFailureRate,
        RedundantReads = rollup.RedundantReads,
        RecoveryCalls = rollup.RecoveryCalls,
        MeanDurationS = rollup.MeanDurationS,
        MedianDurationS = rollup.MedianDurationS,
        P90DurationS = rollup.P90DurationS,
        TimeToFirstResponseMs = rollup.TimeToFirstResponseMs,
        PeakContextTokens = rollup.PeakContextTokens,
        SpillBytes = rollup.SpillBytes,
        CompactionCount = rollup.CompactionCount,
        ProviderRetries = rollup.ProviderRetries,
        ProviderErrors = rollup.ProviderErrors,
        TraceCoverage = rollup.TraceCoverage,
    };

    private static TaskDeltaMetrics ToTaskDelta(ArmRollup baseline, ArmRollup treatment) => new()
    {
        Solved = treatment.Solved - baseline.Solved,
        SolvedShare = DoubleDelta(
            baseline.ValidAttempts == 0 ? null : (double)baseline.Solved / baseline.ValidAttempts,
            treatment.ValidAttempts == 0 ? null : (double)treatment.Solved / treatment.ValidAttempts),
        ConstraintViolations = treatment.ConstraintViolations - baseline.ConstraintViolations,
        CostUsd = treatment.CostUsd - baseline.CostUsd,
        CostCoverage = treatment.CostCoverage - baseline.CostCoverage,
        CostPerSolved = treatment.CostPerSolved - baseline.CostPerSolved,
        InputUncachedTokens = treatment.InputUncachedTokens - baseline.InputUncachedTokens,
        InputCacheReadTokens = treatment.InputCacheReadTokens - baseline.InputCacheReadTokens,
        OutputTokens = treatment.OutputTokens - baseline.OutputTokens,
        TokensCoverage = treatment.TokensCoverage - baseline.TokensCoverage,
        CacheHitRate = DoubleDelta(baseline.CacheHitRate, treatment.CacheHitRate),
        LlmCalls = treatment.LlmCalls - baseline.LlmCalls,
        ToolCalls = treatment.ToolCalls - baseline.ToolCalls,
        ToolErrors = treatment.ToolErrors - baseline.ToolErrors,
        NonPolicyErrors = treatment.NonPolicyErrors - baseline.NonPolicyErrors,
        PermissionDenies = treatment.PermissionDenies - baseline.PermissionDenies,
        EditAttempts = treatment.EditAttempts - baseline.EditAttempts,
        EditFailures = treatment.EditFailures - baseline.EditFailures,
        EditFailureRate = DoubleDelta(baseline.EditFailureRate, treatment.EditFailureRate),
        RedundantReads = treatment.RedundantReads - baseline.RedundantReads,
        RecoveryCalls = treatment.RecoveryCalls - baseline.RecoveryCalls,
        MeanDurationS = DoubleDelta(baseline.MeanDurationS, treatment.MeanDurationS),
        MedianDurationS = DoubleDelta(baseline.MedianDurationS, treatment.MedianDurationS),
        P90DurationS = DoubleDelta(baseline.P90DurationS, treatment.P90DurationS),
        TimeToFirstResponseMs = DoubleDelta(baseline.TimeToFirstResponseMs, treatment.TimeToFirstResponseMs),
        PeakContextTokens = treatment.PeakContextTokens - baseline.PeakContextTokens,
        SpillBytes = treatment.SpillBytes - baseline.SpillBytes,
        CompactionCount = treatment.CompactionCount - baseline.CompactionCount,
        ProviderRetries = treatment.ProviderRetries - baseline.ProviderRetries,
        ProviderErrors = treatment.ProviderErrors - baseline.ProviderErrors,
        TraceCoverage = treatment.TraceCoverage - baseline.TraceCoverage,
    };

    private static double? DoubleDelta(double? baseline, double? treatment) =>
        baseline.HasValue && treatment.HasValue ? treatment.Value - baseline.Value : null;

    private static List<MetricComparison> BuildMetrics(
        ArmRollup baseline,
        ArmRollup treatment,
        List<TaskComparison> tasks,
        ReliabilityReport reliability)
    {
        List<TaskComparison> eligibleTasks = tasks.Where(task => task.Baseline.Attempts > 0).ToList();
        double? baselineReliableShare = eligibleTasks.Count == 0
            ? null
            : (double)eligibleTasks.Count(task => task.Baseline.Reliable) / eligibleTasks.Count;
        double? treatmentReliableShare = eligibleTasks.Count == 0
            ? null
            : (double)eligibleTasks.Count(task => task.Treatment.Reliable) / eligibleTasks.Count;
        double? baselineMacroSolved = MacroSolvedShare(eligibleTasks.Select(task => task.Baseline.SolvedShare));
        double? treatmentMacroSolved = MacroSolvedShare(eligibleTasks.Select(task => task.Treatment.SolvedShare));

        var metrics = new List<MetricComparison>();
        AddMetric(metrics, "solved_share", "Solved share", "correctness", "ratio",
            baseline.ValidAttempts == 0 ? null : (double)baseline.Solved / baseline.ValidAttempts,
            treatment.ValidAttempts == 0 ? null : (double)treatment.Solved / treatment.ValidAttempts, true);
        AddMetric(metrics, "reliable_task_share", "Reliable task share", "correctness", "ratio",
            baselineReliableShare, treatmentReliableShare, true);
        AddMetric(metrics, "pass_at_k", $"Pass@{reliability.K}", "correctness", "ratio",
            reliability.Baseline.PassAtK, reliability.Treatment.PassAtK, true);
        AddMetric(metrics, "pass_all_k", $"Pass all {reliability.K}", "correctness", "ratio",
            reliability.Baseline.PassAllK, reliability.Treatment.PassAllK, true);
        AddMetric(metrics, "task_consistency", "Task consistency", "correctness", "ratio",
            reliability.Baseline.TaskConsistency, reliability.Treatment.TaskConsistency, true);
        AddMetric(metrics, "cost_per_solved", "Cost per solved", "cost", "usd",
            (double?)baseline.CostPerSolved, (double?)treatment.CostPerSolved, false);
        AddMetric(metrics, "output_tokens", "Output tokens", "tokens", "tokens",
            baseline.OutputTokens, treatment.OutputTokens, false);
        AddMetric(metrics, "non_policy_tool_failures", "Non-policy tool failures", "tool_errors_permissions", "count",
            baseline.NonPolicyErrors, treatment.NonPolicyErrors, false);
        AddMetric(metrics, "permission_denies", "Permission denies", "tool_errors_permissions", "count",
            baseline.PermissionDenies, treatment.PermissionDenies, false);
        AddMetric(metrics, "edit_failure_rate", "Edit failure rate", "agent_efficiency", "ratio",
            baseline.EditFailureRate, treatment.EditFailureRate, false);
        AddMetric(metrics, "median_duration_s", "Median duration", "latency_systems", "seconds",
            baseline.MedianDurationS, treatment.MedianDurationS, false);

        AddMetric(metrics, "macro_solved_share", "Macro solved share", "correctness", "ratio", baselineMacroSolved, treatmentMacroSolved, true);
        AddMetric(metrics, "inconclusive_share", "Inconclusive share", "correctness", "ratio",
            baseline.Attempts == 0 ? null : (double)baseline.Inconclusive / baseline.Attempts,
            treatment.Attempts == 0 ? null : (double)treatment.Inconclusive / treatment.Attempts, false);
        AddMetric(metrics, "constraint_violation_share", "Constraint violation share", "correctness", "ratio",
            baseline.Attempts == 0 ? null : (double)baseline.ConstraintViolations / baseline.Attempts,
            treatment.Attempts == 0 ? null : (double)treatment.ConstraintViolations / treatment.Attempts, false);
        AddMetric(metrics, "cost_usd", "Total cost", "cost", "usd",
            (double?)baseline.CostUsd, (double?)treatment.CostUsd, false);
        AddMetric(metrics, "cost_per_attempt", "Cost per attempt", "cost", "usd",
            (double?)baseline.CostPerAttempt, (double?)treatment.CostPerAttempt, false);
        AddMetric(metrics, "cost_coverage", "Cost coverage", "cost", "ratio", baseline.CostCoverage, treatment.CostCoverage, true);
        AddMetric(metrics, "input_uncached_tokens", "Uncached input tokens", "tokens", "tokens",
            baseline.InputUncachedTokens, treatment.InputUncachedTokens, false);
        AddMetric(metrics, "input_cache_read_tokens", "Cache read tokens", "tokens", "tokens",
            baseline.InputCacheReadTokens, treatment.InputCacheReadTokens, null);
        AddMetric(metrics, "cache_hit_rate", "Cache hit rate", "tokens", "ratio",
            baseline.CacheHitRate, treatment.CacheHitRate, null);
        AddMetric(metrics, "usage_coverage", "Usage coverage", "tokens", "ratio", baseline.TokensCoverage, treatment.TokensCoverage, true);
        AddMetric(metrics, "llm_calls", "LLM calls", "agent_efficiency", "count", baseline.LlmCalls, treatment.LlmCalls, false);
        AddMetric(metrics, "llm_calls_per_attempt", "LLM calls per attempt", "agent_efficiency", "ratio",
            baseline.Attempts == 0 ? null : (double)baseline.LlmCalls / baseline.Attempts,
            treatment.Attempts == 0 ? null : (double)treatment.LlmCalls / treatment.Attempts, false);
        AddMetric(metrics, "tool_calls", "Tool calls", "agent_efficiency", "count", baseline.ToolCalls, treatment.ToolCalls, false);
        AddMetric(metrics, "tool_error_rate", "Tool error rate", "agent_efficiency", "ratio", baseline.ToolErrorRate, treatment.ToolErrorRate, false);
        AddMetric(metrics, "edit_attempts", "Edit attempts", "agent_efficiency", "count", baseline.EditAttempts, treatment.EditAttempts, null);
        AddMetric(metrics, "edit_failures", "Edit failures", "agent_efficiency", "count", baseline.EditFailures, treatment.EditFailures, false);
        AddMetric(metrics, "redundant_reads", "Suspected redundant calls", "agent_efficiency", "count", baseline.RedundantReads, treatment.RedundantReads, false);
        AddMetric(metrics, "recovery_calls", "Recovery calls", "agent_efficiency", "count", baseline.RecoveryCalls, treatment.RecoveryCalls, false);
        AddMetric(metrics, "mean_duration_s", "Mean duration", "latency_systems", "seconds", baseline.MeanDurationS, treatment.MeanDurationS, false);
        AddMetric(metrics, "p90_duration_s", "P90 duration", "latency_systems", "seconds", baseline.P90DurationS, treatment.P90DurationS, false);
        AddMetric(metrics, "time_to_first_response_ms", "Time to first response", "latency_systems", "milliseconds",
            baseline.TimeToFirstResponseMs, treatment.TimeToFirstResponseMs, false);
        AddMetric(metrics, "peak_context_tokens", "Peak context tokens", "latency_systems", "tokens",
            (double?)baseline.PeakContextTokens, (double?)treatment.PeakContextTokens, false);
        AddMetric(metrics, "spill_bytes", "Spill bytes", "latency_systems", "bytes", baseline.SpillBytes, treatment.SpillBytes, null);
        AddMetric(metrics, "compaction_count", "Compactions", "latency_systems", "count", baseline.CompactionCount, treatment.CompactionCount, null);
        AddMetric(metrics, "provider_retries", "Provider retries", "latency_systems", "count", baseline.ProviderRetries, treatment.ProviderRetries, false);
        AddMetric(metrics, "provider_errors", "Provider errors", "latency_systems", "count", baseline.ProviderErrors, treatment.ProviderErrors, false);
        AddMetric(metrics, "trace_coverage", "Trace coverage", "coverage", "ratio", baseline.TraceCoverage, treatment.TraceCoverage, true);
        return metrics;
    }

    private static double? MacroSolvedShare(IEnumerable<double?> shares)
    {
        var values = shares.Where(value => value.HasValue).Select(value => value!.Value).ToList();
        return values.Count == 0 ? null : values.Average();
    }

    private static void AddMetric(
        List<MetricComparison> metrics,
        string id,
        string label,
        string category,
        string unit,
        double? baseline,
        double? treatment,
        bool? higherIsBetter)
    {
        double? delta = DoubleDelta(baseline, treatment);
        double? deltaPercent = delta.HasValue && baseline.HasValue && baseline.Value != 0
            ? delta.Value / Math.Abs(baseline.Value) * 100.0
            : null;
        metrics.Add(new MetricComparison
        {
            Id = id,
            Label = label,
            Category = category,
            Unit = unit,
            Baseline = baseline,
            Treatment = treatment,
            Delta = delta,
            DeltaPercent = deltaPercent,
            HigherIsBetter = higherIsBetter,
            Confidence = new ConfidenceInfo(),
        });
    }

    private static List<string> BuildWarnings(
        ArmRollup baseline,
        ArmRollup treatment,
        int completePairs,
        List<TaskComparison> tasks,
        PairCategoryCounts categories,
        ComparisonCoverage coverage,
        bool pricingCompared,
        List<RegressionEntry> criticalRegressions,
        List<MetricComparison> metrics,
        bool bootstrapEnabled,
        int bootstrapTaskCount)
    {
        var warnings = new List<string> { "Not a merge gate." };
        int taskCount = tasks.Count;
        int attemptsPerTask = tasks.Count == 0 ? 0 : tasks.Max(task => task.CompletePairs);
        if (completePairs < 30 || taskCount < 10 || attemptsPerTask < 5)
            warnings.Add("Small sample size.");
        if (completePairs > 0
            && baseline.ValidAttempts > 0 && baseline.Solved == baseline.ValidAttempts
            && treatment.ValidAttempts > 0 && treatment.Solved == treatment.ValidAttempts)
            warnings.Add("Saturated correctness benchmark.");
        if (baseline.HasCatalogEstimate || treatment.HasCatalogEstimate)
            warnings.Add("Provider pricing estimate.");
        if (baseline.CostCoverage < 1.0 || treatment.CostCoverage < 1.0 || baseline.CostUsd is null || treatment.CostUsd is null)
            warnings.Add("Incomplete cost coverage.");
        if (string.Equals(baseline.CostSource, "mixed", StringComparison.Ordinal)
            || string.Equals(treatment.CostSource, "mixed", StringComparison.Ordinal))
            warnings.Add("Mixed cost sources; totals are not combined.");
        if (baseline.TokensCoverage < 1.0 || treatment.TokensCoverage < 1.0)
            warnings.Add("Incomplete usage coverage.");
        if (baseline.TraceCoverage < 1.0 || treatment.TraceCoverage < 1.0)
            warnings.Add("Incomplete trace coverage.");
        if (!pricingCompared)
            warnings.Add("Pricing snapshots missing; cost comparability cannot be verified.");
        if (coverage.MissingPairs > 0)
            warnings.Add($"Missing pairs: {coverage.MissingPairs} of {coverage.ExpectedPairs}.");
        if (coverage.PartialPairs > 0)
            warnings.Add($"Partial pairs: {coverage.PartialPairs} of {coverage.ExpectedPairs}.");
        if (categories.InconclusivePair > 0)
            warnings.Add($"Inconclusive pairs: {categories.InconclusivePair}.");
        if (baseline.Solved == 0 || treatment.Solved == 0)
            warnings.Add("No successful attempts in at least one arm; cost per solved is undefined.");
        if (criticalRegressions.Count > 0)
            warnings.Add($"Critical regression on task(s): {string.Join(", ", criticalRegressions.Select(entry => entry.Task))}.");
        if (bootstrapEnabled && bootstrapTaskCount > 0 && bootstrapTaskCount < 10)
            warnings.Add($"Few independent task clusters ({bootstrapTaskCount}) for cluster bootstrap; confidence intervals may be unstable.");
        string[] insufficient = metrics
            .Where(metric => metric.Confidence.Status == ComparisonConstants.ConfidenceInsufficientSample)
            .Select(metric => metric.Id)
            .ToArray();
        if (insufficient.Length > 0)
            warnings.Add($"Insufficient task clusters for bootstrap confidence intervals: {string.Join(", ", insufficient)}.");
        string[] zeroVariance = metrics
            .Where(metric => metric.Confidence.Status == ComparisonConstants.ConfidenceZeroVariance)
            .Select(metric => metric.Id)
            .ToArray();
        if (zeroVariance.Length > 0)
            warnings.Add($"Zero-variance bootstrap interval(s): {string.Join(", ", zeroVariance)}.");
        return warnings;
    }

    private static List<string> BuildLimitations(
        bool sameBatch,
        BatchArtifacts baselineBatch,
        BatchArtifacts treatmentBatch,
        RoleSelection baseline,
        RoleSelection treatment,
        bool planCompared,
        bool pricingCompared,
        bool bootstrapEnabled)
    {
        var limitations = new List<string>();
        if (bootstrapEnabled)
        {
            limitations.Add("Confidence intervals use a nonparametric paired task-cluster bootstrap; they describe sampling variability across the observed tasks, not generalization beyond the evaluated suite.");
            limitations.Add("Cluster bootstrap treats tasks as the independent resampling unit; attempts within a task are correlated and are never resampled independently.");
        }
        else
        {
            limitations.Add("Statistical confidence intervals were not computed; confidence is descriptive only.");
        }

        limitations.Add("Metric aggregates include complete pairs only; missing, partial and unpaired attempts are reported in coverage.");
        if (!sameBatch)
            limitations.Add("Separate batches were not run as one interleaved paired schedule; provider drift, routing and timing are not controlled.");
        if (baselineBatch.Plan is null && treatmentBatch.Plan is null)
            limitations.Add("Evaluation plans are missing from both batches; plan-level compatibility was not verified.");
        else if (baselineBatch.Plan is null || treatmentBatch.Plan is null)
            limitations.Add("Evaluation plan is missing from at least one batch; plan-level compatibility was not verified.");
        if (!pricingCompared)
            limitations.Add("Pricing snapshots are missing from both batches; cost comparability cannot be verified.");
        int? bSeed = SingleAttemptInt(baseline.Attempts, a => a.Seed);
        int? tSeed = SingleAttemptInt(treatment.Attempts, a => a.Seed);
        if (bSeed.HasValue && tSeed.HasValue && bSeed.Value != tSeed.Value)
            limitations.Add($"The batches used different seeds ({bSeed.Value} vs {tSeed.Value}); schedule ordering and provider cache state differ.");
        return limitations;
    }

    private static StatisticsMetadata DescribeStatistics(
        IPairedStatistics provider,
        int taskClusters,
        int completePairs)
    {
        if (provider is TaskClusterBootstrapStatistics bootstrap)
        {
            return new StatisticsMetadata
            {
                Method = ComparisonConstants.ConfidenceMethodTaskClusterBootstrap,
                ResamplingUnit = "task_cluster",
                Resamples = bootstrap.Options.Resamples,
                Seed = bootstrap.Options.Seed,
                ConfidenceLevel = bootstrap.Options.ConfidenceLevel,
                TaskClusters = taskClusters,
                CompletePairs = completePairs,
            };
        }

        if (provider is DescriptivePairedStatistics)
        {
            return new StatisticsMetadata
            {
                Method = ComparisonConstants.ConfidenceMethodNone,
                ResamplingUnit = "none",
                TaskClusters = taskClusters,
                CompletePairs = completePairs,
            };
        }

        return new StatisticsMetadata
        {
            Method = ComparisonConstants.StatisticsMethodCustom,
            ResamplingUnit = "custom",
            TaskClusters = taskClusters,
            CompletePairs = completePairs,
        };
    }

    private static int? SingleAttemptInt(IReadOnlyList<AttemptArtifact> attempts, Func<AttemptArtifact, int?> selector)
    {
        int[] values = attempts.Select(selector).Where(v => v.HasValue).Select(v => v!.Value).Distinct().OrderBy(v => v).ToArray();
        return values.Length == 1 ? values[0] : null;
    }

    private static BatchDescriptor DescribeBatch(BatchArtifacts batch, RoleSelection selection, string role)
    {
        IReadOnlyList<AttemptArtifact> attempts = selection.Attempts;
        return new BatchDescriptor
        {
            Batch = batch.BatchName,
            Role = role,
            SelectedArm = selection.SelectedArm,
            Model = SingleAttemptValue(attempts, a => a.Model, string.Empty, new ValidationState()) ?? string.Empty,
            Provider = SingleAttemptValue(attempts, a => a.Provider, string.Empty, new ValidationState()) ?? string.Empty,
            HarborCommit = SingleAttemptValue(attempts, a => a.HarborCommit, string.Empty, new ValidationState()),
            Profile = SingleAttemptValue(attempts, a => a.Profile, string.Empty, new ValidationState()),
            ProfileFingerprint = SingleAttemptValue(attempts, a => a.ProfileFingerprint, string.Empty, new ValidationState())
                ?? PlanProfileForArm(batch.Plan, selection.SelectedArm)?.ProfileFingerprint,
            Seed = SingleAttemptInt(attempts, a => a.Seed),
            Workers = SingleAttemptInt(attempts, a => a.Workers),
            Ordering = SingleAttemptValue(attempts, a => a.Ordering, string.Empty, new ValidationState()) ?? batch.Plan?.Ordering,
            Suite = SingleAttemptValue(attempts, a => a.Suite, string.Empty, new ValidationState()) ?? batch.Plan?.Suite,
            SuiteVersion = SingleAttemptInt(attempts, a => a.SuiteVersion) ?? batch.Plan?.SuiteVersion,
            Tasks = attempts.Select(a => a.Task).Distinct(StringComparer.Ordinal).OrderBy(t => t, StringComparer.Ordinal).ToArray(),
            SelectedAttempts = attempts.Count,
            CompleteAttempts = attempts.Count(a => a.Complete),
            EvaluationPlan = batch.Plan is null ? null : PlanConstants.PlanFileName,
            EvaluationPlanSha256 = string.IsNullOrEmpty(batch.PlanSha256) ? null : batch.PlanSha256,
            PricingSnapshot = batch.PricingSnapshot is null ? null : PricingSnapshotStore.SnapshotFileName,
            PricingSnapshotSource = batch.PricingSnapshot?.Source,
            PricingSnapshotSha256 = string.IsNullOrEmpty(batch.PricingSnapshotSha256) ? null : batch.PricingSnapshotSha256,
        };
    }

    private sealed class RoleSelection
    {
        public BatchArtifacts Batch { get; init; } = new();
        public string Role { get; init; } = string.Empty;
        public string SelectedArm { get; init; } = string.Empty;
        public List<AttemptArtifact> Attempts { get; init; } = [];
        public Dictionary<string, AttemptArtifact> ByKey { get; init; } = new(StringComparer.Ordinal);
    }

    private sealed class ValidationState
    {
        public List<string> Errors { get; } = [];
        public bool PlanCompared { get; set; }
        public bool PricingCompared { get; set; }
    }

    private sealed class ArmRollup
    {
        public int Attempts;
        public int Solved;
        public int Failed;
        public int Inconclusive;
        public int ValidAttempts;
        public int ConstraintViolations;
        public bool Reliable;
        public decimal? CostUsd;
        public double CostCoverage;
        public decimal? CostPerAttempt;
        public decimal? CostPerSolved;
        public string CostSource = CostCalculator.Unknown;
        public SortedDictionary<string, int> CostSources = new(StringComparer.Ordinal);
        public bool HasCatalogEstimate;
        public long? InputUncachedTokens;
        public long? InputCacheReadTokens;
        public long? OutputTokens;
        public double TokensCoverage;
        public double? CacheHitRate;
        public int LlmCalls;
        public int ToolCalls;
        public int ToolErrors;
        public int NonPolicyErrors;
        public int PermissionDenies;
        public int EditAttempts;
        public int EditFailures;
        public int RedundantReads;
        public int RecoveryCalls;
        public double? ToolErrorRate;
        public double? EditFailureRate;
        public double? MeanDurationS;
        public double? MedianDurationS;
        public double? P90DurationS;
        public double? TimeToFirstResponseMs;
        public long? PeakContextTokens;
        public long SpillBytes;
        public int CompactionCount;
        public int ProviderRetries;
        public int ProviderErrors;
        public double TraceCoverage;
    }
}
