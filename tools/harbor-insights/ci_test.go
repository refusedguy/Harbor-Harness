package main

import (
	"context"
	"encoding/json"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"
	"testing"
	"time"
)

func testRuns() []GHRun {
	return []GHRun{
		{ID: 101, Name: "ci", Path: ".github/workflows/ci.yml", WorkflowID: 7, HeadBranch: "dev", Status: "completed", Conclusion: "success", CreatedAt: "2026-12-26T10:00:00Z", HTMLURL: "https://example/101"},
		{ID: 102, Name: "ci", Path: ".github/workflows/ci.yml", WorkflowID: 7, HeadBranch: "w16/agent-observability-mcp", Status: "completed", Conclusion: "failure", CreatedAt: "2026-12-26T11:00:00Z", HTMLURL: "https://example/102"},
		{ID: 103, Name: "docs", Path: ".github/workflows/docs.yml", WorkflowID: 8, HeadBranch: "dev", Status: "completed", Conclusion: "success", CreatedAt: "2026-12-26T12:00:00Z", HTMLURL: "https://example/103"},
		{ID: 104, Name: "nightly", Path: ".github/workflows/nightly.yml", WorkflowID: 9, HeadBranch: "dev", Status: "in_progress", CreatedAt: "2026-12-26T13:00:00Z", HTMLURL: "https://example/104"},
	}
}

func TestFilterRunsWorkflowAndBranch(t *testing.T) {
	runs := testRuns()
	got, total := filterRuns(runs, RunFilter{Workflow: "ci.yml"}, 10)
	if total != 2 || len(got) != 2 || got[0].ID != 102 || got[1].ID != 101 {
		t.Fatalf("workflow path filter: total=%d got=%+v", total, got)
	}
	got, _ = filterRuns(runs, RunFilter{Workflow: "CI"}, 10)
	if len(got) != 2 {
		t.Fatalf("workflow name case-insensitive filter got %d", len(got))
	}
	got, _ = filterRuns(runs, RunFilter{Workflow: "7"}, 10)
	if len(got) != 2 {
		t.Fatalf("workflow id filter got %d", len(got))
	}
	got, _ = filterRuns(runs, RunFilter{Branch: "dev", Workflow: "docs"}, 10)
	if len(got) != 1 || got[0].ID != 103 {
		t.Fatalf("branch+workflow filter got %+v", got)
	}
	got, _ = filterRuns(runs, RunFilter{Workflow: "ci", Branch: "w16/agent-observability-mcp"}, 10)
	if len(got) != 1 || got[0].ID != 102 {
		t.Fatalf("branch filter got %+v", got)
	}
	got, _ = filterRuns(runs, RunFilter{RunID: 101, Branch: "dev"}, 1)
	if len(got) != 1 || got[0].ID != 101 {
		t.Fatalf("runId filter got %+v", got)
	}
	got, total = filterRuns(runs, RunFilter{Workflow: "ci"}, 1)
	if total != 2 || len(got) != 1 || got[0].ID != 102 {
		t.Fatalf("limit should keep newest: total=%d got=%+v", total, got)
	}
}

func TestSummarizeRunAndJobs(t *testing.T) {
	run := GHRun{
		ID: 5, Name: "ci", DisplayTitle: "title", Path: ".github/workflows/ci.yml",
		Event: "pull_request", Status: "completed", Conclusion: "failure",
		HeadBranch: "dev", HeadSHA: "abc", RunStartedAt: "2026-12-26T10:00:05Z",
		CreatedAt: "2026-12-26T10:00:00Z", UpdatedAt: "2026-12-26T10:02:05Z",
		HTMLURL:      "https://example/run/5",
		PullRequests: []GHPullRequest{{Number: 42, HTMLURL: "https://example/pr/42"}},
	}
	jobs := []GHJob{
		{
			ID: 11, Name: "build", Status: "completed", Conclusion: "failure",
			StartedAt: "2026-12-26T10:00:10Z", CompletedAt: "2026-12-26T10:01:10Z",
			HTMLURL: "https://example/job/11",
			Steps: []GHStep{
				{Name: "restore", Conclusion: "success"},
				{Name: "compile", Conclusion: "failure"},
				{Name: "test", Conclusion: "skipped"},
			},
		},
		{ID: 12, Name: "docs", Status: "completed", Conclusion: "success"},
	}
	sum := summarizeRun(run, jobs, true, time.Now().UTC())
	if sum.DurationSeconds != 120 {
		t.Fatalf("expected duration 120, got %d", sum.DurationSeconds)
	}
	if sum.QueueSeconds != 5 {
		t.Fatalf("expected queue 5, got %d", sum.QueueSeconds)
	}
	if sum.PR == nil || sum.PR.Number != 42 {
		t.Fatalf("PR missing: %+v", sum.PR)
	}
	if len(sum.Jobs) != 2 || len(sum.Jobs[0].FailedSteps) != 1 || sum.Jobs[0].FailedSteps[0] != "compile" {
		t.Fatalf("unexpected jobs: %+v", sum.Jobs)
	}
	if sum.Jobs[0].DurationSeconds != 60 {
		t.Fatalf("expected job duration 60, got %d", sum.Jobs[0].DurationSeconds)
	}
	trimmed := summarizeRun(run, jobs, false, time.Now().UTC())
	if len(trimmed.Jobs) != 0 {
		t.Fatalf("includeJobs=false should omit jobs")
	}
}

func TestExtractLogExcerptFiltersAndRedacts(t *testing.T) {
	logText := strings.Join([]string{
		"2026-12-26T13:00:00.1234567Z \x1b[32mStarting restore\x1b[0m",
		"2026-12-26T13:00:01.0000000Z 0 Error(s)",
		"2026-12-26T13:00:02.0000000Z ##[error]Process completed with exit code 1.",
		"2026-12-26T13:00:02.0000000Z /src/App.cs(10,2): error CS1002: ; expected",
		"2026-12-26T13:00:02.0000000Z ghp_abcdefghijklmnopqrstuvwxyz123456",
		"2026-12-26T13:00:02.0000000Z failed SomeTest [12 ms]",
		"2026-12-26T13:00:02.0000000Z token=supersecretvalue",
		"2026-12-26T13:00:03.0000000Z warning NETSDK1234: harmless warning",
		"2026-12-26T13:00:04.0000000Z ##[error]Process completed with exit code 1.",
	}, "\n")
	ex := extractLogExcerpt([]byte(logText), 20, 2000)
	if ex.Source != "errors" {
		t.Fatalf("expected errors excerpt, got %q", ex.Source)
	}
	if !strings.Contains(ex.Excerpt, "error CS1002") || !strings.Contains(ex.Excerpt, "##[error]Process completed") {
		t.Fatalf("missing expected error lines: %q", ex.Excerpt)
	}
	if !strings.Contains(ex.Excerpt, "failed SomeTest") {
		t.Fatalf("missing failed test line: %q", ex.Excerpt)
	}
	if strings.Contains(ex.Excerpt, "ghp_") || strings.Contains(ex.Excerpt, "supersecretvalue") {
		t.Fatalf("secrets not redacted: %q", ex.Excerpt)
	}
	if strings.Contains(ex.Excerpt, "0 Error(s)") || strings.Contains(ex.Excerpt, "harmless warning") {
		t.Fatalf("noise lines leaked: %q", ex.Excerpt)
	}
	if strings.Count(ex.Excerpt, "##[error]Process completed") != 1 {
		t.Fatalf("duplicate lines should be deduped: %q", ex.Excerpt)
	}
	if strings.Contains(ex.Excerpt, "\x1b") || strings.Contains(ex.Excerpt, "2026-12-26T13:") {
		t.Fatalf("ANSI or timestamps leaked: %q", ex.Excerpt)
	}
}

func TestExtractLogExcerptCapsAndFallback(t *testing.T) {
	var lines []string
	for i := 0; i < 100; i++ {
		lines = append(lines, "error CS0001: line "+strconv.Itoa(i)+" "+strings.Repeat("x", 50))
	}
	ex := extractLogExcerpt([]byte(strings.Join(lines, "\n")), 5, 300)
	if !ex.Truncated {
		t.Fatalf("expected truncated excerpt")
	}
	if len(strings.Split(ex.Excerpt, "\n")) > 5 {
		t.Fatalf("more than 5 lines: %d", len(strings.Split(ex.Excerpt, "\n")))
	}
	if len(ex.Excerpt) > 300 {
		t.Fatalf("excerpt over char cap: %d", len(ex.Excerpt))
	}
	if ex.LinesMatched != 100 {
		t.Fatalf("expected 100 matched lines, got %d", ex.LinesMatched)
	}

	tail := extractLogExcerpt([]byte("step one\ntwo\nthree\n"), 10, 500)
	if tail.Source != "tail" || !strings.Contains(tail.Excerpt, "three") {
		t.Fatalf("expected tail fallback, got %+v", tail)
	}
}

func TestRedactSecrets(t *testing.T) {
	in := "ghp_abcdefghijklmnopqrstuvwxyz0123456789 token=abc123 Bearer abcdefghijklmnopqrstuvwxyz"
	out := redactSecrets(in)
	for _, leak := range []string{"ghp_", "abc123", "abcdefghijklmnopqrstuvwxyz"} {
		if strings.Contains(out, leak) {
			t.Fatalf("secret %q leaked in %q", leak, out)
		}
	}
}

func TestFailureFindingsWithFakeGH(t *testing.T) {
	if _, err := exec.LookPath("sh"); err != nil {
		t.Skip("sh not available")
	}
	dir := t.TempDir()
	runJSON := `{"id":123,"name":"ci","display_title":"t","path":".github/workflows/ci.yml","status":"completed","conclusion":"failure","head_branch":"dev","head_sha":"abc","created_at":"2026-12-26T10:00:00Z","run_started_at":"2026-12-26T10:00:00Z","updated_at":"2026-12-26T10:01:00Z","html_url":"https://example/run/123"}`
	jobsJSON := `{"total_count":2,"jobs":[{"id":456,"run_id":123,"name":"build","status":"completed","conclusion":"failure","started_at":"2026-12-26T10:00:05Z","completed_at":"2026-12-26T10:00:55Z","html_url":"https://example/job/456","steps":[{"name":"compile","conclusion":"failure"}]},{"id":457,"run_id":123,"name":"docs","status":"completed","conclusion":"success","steps":[]}]}`
	logText := "2026-12-26T10:00:50.0000000Z ##[error]error CS1002: ; expected\n2026-12-26T10:00:51.0000000Z token=supersecret\n2026-12-26T10:00:52.0000000Z ##[error]Process completed with exit code 1.\n"
	if err := os.WriteFile(filepath.Join(dir, "run.json"), []byte(runJSON), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(dir, "jobs.json"), []byte(jobsJSON), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(dir, "logs.txt"), []byte(logText), 0o644); err != nil {
		t.Fatal(err)
	}
	script := `#!/bin/sh
case "$*" in
  *"actions/runs/123/jobs"*) cat "` + dir + `/jobs.json" ;;
  *"actions/jobs/456/logs"*) cat "` + dir + `/logs.txt" ;;
  *"actions/runs/123"*) cat "` + dir + `/run.json" ;;
  *) echo "unexpected gh args: $*" >&2; exit 1 ;;
esac
`
	ghPath := filepath.Join(dir, "gh")
	if err := os.WriteFile(ghPath, []byte(script), 0o755); err != nil {
		t.Fatal(err)
	}
	t.Setenv("PATH", dir+string(os.PathListSeparator)+os.Getenv("PATH"))
	res, err := failureFindings(context.Background(), "owner/repo", RunFilter{RunID: 123}, 5, 20, 2000)
	if err != nil {
		t.Fatalf("failureFindings: %v", err)
	}
	if res.FailedJobs != 1 || len(res.Findings) != 1 {
		t.Fatalf("expected one failed job finding, got %+v", res)
	}
	f := res.Findings[0]
	if f.JobID != 456 || f.JobURL != "https://example/job/456" {
		t.Fatalf("unexpected job finding: %+v", f)
	}
	if !strings.Contains(f.Excerpt, "error CS1002") || strings.Contains(f.Excerpt, "supersecret") {
		t.Fatalf("unexpected excerpt: %q", f.Excerpt)
	}
	if len(f.FailedSteps) != 1 || f.FailedSteps[0] != "compile" {
		t.Fatalf("missing failed steps: %+v", f.FailedSteps)
	}
	if res.Run.RunURL != "https://example/run/123" || res.Run.DurationSeconds != 60 {
		t.Fatalf("unexpected run summary: %+v", res.Run)
	}
}

func TestCIRunStatusWithFakeGH(t *testing.T) {
	if _, err := exec.LookPath("sh"); err != nil {
		t.Skip("sh not available")
	}
	dir := t.TempDir()
	runsJSON := `{"total_count":2,"workflow_runs":[` +
		`{"id":201,"name":"docs","path":".github/workflows/docs.yml","head_branch":"dev","status":"completed","conclusion":"success","created_at":"2026-12-26T10:00:00Z","run_started_at":"2026-12-26T10:00:00Z","updated_at":"2026-12-26T10:01:00Z","html_url":"https://example/201"},` +
		`{"id":200,"name":"docs","path":".github/workflows/docs.yml","head_branch":"w16/x","status":"completed","conclusion":"failure","created_at":"2026-12-26T09:00:00Z","html_url":"https://example/200"}]}`
	jobsJSON := `{"total_count":1,"jobs":[{"id":1,"name":"tree","status":"completed","conclusion":"success","started_at":"2026-12-26T10:00:05Z","completed_at":"2026-12-26T10:00:35Z","html_url":"https://example/job/1"}]}`
	if err := os.WriteFile(filepath.Join(dir, "runs.json"), []byte(runsJSON), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(dir, "jobs.json"), []byte(jobsJSON), 0o644); err != nil {
		t.Fatal(err)
	}
	script := `#!/bin/sh
case "$*" in
  *"actions/runs/201/jobs"*) cat "` + dir + `/jobs.json" ;;
  *"actions/runs?"*) cat "` + dir + `/runs.json" ;;
  *) echo "unexpected gh args: $*" >&2; exit 1 ;;
esac
`
	if err := os.WriteFile(filepath.Join(dir, "gh"), []byte(script), 0o755); err != nil {
		t.Fatal(err)
	}
	t.Setenv("PATH", dir+string(os.PathListSeparator)+os.Getenv("PATH"))
	res, err := ciRunStatus(context.Background(), "owner/repo", RunFilter{Workflow: "docs", Branch: "dev"}, 5, true)
	if err != nil {
		t.Fatalf("ciRunStatus: %v", err)
	}
	if res.Count != 1 || res.Runs[0].ID != 201 || len(res.Runs[0].Jobs) != 1 {
		data, _ := json.Marshal(res)
		t.Fatalf("unexpected status result: %s", data)
	}
	if res.Runs[0].Jobs[0].DurationSeconds != 30 {
		t.Fatalf("expected job duration 30, got %d", res.Runs[0].Jobs[0].DurationSeconds)
	}
}

func TestConclusionHelpers(t *testing.T) {
	if !conclusionFailed("failure") || !conclusionFailed("TIMED_OUT") || conclusionFailed("success") || conclusionFailed("skipped") {
		t.Fatalf("conclusionFailed mismatch")
	}
	if got := resolveRepo("", ""); got != defaultRepo {
		t.Fatalf("default repo: %q", got)
	}
	t.Setenv("HARBOR_GITHUB_REPO", "env/repo")
	if got := resolveRepo("", ""); got != "env/repo" {
		t.Fatalf("env repo: %q", got)
	}
	if got := resolveRepo("tool/repo", "cli/repo"); got != "tool/repo" {
		t.Fatalf("tool repo precedence: %q", got)
	}
}
