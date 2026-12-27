package main

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func writeFakeGH(t *testing.T, dir, script string) string {
	t.Helper()
	bin := filepath.Join(dir, "bin")
	if err := os.MkdirAll(bin, 0o755); err != nil {
		t.Fatal(err)
	}
	path := filepath.Join(bin, "gh")
	if err := os.WriteFile(path, []byte("#!/bin/sh\n"+script), 0o755); err != nil {
		t.Fatal(err)
	}
	t.Setenv("PATH", bin+string(os.PathListSeparator)+os.Getenv("PATH"))
	return path
}

func TestRunFetchUsesStagingWithoutClobber(t *testing.T) {
	if _, err := os.Stat("/bin/sh"); err != nil {
		t.Skip("/bin/sh unavailable")
	}
	dir := t.TempDir()
	logPath := filepath.Join(dir, "gh.log")
	writeFakeGH(t, dir, `
set -eu
printf '%s\n' "$*" >> "`+logPath+`"
if [ "$1" = run ] && [ "$2" = list ]; then
  printf '[{"databaseId":4242,"headSha":"0123456789abcdef","createdAt":"2026-12-27T00:00:00Z","url":"https://example.invalid/run/4242"}]\n'
  exit 0
fi
if [ "$1" = run ] && [ "$2" = download ]; then
  for arg in "$@"; do
    if [ "$arg" = "--clobber" ]; then
      echo "unknown flag: --clobber" >&2
      exit 1
    fi
  done
  out=""
  prev=""
  for arg in "$@"; do
    if [ "$prev" = "--dir" ]; then out="$arg"; fi
    prev="$arg"
  done
  [ -n "$out" ] || { echo "missing --dir" >&2; exit 1; }
  printf '{"version":1,"generatedFrom":"new"}\n' > "$out/project-graph.json"
  printf '{"version":1,"generatedFrom":"new","tests":[]}\n' > "$out/test-projects.json"
  exit 0
fi
echo "unexpected gh invocation: $*" >&2
exit 1
`)
	out := filepath.Join(dir, "cache")
	if err := os.MkdirAll(out, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(out, "project-graph.json"), []byte("old-graph"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(out, "test-projects.json"), []byte("old-tests"), 0o644); err != nil {
		t.Fatal(err)
	}
	if err := RunFetch("owner/repo", "dev", "agent-map.yml", "project-graph", out); err != nil {
		t.Fatalf("RunFetch: %v", err)
	}
	graph, err := os.ReadFile(filepath.Join(out, "project-graph.json"))
	if err != nil {
		t.Fatal(err)
	}
	if string(graph) != "{\"version\":1,\"generatedFrom\":\"new\"}\n" {
		t.Fatalf("graph not replaced: %q", graph)
	}
	tests, err := os.ReadFile(filepath.Join(out, "test-projects.json"))
	if err != nil {
		t.Fatal(err)
	}
	if string(tests) != "{\"version\":1,\"generatedFrom\":\"new\",\"tests\":[]}\n" {
		t.Fatalf("tests not replaced: %q", tests)
	}
	logData, err := os.ReadFile(logPath)
	if err != nil {
		t.Fatal(err)
	}
	if strings.Contains(string(logData), "--clobber") {
		t.Fatalf("fetch passed --clobber to gh:\n%s", logData)
	}
	if !strings.Contains(string(logData), "run download 4242 --repo owner/repo --name project-graph --dir ") {
		t.Fatalf("unexpected gh download args:\n%s", logData)
	}
}

func TestRunFetchKeepsExistingFilesOnDownloadFailure(t *testing.T) {
	if _, err := os.Stat("/bin/sh"); err != nil {
		t.Skip("/bin/sh unavailable")
	}
	dir := t.TempDir()
	writeFakeGH(t, dir, `
set -eu
if [ "$1" = run ] && [ "$2" = list ]; then
  printf '[{"databaseId":77,"headSha":"abcdef","createdAt":"2026-12-27T00:00:00Z","url":"https://example.invalid/run/77"}]\n'
  exit 0
fi
if [ "$1" = run ] && [ "$2" = download ]; then
  out=""
  prev=""
  for arg in "$@"; do
    if [ "$prev" = "--dir" ]; then out="$arg"; fi
    prev="$arg"
  done
  printf 'partial-garbage' > "$out/project-graph.json"
  echo "simulated download failure" >&2
  exit 1
fi
exit 1
`)
	out := filepath.Join(dir, "cache")
	if err := os.MkdirAll(out, 0o755); err != nil {
		t.Fatal(err)
	}
	oldGraph := []byte("old-graph-stays")
	oldTests := []byte("old-tests-stay")
	if err := os.WriteFile(filepath.Join(out, "project-graph.json"), oldGraph, 0o644); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(out, "test-projects.json"), oldTests, 0o644); err != nil {
		t.Fatal(err)
	}
	if err := RunFetch("owner/repo", "dev", "agent-map.yml", "project-graph", out); err == nil || !strings.Contains(err.Error(), "gh run download failed") {
		t.Fatalf("expected download failure, got %v", err)
	}
	graph, err := os.ReadFile(filepath.Join(out, "project-graph.json"))
	if err != nil {
		t.Fatal(err)
	}
	tests, err := os.ReadFile(filepath.Join(out, "test-projects.json"))
	if err != nil {
		t.Fatal(err)
	}
	if string(graph) != string(oldGraph) || string(tests) != string(oldTests) {
		t.Fatalf("existing files changed on failure: graph=%q tests=%q", graph, tests)
	}
	entries, err := os.ReadDir(out)
	if err != nil {
		t.Fatal(err)
	}
	if len(entries) != 2 {
		t.Fatalf("leftover temp files in output directory: %v", entries)
	}
}

func TestRunFetchRejectsIncompleteArtifact(t *testing.T) {
	if _, err := os.Stat("/bin/sh"); err != nil {
		t.Skip("/bin/sh unavailable")
	}
	dir := t.TempDir()
	writeFakeGH(t, dir, `
set -eu
if [ "$1" = run ] && [ "$2" = list ]; then
  printf '[{"databaseId":88,"headSha":"abcdef","createdAt":"2026-12-27T00:00:00Z","url":""}]\n'
  exit 0
fi
if [ "$1" = run ] && [ "$2" = download ]; then
  out=""
  prev=""
  for arg in "$@"; do
    if [ "$prev" = "--dir" ]; then out="$arg"; fi
    prev="$arg"
  done
  printf '{"version":1}\n' > "$out/project-graph.json"
  exit 0
fi
exit 1
`)
	out := filepath.Join(dir, "cache")
	if err := os.MkdirAll(out, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(out, "project-graph.json"), []byte("old"), 0o644); err != nil {
		t.Fatal(err)
	}
	err := RunFetch("owner/repo", "dev", "agent-map.yml", "project-graph", out)
	if err == nil || !strings.Contains(err.Error(), "missing test-projects.json") {
		t.Fatalf("expected incomplete artifact error, got %v", err)
	}
	graph, readErr := os.ReadFile(filepath.Join(out, "project-graph.json"))
	if readErr != nil {
		t.Fatal(readErr)
	}
	if string(graph) != "old" {
		t.Fatalf("graph changed after incomplete artifact: %q", graph)
	}
}
