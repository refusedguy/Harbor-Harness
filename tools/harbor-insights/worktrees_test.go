package main

import (
	"context"
	"encoding/json"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"testing"
)

func TestParseWorktreeListPorcelain(t *testing.T) {
	out := "worktree /repo main\nHEAD 1111111\nbranch refs/heads/main\n\n" +
		"worktree /repo with space/wt\nHEAD 2222222\ndetached\nlocked maintenance\n\n" +
		"worktree /bare\nHEAD 3333333\nbare\n"
	list := parseWorktreeListPorcelain(out)
	if len(list) != 3 {
		t.Fatalf("expected 3 worktrees, got %d: %+v", len(list), list)
	}
	if list[0].Path != "/repo main" || list[0].Branch != "main" || list[0].Head != "1111111" || list[0].Detached {
		t.Fatalf("unexpected first worktree: %+v", list[0])
	}
	if list[1].Path != "/repo with space/wt" || !list[1].Detached || list[1].Branch != "" || !list[1].Locked {
		t.Fatalf("unexpected second worktree: %+v", list[1])
	}
	if !list[2].Bare || list[2].Head != "3333333" {
		t.Fatalf("unexpected third worktree: %+v", list[2])
	}
}

func TestParsePorcelainStatusZ(t *testing.T) {
	data := []byte(" M a.txt\x00MM b.txt\x00A  c.txt\x00?? new.txt\x00?? dir/new2.txt\x00R  newname.txt\x00oldname.txt\x00")
	dirty, staged, unstaged, untracked := parsePorcelainStatusZ(data)
	if dirty != 6 || staged != 3 || unstaged != 2 || untracked != 2 {
		t.Fatalf("status counts mismatch: dirty=%d staged=%d unstaged=%d untracked=%d", dirty, staged, unstaged, untracked)
	}
}

func TestParseNumstat(t *testing.T) {
	stat := parseNumstat("3\t1\tsrc/a.cs\n-\t-\tbin.dat\n10\t0\tb.txt\n")
	if stat.Files != 3 || stat.Insertions != 13 || stat.Deletions != 1 {
		t.Fatalf("numstat mismatch: %+v", stat)
	}
}

func testGit(t *testing.T, dir string, args ...string) string {
	t.Helper()
	cmd := exec.Command("git", append([]string{"-C", dir}, args...)...)
	cmd.Env = append(os.Environ(), "GIT_TERMINAL_PROMPT=0", "LC_ALL=C")
	out, err := cmd.CombinedOutput()
	if err != nil {
		t.Fatalf("git %s: %v: %s", strings.Join(args, " "), err, out)
	}
	return strings.TrimSpace(string(out))
}

func createWorktreeFixture(t *testing.T) (repo, wt2, wt3, initialSHA string) {
	t.Helper()
	if _, err := exec.LookPath("git"); err != nil {
		t.Skip("git CLI not available")
	}
	base := t.TempDir()
	repo = filepath.Join(base, "repo")
	if err := os.MkdirAll(repo, 0o755); err != nil {
		t.Fatal(err)
	}
	testGit(t, repo, "init", "-q", "-b", "main")
	testGit(t, repo, "config", "user.email", "test@example.com")
	testGit(t, repo, "config", "user.name", "Test")
	if err := os.WriteFile(filepath.Join(repo, "a.txt"), []byte("one\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	testGit(t, repo, "add", "a.txt")
	testGit(t, repo, "commit", "-q", "-m", "initial commit")
	initialSHA = testGit(t, repo, "rev-parse", "HEAD")
	wt2 = filepath.Join(base, "wt2")
	testGit(t, repo, "worktree", "add", "-q", "-b", "feature/x", wt2)
	wt3 = filepath.Join(base, "wt3")
	testGit(t, repo, "worktree", "add", "-q", "--detach", wt3)
	return repo, wt2, wt3, initialSHA
}

func findWorktree(t *testing.T, list []WorktreeInfo, path string) WorktreeInfo {
	t.Helper()
	for _, wt := range list {
		if samePath(wt.Path, path) {
			return wt
		}
	}
	t.Fatalf("worktree %s not found in %+v", path, list)
	return WorktreeInfo{}
}

func TestWorktreeStatusGitIntegration(t *testing.T) {
	repo, wt2, wt3, initialSHA := createWorktreeFixture(t)
	if err := os.WriteFile(filepath.Join(repo, "a.txt"), []byte("one\ntwo\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(repo, "c.txt"), []byte("x\ny\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	testGit(t, repo, "add", "c.txt")
	if err := os.WriteFile(filepath.Join(repo, "u.txt"), []byte("untracked\n"), 0o644); err != nil {
		t.Fatal(err)
	}
	beforeStatus := testGit(t, repo, "status", "--porcelain=v1", "-z", "--untracked-files=all")

	res, err := worktreeStatus(context.Background(), repo)
	if err != nil {
		t.Fatalf("worktreeStatus: %v", err)
	}
	if !samePath(res.RepoRoot, repo) {
		t.Fatalf("repoRoot mismatch: %q vs %q", res.RepoRoot, repo)
	}
	if res.Count != 3 || len(res.Worktrees) != 3 {
		t.Fatalf("expected 3 worktrees, got count=%d len=%d", res.Count, len(res.Worktrees))
	}
	cur := res.Current
	if !samePath(cur.Path, repo) || !cur.Current || cur.Branch != "main" || cur.Detached {
		t.Fatalf("unexpected current worktree metadata: %+v", cur)
	}
	if cur.HeadSHA != initialSHA || cur.HeadSubject != "initial commit" {
		t.Fatalf("head mismatch: sha=%q subject=%q", cur.HeadSHA, cur.HeadSubject)
	}
	if cur.DirtyFileCount != 3 {
		t.Fatalf("dirtyFileCount=%d want 3", cur.DirtyFileCount)
	}
	if cur.Diffstat.Staged != (FileChangeStat{Files: 1, Insertions: 2, Deletions: 0}) {
		t.Fatalf("staged diffstat mismatch: %+v", cur.Diffstat.Staged)
	}
	if cur.Diffstat.Unstaged != (FileChangeStat{Files: 1, Insertions: 1, Deletions: 0}) {
		t.Fatalf("unstaged diffstat mismatch: %+v", cur.Diffstat.Unstaged)
	}
	if cur.Diffstat.Untracked.Files != 1 {
		t.Fatalf("untracked diffstat mismatch: %+v", cur.Diffstat.Untracked)
	}
	if cur.Error != "" {
		t.Fatalf("unexpected current error: %s", cur.Error)
	}

	second := findWorktree(t, res.Worktrees, wt2)
	if second.Current || second.Branch != "feature/x" || second.Detached || second.DirtyFileCount != 0 || second.HeadSHA != initialSHA {
		t.Fatalf("unexpected linked worktree: %+v", second)
	}
	detached := findWorktree(t, res.Worktrees, wt3)
	if !detached.Detached || detached.Branch != "" || detached.DirtyFileCount != 0 {
		t.Fatalf("unexpected detached worktree: %+v", detached)
	}

	afterStatus := testGit(t, repo, "status", "--porcelain=v1", "-z", "--untracked-files=all")
	if beforeStatus != afterStatus {
		t.Fatalf("worktreeStatus mutated git status: before=%q after=%q", beforeStatus, afterStatus)
	}

	subdir := filepath.Join(repo, "sub")
	if err := os.MkdirAll(subdir, 0o755); err != nil {
		t.Fatal(err)
	}
	fromSub, err := worktreeStatus(context.Background(), subdir)
	if err != nil || !samePath(fromSub.RepoRoot, repo) || !samePath(fromSub.Current.Path, repo) {
		t.Fatalf("subdirectory root resolution failed: err=%v repoRoot=%q", err, fromSub.RepoRoot)
	}
	t.Setenv("HARBOR_REPO_ROOT", repo)
	fromEnv, err := worktreeStatus(context.Background(), "")
	if err != nil || !samePath(fromEnv.RepoRoot, repo) {
		t.Fatalf("HARBOR_REPO_ROOT resolution failed: err=%v repoRoot=%q", err, fromEnv.RepoRoot)
	}

	toolValue, err := callTool(context.Background(), "worktree_status", map[string]any{"repo": repo}, EnvConfig{})
	if err != nil {
		t.Fatalf("worktree_status tool call: %v", err)
	}
	toolRes, ok := toolValue.(WorktreeStatusResult)
	if !ok || !samePath(toolRes.RepoRoot, repo) || toolRes.Count != 3 {
		t.Fatalf("unexpected tool result: %#v", toolValue)
	}

	var out, errOut strings.Builder
	code := run([]string{"worktrees", "--repo", repo}, strings.NewReader(""), &out, &errOut)
	if code != 0 {
		t.Fatalf("worktrees CLI exit %d: %s", code, errOut.String())
	}
	var cliRes WorktreeStatusResult
	if err := json.Unmarshal([]byte(out.String()), &cliRes); err != nil {
		t.Fatalf("decode worktrees CLI: %v: %s", err, out.String())
	}
	if !samePath(cliRes.RepoRoot, repo) || cliRes.Count != 3 {
		t.Fatalf("unexpected CLI result: %+v", cliRes)
	}
}

func TestWorktreeStatusValidation(t *testing.T) {
	if _, err := exec.LookPath("git"); err != nil {
		t.Skip("git CLI not available")
	}
	missing := filepath.Join(t.TempDir(), "missing")
	if _, err := worktreeStatus(context.Background(), missing); err == nil || !strings.Contains(err.Error(), "does not exist") {
		t.Fatalf("missing path should fail with does not exist: %v", err)
	}
	file := filepath.Join(t.TempDir(), "file")
	if err := os.WriteFile(file, []byte("x"), 0o644); err != nil {
		t.Fatal(err)
	}
	if _, err := worktreeStatus(context.Background(), file); err == nil || !strings.Contains(err.Error(), "not a directory") {
		t.Fatalf("file path should fail with not a directory: %v", err)
	}
	notRepo := t.TempDir()
	if _, err := worktreeStatus(context.Background(), notRepo); err == nil || !strings.Contains(err.Error(), "not inside a git worktree") {
		t.Fatalf("non-git dir should fail: %v", err)
	}
	var out, errOut strings.Builder
	code := run([]string{"worktrees", "extra"}, strings.NewReader(""), &out, &errOut)
	if code != 2 || !strings.Contains(errOut.String(), "unexpected arguments") {
		t.Fatalf("extra args should exit 2: code=%d err=%s", code, errOut.String())
	}
	out.Reset()
	errOut.Reset()
	code = run([]string{"worktrees", "--repo", missing}, strings.NewReader(""), &out, &errOut)
	if code != 2 || !strings.Contains(errOut.String(), "does not exist") {
		t.Fatalf("missing repo CLI should exit 2: code=%d err=%s", code, errOut.String())
	}
}
