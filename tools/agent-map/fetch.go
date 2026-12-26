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
	if err := os.MkdirAll(outDir, 0o755); err != nil {
		return fmt.Errorf("create cache directory: %w", err)
	}
	download := exec.Command("gh", "run", "download",
		strconv.FormatInt(run.DatabaseID, 10),
		"--repo", repo,
		"--name", artifact,
		"--dir", outDir,
		"--clobber",
	)
	download.Stdout = &stdout
	download.Stderr = &stderr
	if err := download.Run(); err != nil {
		return fmt.Errorf("gh run download failed: %w: %s", err, strings.TrimSpace(stderr.String()))
	}
	fmt.Printf("downloaded %s from run %d (%s, %s) to %s\n",
		artifact, run.DatabaseID, displaySHA(run.HeadSha), run.CreatedAt, outDir)
	if run.URL != "" {
		fmt.Printf("run: %s\n", run.URL)
	}
	fmt.Printf("graph: %s\n", filepath.Join(outDir, "project-graph.json"))
	return nil
}
