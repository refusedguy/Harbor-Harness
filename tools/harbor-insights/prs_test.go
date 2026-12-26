package main

import (
	"context"
	"encoding/json"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"testing"
)

func newTestPull(number int, state, branch, sha, updated string) ghPull {
	p := ghPull{
		Number:    number,
		Title:     "PR " + branch,
		HTMLURL:   "https://example/pr/" + string(rune('0'+number%10)),
		State:     state,
		UpdatedAt: updated,
	}
	p.Head.Ref = branch
	p.Head.SHA = sha
	p.Base.Ref = "dev"
	return p
}

func TestFilterPullRequestsAndPRMapping(t *testing.T) {
	list := []ghPull{
		newTestPull(1, "open", "dev", "sha1", "2026-12-26T10:00:00Z"),
		newTestPull(2, "open", "w16/foo", "sha2", "2026-12-26T12:00:00Z"),
		newTestPull(3, "closed", "w16/foo", "sha3", "2026-12-26T11:00:00Z"),
	}
	got := filterPullRequests(list, PRFilter{Branch: "W16/FOO"})
	if len(got) != 1 || got[0].Number != 2 {
		t.Fatalf("open branch filter mismatch: %+v", got)
	}
	got = filterPullRequests(list, PRFilter{Branch: "w16/foo", IncludeClosed: true})
	if len(got) != 2 || got[0].Number != 2 || got[1].Number != 3 {
		t.Fatalf("includeClosed filter/sort mismatch: %+v", got)
	}
	got = filterPullRequests(list, PRFilter{Number: 3, IncludeClosed: true})
	if len(got) != 1 || got[0].Number != 3 {
		t.Fatalf("number filter mismatch: %+v", got)
	}
	got = filterPullRequests(list, PRFilter{})
	if len(got) != 2 || got[0].Number != 2 || got[1].Number != 1 {
		t.Fatalf("default open sort mismatch: %+v", got)
	}

	mergeable := false
	p := newTestPull(7, "open", "w16/x", "sha7", "2026-12-26T12:00:00Z")
	p.Mergeable = &mergeable
	p.MergeableState = "dirty"
	p.Draft = true
	p.CreatedAt = "2026-12-25T12:00:00Z"
	s := prStatusFromPull(p)
	if s.Number != 7 || s.Branch != "w16/x" || s.BaseBranch != "dev" || s.HeadSHA != "sha7" {
		t.Fatalf("mapping mismatch: %+v", s)
	}
	if s.Mergeable == nil || *s.Mergeable || s.MergeStateStatus != "DIRTY" || !s.Draft {
		t.Fatalf("merge/draft mapping mismatch: %+v", s)
	}
	data, err := json.Marshal(s)
	if err != nil {
		t.Fatal(err)
	}
	if !strings.Contains(string(data), `"mergeable":false`) || !strings.Contains(string(data), `"mergeStateStatus":"DIRTY"`) {
		t.Fatalf("merge fields not encoded: %s", data)
	}
}

func TestValidateRepoName(t *testing.T) {
	for _, valid := range []string{"refusedguy/Harbor-Harness", "owner/repo", "a.b/c_d-e"} {
		if err := validateRepoName(valid); err != nil {
			t.Fatalf("valid repo %q rejected: %v", valid, err)
		}
	}
	for _, invalid := range []string{"", "nope", "a/b/c", "repo with space", "owner/", "/repo"} {
		if err := validateRepoName(invalid); err == nil {
			t.Fatalf("invalid repo %q accepted", invalid)
		}
	}
}

func writeFakeGH(t *testing.T, dir string, fixtures map[string]string, script string) string {
	t.Helper()
	for name, content := range fixtures {
		if err := os.WriteFile(filepath.Join(dir, name), []byte(content), 0o644); err != nil {
			t.Fatal(err)
		}
	}
	ghPath := filepath.Join(dir, "gh")
	if err := os.WriteFile(ghPath, []byte(script), 0o755); err != nil {
		t.Fatal(err)
	}
	t.Setenv("PATH", dir+string(os.PathListSeparator)+os.Getenv("PATH"))
	return filepath.Join(dir, "calls.log")
}

func TestPRStatusWithFakeGH(t *testing.T) {
	if _, err := exec.LookPath("sh"); err != nil {
		t.Skip("sh not available")
	}
	dir := t.TempDir()
	listJSON := `[` +
		`{"number":10,"title":"Open foo","html_url":"https://example/pr/10","state":"open","draft":false,"mergeable":null,"mergeable_state":null,"created_at":"2026-12-26T09:00:00Z","updated_at":"2026-12-26T12:00:00Z","head":{"ref":"w16/foo","sha":"sha10"},"base":{"ref":"dev"}},` +
		`{"number":12,"title":"Closed foo","html_url":"https://example/pr/12","state":"closed","draft":false,"mergeable":null,"mergeable_state":null,"created_at":"2026-12-26T08:00:00Z","updated_at":"2026-12-26T11:00:00Z","head":{"ref":"w16/foo","sha":"sha12"},"base":{"ref":"dev"}},` +
		`{"number":11,"title":"Open dev","html_url":"https://example/pr/11","state":"open","draft":true,"mergeable":null,"mergeable_state":null,"created_at":"2026-12-26T07:00:00Z","updated_at":"2026-12-26T10:00:00Z","head":{"ref":"dev","sha":"sha11"},"base":{"ref":"dev"}}]`
	pull10JSON := `{"number":10,"title":"Open foo","html_url":"https://example/pr/10","state":"open","draft":false,"mergeable":true,"mergeable_state":"clean","created_at":"2026-12-26T09:00:00Z","updated_at":"2026-12-26T12:00:00Z","additions":12,"deletions":3,"changed_files":2,"head":{"ref":"w16/foo","sha":"sha10"},"base":{"ref":"dev"}}`
	pull11JSON := `{"number":11,"title":"Open dev","html_url":"https://example/pr/11","state":"open","draft":true,"mergeable":false,"mergeable_state":"dirty","created_at":"2026-12-26T07:00:00Z","updated_at":"2026-12-26T10:00:00Z","additions":5,"deletions":0,"changed_files":1,"head":{"ref":"dev","sha":"sha11"},"base":{"ref":"dev"}}`
	checks10JSON := `{"total_count":2,"check_runs":[{"name":"build","status":"completed","conclusion":"failure"},{"name":"docs","status":"completed","conclusion":"success"}]}`
	status10JSON := `{"state":"failure","statuses":[{"context":"legacy","state":"failure"},{"context":"pending","state":"pending"}]}`
	checks11JSON := `{"total_count":0,"check_runs":[]}`
	status11JSON := `{"state":"success","statuses":[]}`
	files10JSON := `[{"filename":"src/a.cs","status":"modified","additions":10,"deletions":2,"changes":12,"patch":"@@ -1 +1 @@\n-old\n+new"},{"filename":"new/name.cs","previous_filename":"old/name.cs","status":"renamed","additions":2,"deletions":1,"changes":3,"patch":"@@ -1 +1 @@\n-x\n+y"}]`
	files11JSON := `[{"filename":"docs/x.md","status":"added","additions":5,"deletions":0,"changes":5,"patch":"@@ -0,0 +1 @@\n+token=supersecretvalue"}]`
	script := `#!/bin/sh
if [ "$1" != "api" ]; then echo "expected gh api GET: $*" >&2; exit 1; fi
case " $* " in
  *" -X "*|*" --method "*|*" -f "*|*" -F "*|*" --field "*|*" --raw-field "*)
    echo "mutation flag rejected: $*" >&2; exit 1 ;;
esac
printf '%s\n' "$*" >> "` + filepath.Join(dir, "calls.log") + `"
case "$*" in
  *"pulls?state=all"*) cat "` + filepath.Join(dir, "list.json") + `" ;;
  *"pulls?state=open"*) cat "` + filepath.Join(dir, "list.json") + `" ;;
  *"pulls/10/files"*) cat "` + filepath.Join(dir, "files10.json") + `" ;;
  *"pulls/11/files"*) cat "` + filepath.Join(dir, "files11.json") + `" ;;
  *"pulls/10"*) cat "` + filepath.Join(dir, "pull10.json") + `" ;;
  *"pulls/11"*) cat "` + filepath.Join(dir, "pull11.json") + `" ;;
  *"commits/sha10/check-runs"*) cat "` + filepath.Join(dir, "checks10.json") + `" ;;
  *"commits/sha10/status"*) cat "` + filepath.Join(dir, "status10.json") + `" ;;
  *"commits/sha11/check-runs"*) cat "` + filepath.Join(dir, "checks11.json") + `" ;;
  *"commits/sha11/status"*) cat "` + filepath.Join(dir, "status11.json") + `" ;;
  *) echo "unexpected gh args: $*" >&2; exit 1 ;;
esac
`
	callsPath := writeFakeGH(t, dir, map[string]string{
		"list.json": listJSON, "pull10.json": pull10JSON, "pull11.json": pull11JSON,
		"checks10.json": checks10JSON, "status10.json": status10JSON,
		"checks11.json": checks11JSON, "status11.json": status11JSON,
		"files10.json": files10JSON, "files11.json": files11JSON,
	}, script)

	res, err := prStatus(context.Background(), "owner/repo", PRFilter{Branch: "w16/foo"}, 5)
	if err != nil {
		t.Fatalf("prStatus branch: %v", err)
	}
	if res.Count != 1 || res.Matched != 1 || res.PRs[0].Number != 10 {
		t.Fatalf("unexpected branch result: %+v", res)
	}
	pr := res.PRs[0]
	if pr.Title != "Open foo" || pr.Branch != "w16/foo" || pr.BaseBranch != "dev" || pr.HeadSHA != "sha10" || pr.State != "open" {
		t.Fatalf("unexpected PR fields: %+v", pr)
	}
	if pr.Mergeable == nil || !*pr.Mergeable || pr.MergeStateStatus != "CLEAN" {
		t.Fatalf("unexpected merge fields: %+v", pr)
	}
	if pr.Additions != 12 || pr.Deletions != 3 || pr.ChangedFiles != 2 {
		t.Fatalf("unexpected PR diff totals: %+v", pr)
	}
	if len(pr.Files) != 2 {
		t.Fatalf("expected 2 changed files, got %d: %+v", len(pr.Files), pr.Files)
	}
	if f := pr.Files[0]; f.Path != "src/a.cs" || f.Status != "modified" || f.Additions != 10 || f.Deletions != 2 || f.Changes != 12 || f.Patch != "" {
		t.Fatalf("unexpected first changed file: %+v", f)
	}
	if f := pr.Files[1]; f.Path != "new/name.cs" || f.PreviousPath != "old/name.cs" || f.Status != "renamed" {
		t.Fatalf("unexpected renamed file: %+v", f)
	}
	if pr.FilesTruncated || pr.FilesError != "" {
		t.Fatalf("unexpected file flags: truncated=%v err=%q", pr.FilesTruncated, pr.FilesError)
	}
	prJSON, err := json.Marshal(pr)
	if err != nil {
		t.Fatal(err)
	}
	if strings.Contains(string(prJSON), `"patch"`) {
		t.Fatalf("patch leaked by default: %s", prJSON)
	}
	if len(pr.Checks) != 4 {
		t.Fatalf("expected 4 rollup checks, got %d: %+v", len(pr.Checks), pr.Checks)
	}
	byName := map[string]PRCheck{}
	for _, c := range pr.Checks {
		byName[c.Name] = c
	}
	if c := byName["build"]; c.Kind != "check_run" || c.Status != "completed" || c.Conclusion != "failure" {
		t.Fatalf("unexpected build check: %+v", c)
	}
	if c := byName["legacy"]; c.Kind != "commit_status" || c.Status != "completed" || c.Conclusion != "failure" {
		t.Fatalf("unexpected commit status check: %+v", c)
	}
	if c := byName["pending"]; c.Kind != "commit_status" || c.Status != "in_progress" || c.Conclusion != "" {
		t.Fatalf("unexpected pending commit status: %+v", c)
	}

	callsBytes, err := os.ReadFile(callsPath)
	if err != nil {
		t.Fatal(err)
	}
	callLines := strings.Split(strings.TrimSpace(string(callsBytes)), "\n")
	for _, line := range callLines {
		if !strings.HasPrefix(line, "api repos/owner/repo/") {
			t.Fatalf("unexpected gh call %q", line)
		}
		if strings.Contains(line, " -X ") || strings.Contains(line, "--method") {
			t.Fatalf("mutation method in gh call %q", line)
		}
	}
	if !strings.Contains(string(callsBytes), "pulls?state=open") {
		t.Fatalf("open list endpoint not used: %s", callsBytes)
	}

	// includeClosed + limit: list uses state=all, matched counts before limit.
	if err := os.Remove(callsPath); err != nil {
		t.Fatal(err)
	}
	closedRes, err := prStatus(context.Background(), "owner/repo", PRFilter{Branch: "w16/foo", IncludeClosed: true}, 1)
	if err != nil {
		t.Fatalf("prStatus includeClosed: %v", err)
	}
	if closedRes.Matched != 2 || closedRes.Count != 1 || !closedRes.Truncated || closedRes.PRs[0].Number != 10 {
		t.Fatalf("includeClosed/limit result mismatch: %+v", closedRes)
	}
	closedCalls, err := os.ReadFile(callsPath)
	if err != nil {
		t.Fatal(err)
	}
	if !strings.Contains(string(closedCalls), "pulls?state=all") {
		t.Fatalf("includeClosed did not query state=all: %s", closedCalls)
	}

	// Single PR fetch: detail endpoint direct, no list call.
	if err := os.Remove(callsPath); err != nil {
		t.Fatal(err)
	}
	single, err := prStatus(context.Background(), "owner/repo", PRFilter{Number: 11}, 5)
	if err != nil {
		t.Fatalf("prStatus number: %v", err)
	}
	if single.Count != 1 || single.Matched != 1 || single.PRs[0].Number != 11 {
		t.Fatalf("number result mismatch: %+v", single)
	}
	pr11 := single.PRs[0]
	if pr11.Mergeable == nil || *pr11.Mergeable || pr11.MergeStateStatus != "DIRTY" || !pr11.Draft {
		t.Fatalf("PR 11 merge fields mismatch: %+v", pr11)
	}
	singleCalls, err := os.ReadFile(callsPath)
	if err != nil {
		t.Fatal(err)
	}
	if strings.Contains(string(singleCalls), "pulls?") {
		t.Fatalf("number filter should not list PRs: %s", singleCalls)
	}
	if !strings.Contains(string(singleCalls), "pulls/11") {
		t.Fatalf("number filter did not fetch detail: %s", singleCalls)
	}
	if !strings.Contains(string(singleCalls), "pulls/11/files") {
		t.Fatalf("number filter did not fetch changed files: %s", singleCalls)
	}

	// includeDiff returns redacted patch text only when requested.
	diffRes, err := prStatus(context.Background(), "owner/repo", PRFilter{Number: 11}, 5, PRStatusOptions{IncludeDiff: true, MaxFiles: 10})
	if err != nil {
		t.Fatalf("prStatus includeDiff: %v", err)
	}
	if diffRes.Count != 1 || len(diffRes.PRs[0].Files) != 1 {
		t.Fatalf("includeDiff result mismatch: %+v", diffRes)
	}
	patchFile := diffRes.PRs[0].Files[0]
	if patchFile.Patch == "" || strings.Contains(patchFile.Patch, "supersecretvalue") || !strings.Contains(patchFile.Patch, "***") {
		t.Fatalf("patch not redacted: %+v", patchFile)
	}
}

func TestPRStatusCheckErrorDoesNotFail(t *testing.T) {
	if _, err := exec.LookPath("sh"); err != nil {
		t.Skip("sh not available")
	}
	dir := t.TempDir()
	listJSON := `[{"number":20,"title":"PR","html_url":"https://example/pr/20","state":"open","draft":false,"mergeable":true,"mergeable_state":"clean","updated_at":"2026-12-26T12:00:00Z","head":{"ref":"feat","sha":"sha20"},"base":{"ref":"dev"}}]`
	script := `#!/bin/sh
if [ "$1" != "api" ]; then echo "expected gh api GET: $*" >&2; exit 1; fi
case "$*" in
  *"pulls?state=open"*) cat "` + filepath.Join(dir, "list.json") + `" ;;
  *"pulls/20/files"*) printf '[]\n' ;;
  *"commits/sha20/check-runs"*) echo "boom secret=abcdef" >&2; exit 1 ;;
  *"commits/sha20/status"*) printf '{"state":"success","statuses":[]}\n' ;;
  *) echo "unexpected gh args: $*" >&2; exit 1 ;;
esac
`
	writeFakeGH(t, dir, map[string]string{"list.json": listJSON}, script)
	res, err := prStatus(context.Background(), "owner/repo", PRFilter{}, 5)
	if err != nil {
		t.Fatalf("check error should not fail prStatus: %v", err)
	}
	if res.Count != 1 || res.PRs[0].Number != 20 || res.PRs[0].ChecksError == "" {
		t.Fatalf("expected PR with checksError, got %+v", res)
	}
	if strings.Contains(res.PRs[0].ChecksError, "abcdef") {
		t.Fatalf("checksError leaked secret: %q", res.PRs[0].ChecksError)
	}
}

func TestPRFileFromGHTruncatesAndRedactsPatch(t *testing.T) {
	raw := ghPullFile{
		Filename: "a.txt", Status: "modified", Additions: 1, Deletions: 1, Changes: 2,
		Patch: "@@ -1 +1 @@\n-old\n+new token=supersecretvalue\n" + strings.Repeat("y", maxPRPatchRunes+100),
	}
	plain := prFileFromGH(raw, false)
	if plain.Patch != "" || plain.Path != "a.txt" || plain.Additions != 1 || plain.Deletions != 1 || plain.Changes != 2 {
		t.Fatalf("unexpected plain file: %+v", plain)
	}
	diff := prFileFromGH(raw, true)
	if diff.Patch == "" || !diff.PatchTruncated {
		t.Fatalf("expected truncated patch: %+v", diff)
	}
	if strings.Contains(diff.Patch, "supersecretvalue") || !strings.Contains(diff.Patch, "***") {
		t.Fatalf("patch not redacted: %q", diff.Patch)
	}
	if runeCount(diff.Patch) > maxPRPatchRunes+1 {
		t.Fatalf("patch over cap: %d", runeCount(diff.Patch))
	}
}

func TestPRFilesPaginationWithFakeGH(t *testing.T) {
	if _, err := exec.LookPath("sh"); err != nil {
		t.Skip("sh not available")
	}
	dir := t.TempDir()
	makePage := func(start, n int) string {
		files := make([]ghPullFile, 0, n)
		for i := 0; i < n; i++ {
			files = append(files, ghPullFile{Filename: fmt.Sprintf("f%d.txt", start+i), Status: "modified", Additions: 1, Changes: 1})
		}
		data, err := json.Marshal(files)
		if err != nil {
			t.Fatal(err)
		}
		return string(data)
	}
	script := `#!/bin/sh
if [ "$1" != "api" ]; then echo "expected gh api GET: $*" >&2; exit 1; fi
printf '%s\n' "$*" >> "` + filepath.Join(dir, "calls.log") + `"
case "$*" in
  *"pulls/1/files?per_page=100&page=1"*) cat "` + filepath.Join(dir, "page1.json") + `" ;;
  *"pulls/1/files?per_page=100&page=2"*) cat "` + filepath.Join(dir, "page2.json") + `" ;;
  *) echo "unexpected gh args: $*" >&2; exit 1 ;;
esac
`
	callsPath := writeFakeGH(t, dir, map[string]string{
		"page1.json": makePage(0, 100),
		"page2.json": makePage(100, 100),
	}, script)
	files, truncated, err := ghListPullFiles(context.Background(), "owner/repo", 1, 150, false, 250)
	if err != nil {
		t.Fatalf("ghListPullFiles: %v", err)
	}
	if len(files) != 150 || !truncated {
		t.Fatalf("expected 150 files truncated, got len=%d truncated=%v", len(files), truncated)
	}
	calls, err := os.ReadFile(callsPath)
	if err != nil {
		t.Fatal(err)
	}
	if strings.Count(string(calls), "pulls/1/files") != 2 {
		t.Fatalf("expected exactly 2 bounded pages, got: %s", calls)
	}
}

func TestPRStatusValidationAndCLIErrors(t *testing.T) {
	if _, err := prStatus(context.Background(), "bad repo", PRFilter{}, 1); err == nil || !strings.Contains(err.Error(), "invalid repo") {
		t.Fatalf("invalid repo should error: %v", err)
	}
	if _, err := prStatus(context.Background(), "owner/repo", PRFilter{Number: -1}, 1); err == nil || !strings.Contains(err.Error(), "number") {
		t.Fatalf("negative number should error: %v", err)
	}
	var out, errOut strings.Builder
	code := run([]string{"prs", "--repo", "bad repo"}, strings.NewReader(""), &out, &errOut)
	if code != 2 || !strings.Contains(errOut.String(), "invalid repo") {
		t.Fatalf("invalid repo CLI should exit 2: code=%d err=%s", code, errOut.String())
	}
	out.Reset()
	errOut.Reset()
	code = run([]string{"prs", "--number", "-1"}, strings.NewReader(""), &out, &errOut)
	if code != 2 || !strings.Contains(errOut.String(), "number must be positive") {
		t.Fatalf("negative number CLI should exit 2: code=%d err=%s", code, errOut.String())
	}
}
