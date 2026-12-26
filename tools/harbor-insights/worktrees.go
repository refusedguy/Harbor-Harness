package main

import (
	"bytes"
	"context"
	"errors"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"
	"time"
)

const (
	maxWorktreeList    = 100
	gitReadOnlyTimeout = 20 * time.Second
)

type FileChangeStat struct {
	Files      int `json:"files"`
	Insertions int `json:"insertions"`
	Deletions  int `json:"deletions"`
}

type WorktreeDiffstat struct {
	Staged    FileChangeStat `json:"staged"`
	Unstaged  FileChangeStat `json:"unstaged"`
	Untracked FileChangeStat `json:"untracked"`
}

type WorktreeInfo struct {
	Path           string           `json:"path"`
	Branch         string           `json:"branch,omitempty"`
	HeadSHA        string           `json:"headSha,omitempty"`
	HeadSubject    string           `json:"headSubject,omitempty"`
	Detached       bool             `json:"detached"`
	Bare           bool             `json:"bare,omitempty"`
	Locked         bool             `json:"locked,omitempty"`
	Prunable       bool             `json:"prunable,omitempty"`
	Current        bool             `json:"current"`
	DirtyFileCount int              `json:"dirtyFileCount"`
	Diffstat       WorktreeDiffstat `json:"diffstat"`
	Error          string           `json:"error,omitempty"`
}

type WorktreeStatusResult struct {
	RepoRoot    string         `json:"repoRoot"`
	GeneratedAt string         `json:"generatedAt"`
	Current     WorktreeInfo   `json:"current"`
	Worktrees   []WorktreeInfo `json:"worktrees"`
	Count       int            `json:"count"`
	Notes       []string       `json:"notes,omitempty"`
}

type rawWorktree struct {
	Path     string
	Head     string
	Branch   string
	Detached bool
	Bare     bool
	Locked   bool
	Prunable bool
}

func runGitReadOnly(ctx context.Context, repo string, args ...string) ([]byte, error) {
	if _, err := exec.LookPath("git"); err != nil {
		return nil, errors.New("git CLI not found on PATH")
	}
	cctx, cancel := context.WithTimeout(ctx, gitReadOnlyTimeout)
	defer cancel()
	gitArgs := make([]string, 0, len(args)+3)
	gitArgs = append(gitArgs, "--no-optional-locks", "-C", repo)
	gitArgs = append(gitArgs, args...)
	cmd := exec.CommandContext(cctx, "git", gitArgs...)
	cmd.Env = append(os.Environ(), "GIT_OPTIONAL_LOCKS=0", "GIT_TERMINAL_PROMPT=0", "LC_ALL=C")
	var stdout, stderr bytes.Buffer
	cmd.Stdout = &stdout
	cmd.Stderr = &stderr
	if err := cmd.Run(); err != nil {
		msg := strings.TrimSpace(stderr.String())
		if msg == "" {
			msg = err.Error()
		}
		return nil, fmt.Errorf("git %s failed: %s", strings.Join(args, " "), truncateText(redactSecrets(msg), 600))
	}
	return stdout.Bytes(), nil
}

func resolveRepoRoot(ctx context.Context, arg string) (string, error) {
	raw := strings.TrimSpace(arg)
	if raw == "" {
		raw = strings.TrimSpace(os.Getenv("HARBOR_REPO_ROOT"))
	}
	if raw == "" {
		cwd, err := os.Getwd()
		if err != nil {
			return "", fmt.Errorf("detect repo root from cwd: %w", err)
		}
		raw = cwd
	}
	raw = expandHome(raw)
	if strings.ContainsRune(raw, 0) {
		return "", errors.New("invalid repo path: contains NUL byte")
	}
	abs, err := filepath.Abs(raw)
	if err != nil {
		return "", fmt.Errorf("resolve repo path %q: %w", raw, err)
	}
	clean := filepath.Clean(abs)
	info, err := os.Stat(clean)
	if err != nil {
		if os.IsNotExist(err) {
			return "", fmt.Errorf("repo path %s does not exist (pass repo or set HARBOR_REPO_ROOT)", clean)
		}
		return "", fmt.Errorf("stat repo path %s: %w", clean, err)
	}
	if !info.IsDir() {
		return "", fmt.Errorf("repo path %s is not a directory", clean)
	}
	out, err := runGitReadOnly(ctx, clean, "rev-parse", "--show-toplevel")
	if err != nil {
		return "", fmt.Errorf("path %s is not inside a git worktree: %w", clean, err)
	}
	top := strings.TrimSpace(string(out))
	if top == "" {
		return "", fmt.Errorf("path %s has no git worktree root", clean)
	}
	return filepath.Clean(top), nil
}

func parseWorktreeListPorcelain(out string) []rawWorktree {
	var result []rawWorktree
	var cur *rawWorktree
	flush := func() {
		if cur != nil && strings.TrimSpace(cur.Path) != "" {
			result = append(result, *cur)
		}
		cur = nil
	}
	for _, line := range strings.Split(strings.ReplaceAll(out, "\r\n", "\n"), "\n") {
		line = strings.TrimRight(line, "\r")
		if strings.TrimSpace(line) == "" {
			flush()
			continue
		}
		if cur == nil {
			cur = &rawWorktree{}
		}
		switch {
		case strings.HasPrefix(line, "worktree "):
			cur.Path = strings.TrimSpace(strings.TrimPrefix(line, "worktree "))
		case strings.HasPrefix(line, "HEAD "):
			cur.Head = strings.TrimSpace(strings.TrimPrefix(line, "HEAD "))
		case strings.HasPrefix(line, "branch "):
			branch := strings.TrimSpace(strings.TrimPrefix(line, "branch "))
			cur.Branch = strings.TrimPrefix(branch, "refs/heads/")
		case line == "detached":
			cur.Detached = true
		case line == "bare":
			cur.Bare = true
		case line == "locked" || strings.HasPrefix(line, "locked "):
			cur.Locked = true
		case line == "prunable" || strings.HasPrefix(line, "prunable "):
			cur.Prunable = true
		}
	}
	flush()
	return result
}

func parsePorcelainStatusZ(data []byte) (dirty, staged, unstaged, untracked int) {
	tokens := bytes.Split(data, []byte{0})
	for i := 0; i < len(tokens); i++ {
		rec := string(tokens[i])
		if rec == "" {
			continue
		}
		if len(rec) < 2 {
			continue
		}
		x, y := rec[0], rec[1]
		dirty++
		if x == '?' && y == '?' {
			untracked++
			continue
		}
		if x != ' ' && x != '?' && x != '!' {
			staged++
		}
		if y != ' ' && y != '?' && y != '!' {
			unstaged++
		}
		if x == 'R' || x == 'C' || y == 'R' || y == 'C' {
			// Porcelain v1 -z emits an extra NUL-terminated original path.
			i++
		}
	}
	return dirty, staged, unstaged, untracked
}

func parseNumstat(out string) FileChangeStat {
	stat := FileChangeStat{}
	for _, line := range strings.Split(strings.ReplaceAll(out, "\r\n", "\n"), "\n") {
		if strings.TrimSpace(line) == "" {
			continue
		}
		fields := strings.Split(line, "\t")
		if len(fields) < 3 {
			continue
		}
		stat.Files++
		if fields[0] != "-" {
			if n, err := strconv.Atoi(strings.TrimSpace(fields[0])); err == nil {
				stat.Insertions += n
			}
		}
		if fields[1] != "-" {
			if n, err := strconv.Atoi(strings.TrimSpace(fields[1])); err == nil {
				stat.Deletions += n
			}
		}
	}
	return stat
}

func samePath(a, b string) bool {
	if filepath.Clean(a) == filepath.Clean(b) {
		return true
	}
	ea, errA := filepath.EvalSymlinks(a)
	eb, errB := filepath.EvalSymlinks(b)
	return errA == nil && errB == nil && filepath.Clean(ea) == filepath.Clean(eb)
}

func inspectWorktree(ctx context.Context, raw rawWorktree, repoRoot string, notes *[]string) WorktreeInfo {
	info := WorktreeInfo{
		Path:     raw.Path,
		Branch:   raw.Branch,
		HeadSHA:  raw.Head,
		Detached: raw.Detached,
		Bare:     raw.Bare,
		Locked:   raw.Locked,
		Prunable: raw.Prunable,
		Current:  samePath(raw.Path, repoRoot),
	}
	if info.Bare || info.Prunable {
		return info
	}
	if _, err := os.Stat(info.Path); err != nil {
		info.Error = truncateText(redactSecrets(fmt.Sprintf("worktree path unavailable: %v", err)), 300)
		return info
	}
	if subject, err := runGitReadOnly(ctx, info.Path, "log", "-1", "--format=%s", "HEAD"); err == nil {
		info.HeadSubject = truncateRunes(strings.TrimSpace(string(subject)), 200)
	} else {
		*notes = append(*notes, fmt.Sprintf("%s: %s", info.Path, truncateText(redactSecrets(err.Error()), 300)))
	}
	statusOut, err := runGitReadOnly(ctx, info.Path, "status", "--porcelain=v1", "-z", "--untracked-files=all")
	if err != nil {
		info.Error = truncateText(redactSecrets(err.Error()), 300)
		return info
	}
	dirty, stagedFiles, unstagedFiles, untracked := parsePorcelainStatusZ(statusOut)
	info.DirtyFileCount = dirty
	info.Diffstat.Untracked = FileChangeStat{Files: untracked}
	if out, err := runGitReadOnly(ctx, info.Path, "diff", "--numstat", "--no-ext-diff", "--no-textconv"); err == nil {
		stat := parseNumstat(string(out))
		stat.Files = unstagedFiles
		info.Diffstat.Unstaged = stat
	} else {
		info.Diffstat.Unstaged = FileChangeStat{Files: unstagedFiles}
		*notes = append(*notes, fmt.Sprintf("%s: %s", info.Path, truncateText(redactSecrets(err.Error()), 300)))
	}
	if out, err := runGitReadOnly(ctx, info.Path, "diff", "--cached", "--numstat", "--no-ext-diff", "--no-textconv"); err == nil {
		stat := parseNumstat(string(out))
		stat.Files = stagedFiles
		info.Diffstat.Staged = stat
	} else {
		info.Diffstat.Staged = FileChangeStat{Files: stagedFiles}
		*notes = append(*notes, fmt.Sprintf("%s: %s", info.Path, truncateText(redactSecrets(err.Error()), 300)))
	}
	return info
}

func worktreeStatus(ctx context.Context, repoArg string) (WorktreeStatusResult, error) {
	if strings.TrimSpace(repoArg) == "" {
		repoArg = os.Getenv("HARBOR_REPO_ROOT")
	}
	repoRoot, err := resolveRepoRoot(ctx, repoArg)
	if err != nil {
		return WorktreeStatusResult{}, err
	}
	out, err := runGitReadOnly(ctx, repoRoot, "worktree", "list", "--porcelain")
	if err != nil {
		return WorktreeStatusResult{}, err
	}
	rawList := parseWorktreeListPorcelain(string(out))
	if len(rawList) == 0 {
		return WorktreeStatusResult{}, fmt.Errorf("git worktree list returned no worktrees for %s", repoRoot)
	}
	notes := make([]string, 0)
	worktrees := make([]WorktreeInfo, 0, len(rawList))
	var current WorktreeInfo
	foundCurrent := false
	limit := len(rawList)
	if limit > maxWorktreeList {
		limit = maxWorktreeList
		notes = append(notes, fmt.Sprintf("%d worktrees found; showing first %d", len(rawList), maxWorktreeList))
	}
	for i := 0; i < limit; i++ {
		info := inspectWorktree(ctx, rawList[i], repoRoot, &notes)
		if info.Current {
			current = info
			foundCurrent = true
		}
		worktrees = append(worktrees, info)
	}
	if !foundCurrent {
		for i := limit; i < len(rawList); i++ {
			if samePath(rawList[i].Path, repoRoot) {
				current = inspectWorktree(ctx, rawList[i], repoRoot, &notes)
				foundCurrent = true
				break
			}
		}
	}
	if !foundCurrent {
		return WorktreeStatusResult{}, fmt.Errorf("resolved repo root %s was not found in git worktree list", repoRoot)
	}
	return WorktreeStatusResult{
		RepoRoot:    repoRoot,
		GeneratedAt: time.Now().UTC().Format(time.RFC3339),
		Current:     current,
		Worktrees:   worktrees,
		Count:       len(worktrees),
		Notes:       notes,
	}, nil
}
