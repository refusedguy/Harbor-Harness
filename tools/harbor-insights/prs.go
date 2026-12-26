package main

import (
	"context"
	"fmt"
	"regexp"
	"sort"
	"strings"
	"sync"
	"time"
)

const (
	defaultPRLimit  = 10
	maxPRLimit      = 50
	maxPRChecks     = 100
	defaultPRFiles  = 50
	maxPRFiles      = 200
	maxPRPatchRunes = 2000
)

type PRStatusOptions struct {
	IncludeDiff bool
	MaxFiles    int
}

var repoNameRE = regexp.MustCompile(`^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$`)

type PRFilter struct {
	Number        int    `json:"number,omitempty"`
	Branch        string `json:"branch,omitempty"`
	IncludeClosed bool   `json:"includeClosed"`
}

type PRCheck struct {
	Name       string `json:"name"`
	Kind       string `json:"kind"`
	Status     string `json:"status,omitempty"`
	Conclusion string `json:"conclusion,omitempty"`
}

type PRFile struct {
	Path           string `json:"path"`
	PreviousPath   string `json:"previousPath,omitempty"`
	Status         string `json:"status,omitempty"`
	Additions      int    `json:"additions"`
	Deletions      int    `json:"deletions"`
	Changes        int    `json:"changes"`
	Patch          string `json:"patch,omitempty"`
	PatchTruncated bool   `json:"patchTruncated,omitempty"`
}

type PRStatus struct {
	Number           int       `json:"number"`
	Title            string    `json:"title"`
	URL              string    `json:"url,omitempty"`
	Branch           string    `json:"branch,omitempty"`
	BaseBranch       string    `json:"baseBranch,omitempty"`
	HeadSHA          string    `json:"headSha,omitempty"`
	State            string    `json:"state"`
	Draft            bool      `json:"draft"`
	Mergeable        *bool     `json:"mergeable,omitempty"`
	MergeStateStatus string    `json:"mergeStateStatus,omitempty"`
	CreatedAt        string    `json:"createdAt,omitempty"`
	UpdatedAt        string    `json:"updatedAt,omitempty"`
	Additions        int       `json:"additions"`
	Deletions        int       `json:"deletions"`
	ChangedFiles     int       `json:"changedFiles"`
	Checks           []PRCheck `json:"checks"`
	ChecksTruncated  bool      `json:"checksTruncated,omitempty"`
	ChecksError      string    `json:"checksError,omitempty"`
	Files            []PRFile  `json:"files"`
	FilesTruncated   bool      `json:"filesTruncated,omitempty"`
	FilesError       string    `json:"filesError,omitempty"`
}

type PRStatusResult struct {
	Repo        string     `json:"repo"`
	Filter      PRFilter   `json:"filter"`
	Limit       int        `json:"limit"`
	MaxFiles    int        `json:"maxFiles"`
	IncludeDiff bool       `json:"includeDiff,omitempty"`
	Count       int        `json:"count"`
	Matched     int        `json:"matched"`
	Truncated   bool       `json:"truncated"`
	PRs         []PRStatus `json:"prs"`
	Notes       []string   `json:"notes,omitempty"`
	GeneratedAt string     `json:"generatedAt"`
}

type ghPull struct {
	Number         int    `json:"number"`
	Title          string `json:"title"`
	HTMLURL        string `json:"html_url"`
	State          string `json:"state"`
	Draft          bool   `json:"draft"`
	Mergeable      *bool  `json:"mergeable"`
	MergeableState string `json:"mergeable_state"`
	CreatedAt      string `json:"created_at"`
	UpdatedAt      string `json:"updated_at"`
	Additions      int    `json:"additions"`
	Deletions      int    `json:"deletions"`
	ChangedFiles   int    `json:"changed_files"`
	Head           struct {
		Ref string `json:"ref"`
		SHA string `json:"sha"`
	} `json:"head"`
	Base struct {
		Ref string `json:"ref"`
	} `json:"base"`
}

type ghPullFile struct {
	Filename         string `json:"filename"`
	PreviousFilename string `json:"previous_filename"`
	Status           string `json:"status"`
	Additions        int    `json:"additions"`
	Deletions        int    `json:"deletions"`
	Changes          int    `json:"changes"`
	Patch            string `json:"patch"`
}

type ghCheckRunsResponse struct {
	TotalCount int          `json:"total_count"`
	CheckRuns  []ghCheckRun `json:"check_runs"`
}

type ghCheckRun struct {
	Name       string `json:"name"`
	Status     string `json:"status"`
	Conclusion string `json:"conclusion"`
}

type ghCombinedStatus struct {
	State    string          `json:"state"`
	Statuses []ghStatusEntry `json:"statuses"`
}

type ghStatusEntry struct {
	Context string `json:"context"`
	State   string `json:"state"`
}

func validateRepoName(repo string) error {
	if !repoNameRE.MatchString(repo) {
		return fmt.Errorf("invalid repo %q: expected owner/name", repo)
	}
	return nil
}

func ghGetPull(ctx context.Context, repo string, number int) (ghPull, error) {
	var pr ghPull
	endpoint := fmt.Sprintf("repos/%s/pulls/%d", repo, number)
	if err := ghGetJSON(ctx, repo, endpoint, &pr); err != nil {
		return ghPull{}, err
	}
	return pr, nil
}

func ghListCheckRuns(ctx context.Context, repo, sha string) (ghCheckRunsResponse, error) {
	var resp ghCheckRunsResponse
	endpoint := fmt.Sprintf("repos/%s/commits/%s/check-runs?per_page=100", repo, sha)
	if err := ghGetJSON(ctx, repo, endpoint, &resp); err != nil {
		return resp, err
	}
	return resp, nil
}

func ghGetCombinedStatus(ctx context.Context, repo, sha string) (ghCombinedStatus, error) {
	var status ghCombinedStatus
	endpoint := fmt.Sprintf("repos/%s/commits/%s/status", repo, sha)
	if err := ghGetJSON(ctx, repo, endpoint, &status); err != nil {
		return status, err
	}
	return status, nil
}

func filterPullRequests(list []ghPull, filter PRFilter) []ghPull {
	out := make([]ghPull, 0, len(list))
	for _, p := range list {
		if filter.Number > 0 && p.Number != filter.Number {
			continue
		}
		if !filter.IncludeClosed && p.State != "" && !strings.EqualFold(p.State, "open") {
			continue
		}
		if branch := strings.TrimSpace(filter.Branch); branch != "" && !strings.EqualFold(strings.TrimSpace(p.Head.Ref), branch) {
			continue
		}
		out = append(out, p)
	}
	sort.Slice(out, func(i, j int) bool {
		if out[i].UpdatedAt != out[j].UpdatedAt {
			t1, e1 := parseGHTime(out[i].UpdatedAt)
			t2, e2 := parseGHTime(out[j].UpdatedAt)
			if e1 == nil && e2 == nil && !t1.Equal(t2) {
				return t1.After(t2)
			}
			return out[i].UpdatedAt > out[j].UpdatedAt
		}
		return out[i].Number > out[j].Number
	})
	return out
}

func prStatusFromPull(p ghPull) PRStatus {
	return PRStatus{
		Number:           p.Number,
		Title:            truncateRunes(p.Title, 300),
		URL:              p.HTMLURL,
		Branch:           p.Head.Ref,
		BaseBranch:       p.Base.Ref,
		HeadSHA:          p.Head.SHA,
		State:            p.State,
		Draft:            p.Draft,
		Mergeable:        p.Mergeable,
		MergeStateStatus: strings.ToUpper(strings.TrimSpace(p.MergeableState)),
		CreatedAt:        p.CreatedAt,
		UpdatedAt:        p.UpdatedAt,
		Additions:        p.Additions,
		Deletions:        p.Deletions,
		ChangedFiles:     p.ChangedFiles,
		Checks:           []PRCheck{},
		Files:            []PRFile{},
	}
}

func prFileFromGH(f ghPullFile, includeDiff bool) PRFile {
	file := PRFile{
		Path:         f.Filename,
		PreviousPath: f.PreviousFilename,
		Status:       f.Status,
		Additions:    f.Additions,
		Deletions:    f.Deletions,
		Changes:      f.Changes,
	}
	if includeDiff && f.Patch != "" {
		patch := redactNoteContent(f.Patch)
		if runeCount(patch) > maxPRPatchRunes {
			patch = truncateRunes(patch, maxPRPatchRunes)
			file.PatchTruncated = true
		}
		file.Patch = patch
	}
	return file
}

func runeCount(s string) int {
	count := 0
	for range s {
		count++
	}
	return count
}

func ghListPullFiles(ctx context.Context, repo string, number, maxFiles int, includeDiff bool, changedFilesHint int) ([]PRFile, bool, error) {
	files := make([]PRFile, 0)
	truncated := false
	lastPageLen := 0
	for page := 1; len(files) < maxFiles; page++ {
		endpoint := fmt.Sprintf("repos/%s/pulls/%d/files?per_page=100&page=%d", repo, number, page)
		var pageRaw []ghPullFile
		if err := ghGetJSON(ctx, repo, endpoint, &pageRaw); err != nil {
			return files, truncated, err
		}
		lastPageLen = len(pageRaw)
		if lastPageLen == 0 {
			break
		}
		for _, f := range pageRaw {
			if len(files) >= maxFiles {
				truncated = true
				break
			}
			files = append(files, prFileFromGH(f, includeDiff))
		}
		if lastPageLen < 100 {
			break
		}
	}
	if changedFilesHint > 0 {
		if len(files) < changedFilesHint {
			truncated = true
		}
	} else if len(files) >= maxFiles && lastPageLen == 100 {
		truncated = true
	}
	return files, truncated, nil
}

func fetchPRChecks(ctx context.Context, repo, sha string) (checks []PRCheck, truncated bool, errs []string) {
	checks = []PRCheck{}
	if strings.TrimSpace(sha) == "" {
		return checks, false, []string{"head SHA unavailable; checks not queried"}
	}
	if runs, err := ghListCheckRuns(ctx, repo, sha); err != nil {
		errs = append(errs, "check-runs: "+err.Error())
	} else {
		if runs.TotalCount > len(runs.CheckRuns) {
			truncated = true
		}
		for _, run := range runs.CheckRuns {
			checks = append(checks, PRCheck{
				Name:       run.Name,
				Kind:       "check_run",
				Status:     run.Status,
				Conclusion: run.Conclusion,
			})
		}
	}
	if combined, err := ghGetCombinedStatus(ctx, repo, sha); err != nil {
		errs = append(errs, "commit-status: "+err.Error())
	} else {
		for _, entry := range combined.Statuses {
			status := "completed"
			conclusion := strings.ToLower(strings.TrimSpace(entry.State))
			if conclusion == "pending" || conclusion == "expected" {
				status = "in_progress"
				conclusion = ""
			}
			checks = append(checks, PRCheck{
				Name:       entry.Context,
				Kind:       "commit_status",
				Status:     status,
				Conclusion: conclusion,
			})
		}
	}
	if len(checks) > maxPRChecks {
		checks = checks[:maxPRChecks]
		truncated = true
	}
	return checks, truncated, errs
}

func prStatus(ctx context.Context, repo string, filter PRFilter, limit int, optionList ...PRStatusOptions) (PRStatusResult, error) {
	if strings.TrimSpace(repo) == "" {
		repo = defaultRepo
	}
	repo = strings.TrimSpace(repo)
	if err := validateRepoName(repo); err != nil {
		return PRStatusResult{}, err
	}
	if filter.Number < 0 {
		return PRStatusResult{}, fmt.Errorf("number must be positive")
	}
	if limit <= 0 {
		limit = defaultPRLimit
	}
	if limit > maxPRLimit {
		limit = maxPRLimit
	}
	var opts PRStatusOptions
	if len(optionList) > 0 {
		opts = optionList[0]
	}
	if opts.MaxFiles <= 0 {
		opts.MaxFiles = defaultPRFiles
	}
	if opts.MaxFiles > maxPRFiles {
		opts.MaxFiles = maxPRFiles
	}
	filter.Branch = strings.TrimSpace(filter.Branch)
	result := PRStatusResult{
		Repo:        repo,
		Filter:      filter,
		Limit:       limit,
		MaxFiles:    opts.MaxFiles,
		IncludeDiff: opts.IncludeDiff,
		PRs:         []PRStatus{},
		GeneratedAt: time.Now().UTC().Format(time.RFC3339),
	}
	var pulls []ghPull
	if filter.Number > 0 {
		pr, err := ghGetPull(ctx, repo, filter.Number)
		if err != nil {
			return result, err
		}
		pulls = []ghPull{pr}
		result.Matched = 1
	} else {
		state := "open"
		if filter.IncludeClosed {
			state = "all"
		}
		endpoint := fmt.Sprintf("repos/%s/pulls?state=%s&sort=updated&direction=desc&per_page=100", repo, state)
		var listed []ghPull
		if err := ghGetJSON(ctx, repo, endpoint, &listed); err != nil {
			return result, err
		}
		if len(listed) >= 100 {
			result.Notes = append(result.Notes, "GitHub returned 100 pull requests; older PRs need a branch or number filter")
		}
		filtered := filterPullRequests(listed, filter)
		result.Matched = len(filtered)
		if len(filtered) > limit {
			filtered = filtered[:limit]
			result.Truncated = true
		}
		pulls = filtered
	}

	summaries := make([]PRStatus, len(pulls))
	var wg sync.WaitGroup
	var notesMu sync.Mutex
	sem := make(chan struct{}, 4)
	addNote := func(msg string) {
		notesMu.Lock()
		result.Notes = append(result.Notes, msg)
		notesMu.Unlock()
	}
	for i, listed := range pulls {
		wg.Add(1)
		go func(i int, base ghPull) {
			defer wg.Done()
			sem <- struct{}{}
			defer func() { <-sem }()
			if base.MergeableState == "" {
				if detail, err := ghGetPull(ctx, repo, base.Number); err == nil {
					base = detail
				} else {
					addNote(fmt.Sprintf("could not fetch details for PR #%d: %s", base.Number, truncateText(redactSecrets(err.Error()), 300)))
				}
			}
			item := prStatusFromPull(base)
			checks, truncated, checkErrs := fetchPRChecks(ctx, repo, item.HeadSHA)
			item.Checks = checks
			item.ChecksTruncated = truncated
			if len(checkErrs) > 0 {
				item.ChecksError = truncateText(redactSecrets(strings.Join(checkErrs, "; ")), 500)
			}
			if item.Number > 0 {
				files, filesTruncated, filesErr := ghListPullFiles(ctx, repo, item.Number, opts.MaxFiles, opts.IncludeDiff, item.ChangedFiles)
				item.Files = files
				if item.Files == nil {
					item.Files = []PRFile{}
				}
				item.FilesTruncated = filesTruncated
				if filesErr != nil {
					item.FilesError = truncateText(redactSecrets(filesErr.Error()), 400)
				}
			}
			summaries[i] = item
		}(i, listed)
	}
	wg.Wait()
	result.PRs = summaries
	result.Count = len(summaries)
	return result, nil
}
