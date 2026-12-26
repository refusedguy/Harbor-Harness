package main

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"os/exec"
	"path"
	"regexp"
	"sort"
	"strconv"
	"strings"
	"sync"
	"time"
)

const (
	defaultRepo        = "refusedguy/Harbor-Harness"
	defaultCIRunLimit  = 5
	maxCIRunLimit      = 50
	defaultFailureJobs = 3
	maxFailureJobs     = 20
	defaultMaxLines    = 30
	maxMaxLines        = 300
	defaultMaxChars    = 2000
	maxMaxChars        = 20000
	maxCIRunJobs       = 15
	ghAPITimeout       = 30 * time.Second
	ghLogsAPITimeout   = 45 * time.Second
	ghRunsPerPage      = 100
)

type GHRun struct {
	ID           int64           `json:"id"`
	Name         string          `json:"name"`
	DisplayTitle string          `json:"display_title"`
	Path         string          `json:"path"`
	WorkflowID   int64           `json:"workflow_id"`
	RunAttempt   int             `json:"run_attempt"`
	Event        string          `json:"event"`
	Status       string          `json:"status"`
	Conclusion   string          `json:"conclusion"`
	HeadBranch   string          `json:"head_branch"`
	HeadSHA      string          `json:"head_sha"`
	RunStartedAt string          `json:"run_started_at"`
	CreatedAt    string          `json:"created_at"`
	UpdatedAt    string          `json:"updated_at"`
	HTMLURL      string          `json:"html_url"`
	PullRequests []GHPullRequest `json:"pull_requests"`
}

type GHPullRequest struct {
	Number  int    `json:"number"`
	HTMLURL string `json:"html_url"`
	Head    struct {
		SHA string `json:"sha"`
		Ref string `json:"ref"`
	} `json:"head"`
	Base struct {
		Ref string `json:"ref"`
	} `json:"base"`
}

type ghRunsResponse struct {
	TotalCount   int     `json:"total_count"`
	WorkflowRuns []GHRun `json:"workflow_runs"`
}

type ghJobsResponse struct {
	TotalCount int     `json:"total_count"`
	Jobs       []GHJob `json:"jobs"`
}

type GHJob struct {
	ID          int64    `json:"id"`
	RunID       int64    `json:"run_id"`
	Name        string   `json:"name"`
	Status      string   `json:"status"`
	Conclusion  string   `json:"conclusion"`
	StartedAt   string   `json:"started_at"`
	CompletedAt string   `json:"completed_at"`
	HTMLURL     string   `json:"html_url"`
	Steps       []GHStep `json:"steps"`
}

type GHStep struct {
	Name       string `json:"name"`
	Status     string `json:"status"`
	Conclusion string `json:"conclusion"`
	Number     int    `json:"number"`
}

type RunFilter struct {
	Workflow string `json:"workflow,omitempty"`
	Branch   string `json:"branch,omitempty"`
	RunID    int64  `json:"runId,omitempty"`
}

type PRSummary struct {
	Number int    `json:"number"`
	URL    string `json:"url,omitempty"`
}

type JobSummary struct {
	ID              int64    `json:"id"`
	Name            string   `json:"name"`
	Status          string   `json:"status,omitempty"`
	Conclusion      string   `json:"conclusion,omitempty"`
	DurationSeconds int64    `json:"durationSeconds"`
	FailedSteps     []string `json:"failedSteps,omitempty"`
	URL             string   `json:"jobUrl,omitempty"`
}

type RunSummary struct {
	ID              int64        `json:"id"`
	Name            string       `json:"name"`
	Title           string       `json:"title,omitempty"`
	Path            string       `json:"path,omitempty"`
	WorkflowID      int64        `json:"workflowId,omitempty"`
	Attempt         int          `json:"attempt,omitempty"`
	Event           string       `json:"event,omitempty"`
	Status          string       `json:"status"`
	Conclusion      string       `json:"conclusion,omitempty"`
	Branch          string       `json:"branch,omitempty"`
	HeadSHA         string       `json:"headSha,omitempty"`
	PR              *PRSummary   `json:"pr,omitempty"`
	RunURL          string       `json:"runUrl,omitempty"`
	CreatedAt       string       `json:"createdAt,omitempty"`
	StartedAt       string       `json:"startedAt,omitempty"`
	UpdatedAt       string       `json:"updatedAt,omitempty"`
	DurationSeconds int64        `json:"durationSeconds"`
	QueueSeconds    int64        `json:"queueSeconds"`
	Jobs            []JobSummary `json:"jobs,omitempty"`
	TotalJobs       int          `json:"totalJobs,omitempty"`
	JobsTruncated   bool         `json:"jobsTruncated,omitempty"`
	JobsError       string       `json:"jobsError,omitempty"`
}

type CIRunStatusResult struct {
	Repo   string       `json:"repo"`
	Filter RunFilter    `json:"filter"`
	Limit  int          `json:"limit"`
	Count  int          `json:"count"`
	Runs   []RunSummary `json:"runs"`
	Notes  []string     `json:"notes,omitempty"`
}

type JobFinding struct {
	JobID         int64    `json:"jobId"`
	Name          string   `json:"name"`
	Conclusion    string   `json:"conclusion,omitempty"`
	FailedSteps   []string `json:"failedSteps,omitempty"`
	JobURL        string   `json:"jobUrl,omitempty"`
	ExcerptSource string   `json:"excerptSource"`
	LinesMatched  int      `json:"linesMatched"`
	Truncated     bool     `json:"truncated"`
	Excerpt       string   `json:"excerpt"`
	Error         string   `json:"error,omitempty"`
}

type FailureFindingsResult struct {
	Repo       string       `json:"repo"`
	Run        RunSummary   `json:"run"`
	FailedJobs int          `json:"failedJobs"`
	Findings   []JobFinding `json:"findings"`
	Notes      []string     `json:"notes,omitempty"`
}

type CIFailureOptions struct {
	Repo     string
	Filter   RunFilter
	MaxJobs  int
	MaxLines int
	MaxChars int
}

func resolveRepo(toolRepo, cliRepo string) string {
	for _, candidate := range []string{toolRepo, cliRepo, os.Getenv("HARBOR_GITHUB_REPO")} {
		if s := strings.TrimSpace(candidate); s != "" {
			return s
		}
	}
	return defaultRepo
}

func ghAPI(ctx context.Context, repo, endpoint string, timeout time.Duration) ([]byte, error) {
	if _, err := exec.LookPath("gh"); err != nil {
		return nil, errors.New("gh CLI not found on PATH (install GitHub CLI and run `gh auth login`)")
	}
	ctx, cancel := context.WithTimeout(ctx, timeout)
	defer cancel()
	args := []string{"api"}
	if strings.Contains(endpoint, "/logs") {
		args = append(args, "--allow-escape-sequences")
	}
	args = append(args, endpoint)
	cmd := exec.CommandContext(ctx, "gh", args...)
	cmd.Env = append(os.Environ(), "GH_PROMPT_DISABLED=1", "NO_COLOR=1")
	var stdout, stderr bytes.Buffer
	cmd.Stdout = &stdout
	cmd.Stderr = &stderr
	if err := cmd.Run(); err != nil {
		msg := strings.TrimSpace(stderr.String())
		if msg == "" {
			msg = err.Error()
		}
		if strings.Contains(strings.ToLower(msg), "auth") || strings.Contains(strings.ToLower(msg), "login") {
			msg += " (run `gh auth login` or set GH_TOKEN with repo read access)"
		}
		return nil, fmt.Errorf("gh api %s failed: %s", endpoint, truncateText(msg, 800))
	}
	return stdout.Bytes(), nil
}

func ghGetJSON(ctx context.Context, repo, endpoint string, out any) error {
	data, err := ghAPI(ctx, repo, endpoint, ghAPITimeout)
	if err != nil {
		return err
	}
	if err := json.Unmarshal(data, out); err != nil {
		return fmt.Errorf("decode gh api %s: %w", endpoint, err)
	}
	return nil
}

func ghGetRun(ctx context.Context, repo string, runID int64) (GHRun, error) {
	var run GHRun
	endpoint := fmt.Sprintf("repos/%s/actions/runs/%d", repo, runID)
	if err := ghGetJSON(ctx, repo, endpoint, &run); err != nil {
		return GHRun{}, err
	}
	return run, nil
}

func ghListRuns(ctx context.Context, repo string, perPage int) ([]GHRun, error) {
	if perPage <= 0 || perPage > 100 {
		perPage = ghRunsPerPage
	}
	var resp ghRunsResponse
	endpoint := fmt.Sprintf("repos/%s/actions/runs?per_page=%d", repo, perPage)
	if err := ghGetJSON(ctx, repo, endpoint, &resp); err != nil {
		return nil, err
	}
	return resp.WorkflowRuns, nil
}

func ghListJobs(ctx context.Context, repo string, runID int64) ([]GHJob, error) {
	var resp ghJobsResponse
	endpoint := fmt.Sprintf("repos/%s/actions/runs/%d/jobs?per_page=100", repo, runID)
	if err := ghGetJSON(ctx, repo, endpoint, &resp); err != nil {
		return nil, err
	}
	return resp.Jobs, nil
}

func ghJobLog(ctx context.Context, repo string, jobID int64) ([]byte, error) {
	endpoint := fmt.Sprintf("repos/%s/actions/jobs/%d/logs", repo, jobID)
	return ghAPI(ctx, repo, endpoint, ghLogsAPITimeout)
}

func matchesWorkflow(run GHRun, workflow string) bool {
	w := strings.TrimSpace(workflow)
	if w == "" {
		return true
	}
	lw := strings.ToLower(w)
	if strconv.FormatInt(run.WorkflowID, 10) == w {
		return true
	}
	base := path.Base(strings.ReplaceAll(run.Path, "\\", "/"))
	noExt := strings.TrimSuffix(strings.TrimSuffix(base, ".yml"), ".yaml")
	candidates := []string{run.Name, run.Path, base, noExt}
	for _, c := range candidates {
		if c != "" && strings.ToLower(c) == lw {
			return true
		}
	}
	return false
}

func matchesRunFilter(run GHRun, filter RunFilter) bool {
	if filter.RunID > 0 && run.ID != filter.RunID {
		return false
	}
	if !matchesWorkflow(run, filter.Workflow) {
		return false
	}
	if b := strings.TrimSpace(filter.Branch); b != "" && !strings.EqualFold(strings.TrimSpace(run.HeadBranch), b) {
		return false
	}
	return true
}

func filterRuns(runs []GHRun, filter RunFilter, limit int) ([]GHRun, int) {
	if limit <= 0 {
		limit = defaultCIRunLimit
	}
	if limit > maxCIRunLimit {
		limit = maxCIRunLimit
	}
	matched := make([]GHRun, 0, len(runs))
	for _, r := range runs {
		if matchesRunFilter(r, filter) {
			matched = append(matched, r)
		}
	}
	sort.Slice(matched, func(i, j int) bool {
		if matched[i].CreatedAt != matched[j].CreatedAt {
			t1, e1 := parseGHTime(matched[i].CreatedAt)
			t2, e2 := parseGHTime(matched[j].CreatedAt)
			if e1 == nil && e2 == nil && !t1.Equal(t2) {
				return t1.After(t2)
			}
			return matched[i].CreatedAt > matched[j].CreatedAt
		}
		return matched[i].ID > matched[j].ID
	})
	total := len(matched)
	if filter.RunID > 0 {
		return matched, total
	}
	if len(matched) > limit {
		matched = matched[:limit]
	}
	return matched, total
}

func parseGHTime(s string) (time.Time, error) {
	s = strings.TrimSpace(s)
	if s == "" {
		return time.Time{}, errors.New("empty time")
	}
	if t, err := time.Parse(time.RFC3339Nano, s); err == nil {
		return t, nil
	}
	if t, err := time.Parse(time.RFC3339, s); err == nil {
		return t, nil
	}
	return time.Time{}, fmt.Errorf("invalid time %q", s)
}

func secondsBetween(start, end string) int64 {
	st, err1 := parseGHTime(start)
	et, err2 := parseGHTime(end)
	if err1 != nil || err2 != nil {
		return 0
	}
	d := et.Sub(st)
	if d < 0 {
		return 0
	}
	return int64(d.Seconds())
}

func conclusionFailed(c string) bool {
	switch strings.ToLower(strings.TrimSpace(c)) {
	case "failure", "timed_out", "startup_failure", "action_required":
		return true
	}
	return false
}

func failedStepNames(job GHJob) []string {
	out := make([]string, 0)
	for _, step := range job.Steps {
		c := strings.ToLower(strings.TrimSpace(step.Conclusion))
		if c == "failure" || c == "timed_out" || c == "startup_failure" || c == "action_required" {
			if step.Name != "" {
				out = append(out, step.Name)
			}
		}
	}
	return out
}

func summarizeJob(job GHJob) JobSummary {
	start := job.StartedAt
	if start == "" {
		start = job.CompletedAt
	}
	return JobSummary{
		ID:              job.ID,
		Name:            job.Name,
		Status:          job.Status,
		Conclusion:      job.Conclusion,
		DurationSeconds: secondsBetween(start, job.CompletedAt),
		FailedSteps:     failedStepNames(job),
		URL:             job.HTMLURL,
	}
}

func summarizeRun(run GHRun, jobs []GHJob, includeJobs bool, now time.Time) RunSummary {
	start := run.RunStartedAt
	if start == "" {
		start = run.CreatedAt
	}
	end := run.UpdatedAt
	if end == "" || (run.Status != "completed" && run.Status != "" && now.After(mustParseGHTime(end))) {
		if run.Status != "completed" {
			end = now.UTC().Format(time.RFC3339)
		}
	}
	summary := RunSummary{
		ID:              run.ID,
		Name:            run.Name,
		Title:           run.DisplayTitle,
		Path:            run.Path,
		WorkflowID:      run.WorkflowID,
		Attempt:         run.RunAttempt,
		Event:           run.Event,
		Status:          run.Status,
		Conclusion:      run.Conclusion,
		Branch:          run.HeadBranch,
		HeadSHA:         run.HeadSHA,
		RunURL:          run.HTMLURL,
		CreatedAt:       run.CreatedAt,
		StartedAt:       run.RunStartedAt,
		UpdatedAt:       run.UpdatedAt,
		DurationSeconds: secondsBetween(start, end),
		QueueSeconds:    secondsBetween(run.CreatedAt, run.RunStartedAt),
	}
	if len(run.PullRequests) > 0 {
		pr := run.PullRequests[0]
		summary.PR = &PRSummary{Number: pr.Number, URL: pr.HTMLURL}
	}
	if includeJobs && jobs != nil {
		summary.TotalJobs = len(jobs)
		shown := jobs
		if len(shown) > maxCIRunJobs {
			shown = shown[:maxCIRunJobs]
			summary.JobsTruncated = true
		}
		summary.Jobs = make([]JobSummary, 0, len(shown))
		for _, j := range shown {
			summary.Jobs = append(summary.Jobs, summarizeJob(j))
		}
		sort.Slice(summary.Jobs, func(i, j int) bool {
			if summary.Jobs[i].ID != summary.Jobs[j].ID {
				return summary.Jobs[i].ID < summary.Jobs[j].ID
			}
			return summary.Jobs[i].Name < summary.Jobs[j].Name
		})
	}
	return summary
}

func mustParseGHTime(s string) time.Time {
	t, err := parseGHTime(s)
	if err != nil {
		return time.Time{}
	}
	return t
}

func ciRunStatus(ctx context.Context, repo string, filter RunFilter, limit int, includeJobs bool) (CIRunStatusResult, error) {
	if repo == "" {
		repo = defaultRepo
	}
	if limit <= 0 {
		limit = defaultCIRunLimit
	}
	if limit > maxCIRunLimit {
		limit = maxCIRunLimit
	}
	result := CIRunStatusResult{Repo: repo, Filter: filter, Limit: limit, Runs: []RunSummary{}}
	var runs []GHRun
	if filter.RunID > 0 {
		run, err := ghGetRun(ctx, repo, filter.RunID)
		if err != nil {
			return result, err
		}
		runs = []GHRun{run}
	} else {
		listed, err := ghListRuns(ctx, repo, ghRunsPerPage)
		if err != nil {
			return result, err
		}
		filtered, total := filterRuns(listed, filter, limit)
		if len(filtered) == 0 {
			result.Notes = append(result.Notes, fmt.Sprintf("no runs matched in the last %d runs; broaden workflow/branch filters", len(listed)))
			result.Count = 0
			return result, nil
		}
		if total > len(filtered) {
			result.Notes = append(result.Notes, fmt.Sprintf("%d runs matched; showing %d", total, len(filtered)))
		}
		runs = filtered
	}
	now := time.Now().UTC()
	summaries := make([]RunSummary, len(runs))
	var wg sync.WaitGroup
	sem := make(chan struct{}, 4)
	for i, run := range runs {
		if filter.RunID > 0 && !matchesRunFilter(run, filter) {
			// Run id fetch wins; other filters only describe the query.
		}
		wg.Add(1)
		go func(i int, run GHRun) {
			defer wg.Done()
			sem <- struct{}{}
			defer func() { <-sem }()
			var jobs []GHJob
			var jobsErr error
			if includeJobs {
				jobs, jobsErr = ghListJobs(ctx, repo, run.ID)
			}
			sum := summarizeRun(run, jobs, includeJobs, now)
			if jobsErr != nil {
				sum.JobsError = truncateText(jobsErr.Error(), 400)
			}
			summaries[i] = sum
		}(i, run)
	}
	wg.Wait()
	result.Runs = summaries
	result.Count = len(summaries)
	return result, nil
}

var (
	ansiRE       = regexp.MustCompile(`\x1b\[[0-9;?]*[ -/]*[@-~]`)
	ctrlRE       = regexp.MustCompile(`[\x00-\x08\x0b\x0c\x0e-\x1f\x7f]`)
	logTimeRE    = regexp.MustCompile(`^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?Z\s?`)
	ghTokenRE    = regexp.MustCompile(`\b(?:gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|AKIA[0-9A-Z]{16}|sk-[A-Za-z0-9_-]{16,}|xox[baprs]-[A-Za-z0-9-]{10,})\b`)
	secretKVRE   = regexp.MustCompile(`(?i)\b((?:token|secret|password|passwd|api[_-]?key|authorization)\s*[:=]\s*)(["']?)[^\s"',;]+`)
	bearerRE     = regexp.MustCompile(`(?i)\b(bearer\s+)[A-Za-z0-9._~+/=-]{16,}`)
	strongLineRE = regexp.MustCompile(`(?i)(##\[error\]|:\s+error\b|\berror\s+[a-z]{2,}\d+\b|\berror:\s|process completed with exit code|^\s*fail(?:ed|:)\b|\[fail\]|\bassert\.|^\s*expected:|^\s*actual:|\bfatal:|\bpanic:|\bunhandled exception\b|segmentation fault|core dumped)`)
	weakLineRE   = regexp.MustCompile(`(?i)(\berror\b|\bfailed\b|\bfailure\b|\bexception\b|\bassert(?:ion)?\b)`)
	noiseLineRE  = regexp.MustCompile(`(?i)(^\s*##\[(?:group|endgroup|command|debug|warning)\]|^\s*warning\s+[a-z]+\d+|0\s+error\(s\)|0\s+errors?\b|build succeeded|^\s*error\(s\)\s*$|^\s*$)`)
	logCommandRE = regexp.MustCompile(`(?i)^##\[(?:group|endgroup|command|debug|warning)\]`)
)

func sanitizeLogLine(line string) string {
	s := strings.TrimRight(line, "\r\n")
	s = ansiRE.ReplaceAllString(s, "")
	s = logTimeRE.ReplaceAllString(s, "")
	s = ctrlRE.ReplaceAllString(s, "")
	s = strings.TrimSpace(s)
	s = redactSecrets(s)
	return s
}

func redactSecrets(s string) string {
	s = ghTokenRE.ReplaceAllString(s, "***")
	s = bearerRE.ReplaceAllString(s, "${1}***")
	s = secretKVRE.ReplaceAllString(s, "${1}***")
	return s
}

func isNoiseLine(line string) bool {
	if noiseLineRE.MatchString(line) {
		return true
	}
	if logCommandRE.MatchString(line) && !strings.HasPrefix(strings.ToLower(line), "##[error]") {
		return true
	}
	if strings.HasPrefix(strings.ToLower(line), "##[error]") {
		return false
	}
	return false
}

type logExcerpt struct {
	Source       string
	Excerpt      string
	LinesMatched int
	Truncated    bool
}

func extractLogExcerpt(logBytes []byte, maxLines, maxChars int) logExcerpt {
	if maxLines <= 0 {
		maxLines = defaultMaxLines
	}
	if maxLines > maxMaxLines {
		maxLines = maxMaxLines
	}
	if maxChars <= 0 {
		maxChars = defaultMaxChars
	}
	if maxChars > maxMaxChars {
		maxChars = maxMaxChars
	}
	rawLines := strings.Split(strings.ReplaceAll(string(logBytes), "\r\n", "\n"), "\n")
	cleaned := make([]string, 0, len(rawLines))
	for _, raw := range rawLines {
		line := sanitizeLogLine(raw)
		if line == "" {
			continue
		}
		cleaned = append(cleaned, line)
	}
	strong := make([]string, 0)
	weak := make([]string, 0)
	seenStrong := map[string]bool{}
	seenWeak := map[string]bool{}
	strongCount := 0
	weakCount := 0
	for _, line := range cleaned {
		if isNoiseLine(line) {
			continue
		}
		if strongLineRE.MatchString(line) {
			strongCount++
			if !seenStrong[line] {
				seenStrong[line] = true
				strong = append(strong, line)
			}
			continue
		}
		if weakLineRE.MatchString(line) {
			weakCount++
			if !seenWeak[line] {
				seenWeak[line] = true
				weak = append(weak, line)
			}
		}
	}
	matched := strong
	matchedCount := strongCount
	if len(strong) == 0 && len(weak) > 0 {
		matched = weak
		matchedCount = weakCount
	}
	if len(matched) > 0 {
		lineCount, text, truncated := capExcerptLines(matched, maxLines, maxChars)
		truncated = truncated || lineCount < len(matched)
		return logExcerpt{Source: "errors", Excerpt: text, LinesMatched: matchedCount, Truncated: truncated}
	}
	tailLimit := 15
	if maxLines < tailLimit {
		tailLimit = maxLines
	}
	start := len(cleaned) - tailLimit
	if start < 0 {
		start = 0
	}
	tail := make([]string, 0, len(cleaned)-start)
	for _, line := range cleaned[start:] {
		if strings.HasPrefix(strings.ToLower(line), "##[") {
			continue
		}
		tail = append(tail, line)
	}
	lineCount, text, truncated := capExcerptLines(tail, maxLines, maxChars)
	return logExcerpt{Source: "tail", Excerpt: text, LinesMatched: 0, Truncated: truncated || lineCount < len(tail)}
}

func capExcerptLines(lines []string, maxLines, maxChars int) (int, string, bool) {
	var b strings.Builder
	used := 0
	count := 0
	truncated := false
	for _, line := range lines {
		if count >= maxLines {
			truncated = true
			break
		}
		remaining := maxChars - used
		if count > 0 {
			remaining--
		}
		if remaining <= 0 {
			truncated = true
			break
		}
		if len(line) > 600 {
			line = truncateASCII(line, 600)
			truncated = true
		}
		if len(line) > remaining {
			line = truncateASCII(line, remaining)
			truncated = true
		}
		if count > 0 {
			b.WriteByte('\n')
			used++
		}
		b.WriteString(line)
		used += len(line)
		count++
	}
	return count, b.String(), truncated
}

func truncateASCII(s string, max int) string {
	if max <= 0 {
		return ""
	}
	if len(s) <= max {
		return s
	}
	if max <= 3 {
		return s[:max]
	}
	return s[:max-3] + "..."
}

func failureFindings(ctx context.Context, repo string, filter RunFilter, maxJobs, maxLines, maxChars int) (FailureFindingsResult, error) {
	if repo == "" {
		repo = defaultRepo
	}
	if maxJobs <= 0 {
		maxJobs = defaultFailureJobs
	}
	if maxJobs > maxFailureJobs {
		maxJobs = maxFailureJobs
	}
	if maxLines <= 0 {
		maxLines = defaultMaxLines
	}
	if maxLines > maxMaxLines {
		maxLines = maxMaxLines
	}
	if maxChars <= 0 {
		maxChars = defaultMaxChars
	}
	if maxChars > maxMaxChars {
		maxChars = maxMaxChars
	}
	var result FailureFindingsResult
	result.Repo = repo
	result.Findings = []JobFinding{}

	var run GHRun
	if filter.RunID > 0 {
		fetched, err := ghGetRun(ctx, repo, filter.RunID)
		if err != nil {
			return result, err
		}
		run = fetched
	} else {
		listed, err := ghListRuns(ctx, repo, ghRunsPerPage)
		if err != nil {
			return result, err
		}
		filtered, _ := filterRuns(listed, filter, ghRunsPerPage)
		found := false
		for _, candidate := range filtered {
			if conclusionFailed(candidate.Conclusion) {
				run = candidate
				found = true
				break
			}
		}
		if !found {
			return result, fmt.Errorf("no failed run found for repo %s (filter workflow=%q branch=%q); pass runId to inspect a specific run", repo, filter.Workflow, filter.Branch)
		}
	}
	jobs, err := ghListJobs(ctx, repo, run.ID)
	if err != nil {
		return result, err
	}
	allSummary := summarizeRun(run, jobs, true, time.Now().UTC())
	result.Run = allSummary
	failedJobs := make([]GHJob, 0)
	for _, job := range jobs {
		if conclusionFailed(job.Conclusion) {
			failedJobs = append(failedJobs, job)
		}
	}
	result.FailedJobs = len(failedJobs)
	if len(failedJobs) == 0 {
		result.Notes = append(result.Notes, fmt.Sprintf("run %d has no failed jobs (conclusion=%q)", run.ID, run.Conclusion))
		return result, nil
	}
	sort.Slice(failedJobs, func(i, j int) bool { return failedJobs[i].ID < failedJobs[j].ID })
	if len(failedJobs) > maxJobs {
		result.Notes = append(result.Notes, fmt.Sprintf("%d failed jobs; inspecting first %d", len(failedJobs), maxJobs))
		failedJobs = failedJobs[:maxJobs]
	}
	for _, job := range failedJobs {
		finding := JobFinding{
			JobID:         job.ID,
			Name:          job.Name,
			Conclusion:    job.Conclusion,
			FailedSteps:   failedStepNames(job),
			JobURL:        job.HTMLURL,
			ExcerptSource: "unavailable",
		}
		logs, logErr := ghJobLog(ctx, repo, job.ID)
		if logErr != nil {
			finding.Error = truncateText(logErr.Error(), 400)
			result.Findings = append(result.Findings, finding)
			continue
		}
		ex := extractLogExcerpt(logs, maxLines, maxChars)
		finding.ExcerptSource = ex.Source
		finding.LinesMatched = ex.LinesMatched
		finding.Truncated = ex.Truncated
		finding.Excerpt = redactSecrets(ex.Excerpt)
		result.Findings = append(result.Findings, finding)
	}
	return result, nil
}
