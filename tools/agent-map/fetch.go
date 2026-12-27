package main

import (
	"bytes"
	"encoding/json"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"
)

type ghRun struct {
	DatabaseID int64  `json:"databaseId"`
	HeadSha    string `json:"headSha"`
	CreatedAt  string `json:"createdAt"`
	URL        string `json:"url"`
}

var fetchArtifactFiles = []string{"project-graph.json", "test-projects.json"}

func RunFetch(repo, branch, workflow, artifact, outDir string) error {
	if outDir == "" {
		cache, err := os.UserCacheDir()
		if err != nil {
			return fmt.Errorf("resolve user cache directory: %w", err)
		}
		outDir = filepath.Join(cache, "harbor-agent-map")
	}
	list := exec.Command("gh", "run", "list",
		"--repo", repo,
		"--workflow", workflow,
		"--branch", branch,
		"--status", "success",
		"--limit", "1",
		"--json", "databaseId,headSha,createdAt,url",
	)
	var stdout, stderr bytes.Buffer
	list.Stdout = &stdout
	list.Stderr = &stderr
	if err := list.Run(); err != nil {
		return fmt.Errorf("gh run list failed: %w: %s", err, strings.TrimSpace(stderr.String()))
	}
	var runs []ghRun
	if err := json.Unmarshal(stdout.Bytes(), &runs); err != nil {
		return fmt.Errorf("decode gh run list output: %w", err)
	}
	if len(runs) == 0 {
		return fmt.Errorf("no successful %s run on branch %s in %s", workflow, branch, repo)
	}
	run := runs[0]
	stageDir, err := os.MkdirTemp("", "harbor-agent-map-fetch-*")
	if err != nil {
		return fmt.Errorf("create staging directory: %w", err)
	}
	defer os.RemoveAll(stageDir)
	stdout.Reset()
	stderr.Reset()
	// Download into an empty staging directory instead of overwriting outDir:
	// older gh versions reject --clobber, and a failed download must leave the
	// existing cache untouched.
	download := exec.Command("gh", "run", "download",
		strconv.FormatInt(run.DatabaseID, 10),
		"--repo", repo,
		"--name", artifact,
		"--dir", stageDir,
	)
	download.Stdout = &stdout
	download.Stderr = &stderr
	if err := download.Run(); err != nil {
		return fmt.Errorf("gh run download failed: %w: %s", err, strings.TrimSpace(stderr.String()))
	}
	for _, name := range fetchArtifactFiles {
		if info, err := os.Stat(filepath.Join(stageDir, name)); err != nil || info.IsDir() {
			return fmt.Errorf("downloaded artifact %s is missing %s", artifact, name)
		}
	}
	if err := os.MkdirAll(outDir, 0o755); err != nil {
		return fmt.Errorf("create cache directory: %w", err)
	}
	if err := replaceFetchedFiles(stageDir, outDir, fetchArtifactFiles); err != nil {
		return err
	}
	fmt.Printf("downloaded %s from run %d (%s, %s) to %s\n",
		artifact, run.DatabaseID, displaySHA(run.HeadSha), run.CreatedAt, outDir)
	if run.URL != "" {
		fmt.Printf("run: %s\n", run.URL)
	}
	fmt.Printf("graph: %s\n", filepath.Join(outDir, "project-graph.json"))
	return nil
}

func replaceFetchedFiles(stageDir, outDir string, names []string) error {
	staged := make([]string, 0, len(names))
	cleanup := func() {
		for _, p := range staged {
			if p != "" {
				os.Remove(p)
			}
		}
	}
	for _, name := range names {
		src := filepath.Join(stageDir, name)
		data, err := os.ReadFile(src)
		if err != nil {
			cleanup()
			return fmt.Errorf("read staged %s: %w", name, err)
		}
		tmp, err := os.CreateTemp(outDir, "."+name+".tmp-*")
		if err != nil {
			cleanup()
			return fmt.Errorf("create temp file for %s: %w", name, err)
		}
		tmpPath := tmp.Name()
		staged = append(staged, tmpPath)
		if _, err := tmp.Write(data); err != nil {
			tmp.Close()
			cleanup()
			return fmt.Errorf("write temp file for %s: %w", name, err)
		}
		if err := tmp.Chmod(0o644); err != nil {
			tmp.Close()
			cleanup()
			return fmt.Errorf("chmod temp file for %s: %w", name, err)
		}
		if err := tmp.Close(); err != nil {
			cleanup()
			return fmt.Errorf("close temp file for %s: %w", name, err)
		}
	}
	for i, name := range names {
		if err := os.Rename(staged[i], filepath.Join(outDir, name)); err != nil {
			cleanup()
			return fmt.Errorf("replace %s: %w", name, err)
		}
		staged[i] = ""
	}
	return nil
}
