package binlog

import (
	"fmt"
	"io"
	"sort"
	"strings"
)

// WriteText writes a concise human-readable summary of the report.
func WriteText(w io.Writer, r *Report) {
	fmt.Fprintf(w, "binlog: %s\n", r.File)
	fmt.Fprintf(w, "format: v%d (min reader v%d); build duration %.0f ms; finished=%t succeeded=%t\n",
		r.Parser.FormatVersion, r.Parser.MinimumReaderVersion, r.Build.DurationMs, r.Build.Finished, r.Build.Succeeded)
	fmt.Fprintf(w, "parser: strings=%d nvl=%d parse_errors=%d bad_string_refs=%d bad_nvl_refs=%d unknown_records=%d\n",
		r.Parser.Strings, r.Parser.NameValueLists, r.Parser.ParseErrorCount(),
		r.Parser.BadStringRefs, r.Parser.BadNameValueListRefs, r.Parser.UnknownRecords)
	if len(r.Parser.ParseErrorSamples) > 0 {
		fmt.Fprintln(w, "parser errors:")
		for _, sample := range r.Parser.ParseErrorSamples {
			fmt.Fprintf(w, "  %s\n", sample)
		}
	}
	fmt.Fprintf(w, "stats: projects=%d/%d unique=%d targets=%d/%d tasks=%d/%d skipped=%d messages=%d warnings=%d errors=%d evaluations=%d\n",
		r.Stats.ProjectsStarted, r.Stats.ProjectsFinished, r.Stats.UniqueProjects,
		r.Stats.TargetsStarted, r.Stats.TargetsFinished, r.Stats.TasksStarted, r.Stats.TasksFinished,
		r.TargetSkipped.Total, r.Stats.Messages, r.Stats.Warnings, r.Stats.Errors, r.Stats.Evaluations)

	// CoreCompile.
	totalCC := 0.0
	maxCC := 0.0
	for _, cc := range r.CoreCompile {
		totalCC += cc.DurationMs
		if cc.DurationMs > maxCC {
			maxCC = cc.DurationMs
		}
	}
	fmt.Fprintf(w, "\nCoreCompile: %d completed targets, total %.0f ms, max %.0f ms\n", len(r.CoreCompile), totalCC, maxCC)
	for _, cc := range r.CoreCompile {
		flags := ""
		if cc.ProduceReferenceAssembly != "" {
			flags += " pra=" + cc.ProduceReferenceAssembly
		}
		if cc.ReferenceOut != "" {
			flags += " refout"
		}
		if cc.AnalyzerCount > 0 {
			flags += fmt.Sprintf(" analyzers=%d", cc.AnalyzerCount)
		}
		fmt.Fprintf(w, "  %9.0f ms  %-43s %s%s\n", cc.DurationMs, cc.Name, cc.Project, flags)
		if len(cc.Reasons) > 0 {
			for _, reason := range cc.Reasons {
				fmt.Fprintf(w, "             reason: %s\n", reason)
			}
		}
	}

	// Skipped targets.
	fmt.Fprintf(w, "\nTargetSkipped: total=%d\n", r.TargetSkipped.Total)
	reasons := make([]string, 0, len(r.TargetSkipped.ByReason))
	for k := range r.TargetSkipped.ByReason {
		reasons = append(reasons, k)
	}
	sort.Slice(reasons, func(i, j int) bool {
		if r.TargetSkipped.ByReason[reasons[i]] != r.TargetSkipped.ByReason[reasons[j]] {
			return r.TargetSkipped.ByReason[reasons[i]] > r.TargetSkipped.ByReason[reasons[j]]
		}
		return reasons[i] < reasons[j]
	})
	for _, reason := range reasons {
		fmt.Fprintf(w, "  by reason: %-32s %d\n", reason, r.TargetSkipped.ByReason[reason])
	}
	if len(r.TargetSkipped.KeyTargets) > 0 {
		fmt.Fprintf(w, "  key skipped targets: %d\n", len(r.TargetSkipped.KeyTargets))
		limit := len(r.TargetSkipped.KeyTargets)
		if limit > 80 {
			limit = 80
		}
		for _, s := range r.TargetSkipped.KeyTargets[:limit] {
			fmt.Fprintf(w, "    %-28s %-24s %s\n", projectName(s.Project), s.Target, s.SkipReason)
			if s.Condition != "" || s.EvaluatedCondition != "" {
				fmt.Fprintf(w, "      condition=%q evaluated=%q\n", s.Condition, s.EvaluatedCondition)
			}
		}
		if limit < len(r.TargetSkipped.KeyTargets) {
			fmt.Fprintf(w, "    ... %d more in JSON\n", len(r.TargetSkipped.KeyTargets)-limit)
		}
	}

	// Incremental evidence.
	fmt.Fprintf(w, "\nIncremental: building_targets=%d newer_inputs=%d missing_outputs=%d skipping_messages=%d\n",
		len(r.Incremental.BuildingTargets), len(r.Incremental.NewerInputs),
		len(r.Incremental.MissingOutputs), len(r.Incremental.SkippingMessages))
	fmt.Fprintf(w, "  newer inputs (%d, refint=%d):\n", len(r.Incremental.NewerInputs), countRefintNewer(r.Incremental.NewerInputs))
	limit := len(r.Incremental.NewerInputs)
	if limit > 60 {
		limit = 60
	}
	for _, n := range r.Incremental.NewerInputs[:limit] {
		tag := ""
		if n.Refint {
			tag = " [refint]"
		}
		fmt.Fprintf(w, "    %s target=%s%s\n      input:  %s\n      output: %s\n",
			projectName(n.Project), n.Target, tag, n.Input, n.Output)
	}
	if limit < len(r.Incremental.NewerInputs) {
		fmt.Fprintf(w, "    ... %d more in JSON\n", len(r.Incremental.NewerInputs)-limit)
	}
	missingLimit := len(r.Incremental.MissingOutputs)
	if missingLimit > 25 {
		missingLimit = 25
	}
	if missingLimit > 0 {
		fmt.Fprintf(w, "  missing outputs (%d):\n", len(r.Incremental.MissingOutputs))
		for _, m := range r.Incremental.MissingOutputs[:missingLimit] {
			fmt.Fprintf(w, "    %-28s target=%-20s %s\n", projectName(m.Project), m.Target, m.Output)
		}
		if missingLimit < len(r.Incremental.MissingOutputs) {
			fmt.Fprintf(w, "    ... %d more in JSON\n", len(r.Incremental.MissingOutputs)-missingLimit)
		}
	}

	// Refint.
	fmt.Fprintln(w, "\nProduceReferenceAssembly / refint clues:")
	keys := make([]string, 0, len(r.Refint.ProduceReferenceAssemblyCounts))
	for k := range r.Refint.ProduceReferenceAssemblyCounts {
		keys = append(keys, k)
	}
	sort.Strings(keys)
	for _, k := range keys {
		fmt.Fprintf(w, "  ProduceReferenceAssembly=%s: %d projects\n", k, r.Refint.ProduceReferenceAssemblyCounts[k])
	}
	fmt.Fprintf(w, "  CoreCompile entries with /refout: %d (%d unique paths)\n", r.Refint.CoreCompileWithRefOut, len(r.Refint.RefOutPaths))
	fmt.Fprintf(w, "  refint newer inputs: %d across %d projects\n", len(r.Refint.NewerInputsRefint), len(r.Refint.ProjectsWithRefintNewerInput))
	for _, p := range r.Refint.ProjectsWithRefintNewerInput {
		fmt.Fprintf(w, "    %s\n", p)
	}
	if len(r.Refint.NewerInputsRefint) > 0 {
		for _, n := range r.Refint.NewerInputsRefint {
			fmt.Fprintf(w, "    %s target=%s input=%s output=%s\n", projectName(n.Project), n.Target, n.Input, n.Output)
		}
	}

	// Timing.
	fmt.Fprintf(w, "\nTiming: Csc %d tasks total %.0f ms; ResolveAssemblyReference %d tasks total %.0f ms\n",
		r.Timing.CscCount, r.Timing.CscTotalMs, r.Timing.ResolveAssemblyReferenceCount, r.Timing.ResolveAssemblyReferenceTotalMs)
	fmt.Fprintln(w, "  top Csc tasks:")
	limit = len(r.Timing.Csc)
	if limit > 20 {
		limit = 20
	}
	for _, c := range r.Timing.Csc[:limit] {
		fmt.Fprintf(w, "    %9.0f ms  %-43s analyzers=%d\n", c.DurationMs, c.Name, c.AnalyzerCount)
	}
	if limit < len(r.Timing.Csc) {
		fmt.Fprintf(w, "    ... %d more in JSON\n", len(r.Timing.Csc)-limit)
	}
	if len(r.Timing.ResolveAssemblyReference) > 0 {
		fmt.Fprintln(w, "  top ResolveAssemblyReference tasks:")
		limit = len(r.Timing.ResolveAssemblyReference)
		if limit > 10 {
			limit = 10
		}
		for _, t := range r.Timing.ResolveAssemblyReference[:limit] {
			fmt.Fprintf(w, "    %9.0f ms  %s\n", t.DurationMs, projectName(t.Project))
		}
	}
	if len(r.Timing.AnalyzerStats) > 0 {
		fmt.Fprintln(w, "  analyzer usage (projects; Csc envelope ms):")
		limit = len(r.Timing.AnalyzerStats)
		if limit > 25 {
			limit = 25
		}
		for _, a := range r.Timing.AnalyzerStats[:limit] {
			fmt.Fprintf(w, "    projects=%-4d csc_ms=%9.0f  %s\n", a.Projects, a.CscMs, a.Path)
		}
		if limit < len(r.Timing.AnalyzerStats) {
			fmt.Fprintf(w, "    ... %d more in JSON\n", len(r.Timing.AnalyzerStats)-limit)
		}
	}
	fmt.Fprintln(w, "  top targets:")
	limit = len(r.Stats.TargetStats)
	if limit > 12 {
		limit = 12
	}
	for _, t := range r.Stats.TargetStats[:limit] {
		fmt.Fprintf(w, "    %-38s n=%-4d skipped=%-4d total=%9.0f ms max=%8.0f ms\n",
			t.Target, t.Count, t.Skipped, t.TotalMs, t.MaxMs)
	}
	fmt.Fprintln(w, "  top tasks:")
	limit = len(r.Stats.TaskStats)
	if limit > 12 {
		limit = 12
	}
	for _, t := range r.Stats.TaskStats[:limit] {
		fmt.Fprintf(w, "    %-38s n=%-4d total=%9.0f ms max=%8.0f ms\n",
			t.Task, t.Count, t.TotalMs, t.MaxMs)
	}
}

func countRefintNewer(items []NewerInput) int {
	n := 0
	for _, it := range items {
		if it.Refint {
			n++
		}
	}
	return n
}

// SummaryLine returns a one-line summary useful in CI job summaries.
func SummaryLine(r *Report) string {
	refint := len(r.Refint.NewerInputsRefint)
	return fmt.Sprintf("binlog %s: build %.0f ms, CoreCompile %d, newer %d (refint %d), missing %d, skipped %d, parse_errors %d, %s",
		strings.TrimSpace(r.File), r.Build.DurationMs, len(r.CoreCompile),
		len(r.Incremental.NewerInputs), refint, len(r.Incremental.MissingOutputs),
		r.TargetSkipped.Total, r.Parser.ParseErrorCount(), SummaryCC(r))
}

// SummaryCC lists core compile count and total time.
func SummaryCC(r *Report) string {
	total := 0.0
	for _, cc := range r.CoreCompile {
		total += cc.DurationMs
	}
	return fmt.Sprintf("CoreCompile total=%.0fms", total)
}
