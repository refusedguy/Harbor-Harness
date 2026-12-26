package main

import (
	"bytes"
	"context"
	"encoding/json"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"
	"testing"
)

func TestAllToolSpecsHaveOutputCapParam(t *testing.T) {
	specs := allToolSpecs()
	if len(specs) < 10 {
		t.Fatalf("expected at least 10 tools, got %d", len(specs))
	}
	for _, spec := range specs {
		props, _ := spec.InputSchema["properties"].(map[string]any)
		if props == nil {
			t.Fatalf("%s missing properties", spec.Name)
		}
		capProp, ok := props["maxOutputChars"].(map[string]any)
		if !ok {
			t.Fatalf("%s missing maxOutputChars schema", spec.Name)
		}
		if capProp["default"] != defaultMaxOutputChars {
			t.Fatalf("%s maxOutputChars default=%v want %d", spec.Name, capProp["default"], defaultMaxOutputChars)
		}
	}
}

func writeBudgetTraceDB(t *testing.T, dir string, parts int) string {
	t.Helper()
	db := filepath.Join(dir, "budget-trace.db")
	sql := strings.Builder{}
	sql.WriteString(`CREATE TABLE session_v2 (id text PRIMARY KEY, parent_id text, title text, directory text, path text, agent text, model text, cost real, tokens_input integer, tokens_output integer, tokens_reasoning integer, tokens_cache_read integer, tokens_cache_write integer, time_created integer, time_updated integer, time_archived integer);`)
	sql.WriteString(`INSERT INTO session_v2 VALUES ('c1','root','Budget trace','/repo','/wt','general','{"id":"m"}',0.1,10,5,0,20,0,0,` + strconv.Itoa(parts*1000+1000) + `,NULL);`)
	sql.WriteString(`CREATE TABLE session_message (id text PRIMARY KEY, session_id text, type text, time_created integer, time_updated integer, data text);`)
	sql.WriteString(`INSERT INTO session_message VALUES ('m1','c1','user',0,0,'{}');`)
	sql.WriteString(`CREATE TABLE session_part (message_id text, session_id text, ordinal integer, type text, data text, time_created integer, time_updated integer);`)
	for i := 0; i < parts; i++ {
		ts := i * 1000
		cmd := "cd /repo && sed -n '1,40p' src/file" + strconv.Itoa(i%3) + ".cs"
		data, _ := json.Marshal(map[string]any{
			"type": "tool", "name": "shell",
			"state": map[string]any{
				"status":   "completed",
				"input":    map[string]any{"command": cmd},
				"content":  []any{map[string]any{"type": "text", "text": strings.Repeat("output-"+strconv.Itoa(i)+" ", 20)}},
				"metadata": map[string]any{"status": "completed", "exit": 0},
			},
			"time": map[string]any{"created": ts, "completed": ts + 100},
		})
		fmt.Fprintf(&sql, "INSERT INTO session_part VALUES ('m1','c1',%d,'tool',%s,%d,%d);\n", i+1, traceSQLString(string(data)), ts, ts+100)
	}
	writeSQLiteFixture(t, db, sql.String())
	return db
}

func TestTraceDefaultOutputBoundedAndMCPCap(t *testing.T) {
	if _, err := exec.LookPath("sqlite3"); err != nil {
		t.Skip("sqlite3 CLI not available")
	}
	dir := t.TempDir()
	db := writeBudgetTraceDB(t, dir, 45)
	res, err := subagentTrace(context.Background(), db, TraceOptions{SessionID: "c1", DBPath: db})
	if err != nil {
		t.Fatal(err)
	}
	if len(res.Timeline) != defaultTraceMaxEvents || !res.TimelineTruncated || len(res.TopSlowTools) > maxTraceTopN || len(res.TopOutputs) > maxTraceTopN {
		t.Fatalf("default trace compact bounds mismatch: timeline=%d truncated=%v topSlow=%d topOut=%d", len(res.Timeline), res.TimelineTruncated, len(res.TopSlowTools), len(res.TopOutputs))
	}
	data, _ := json.Marshal(res)
	if len(data) >= defaultMaxOutputChars {
		t.Fatalf("default trace output %d chars exceeds compact budget %d", len(data), defaultMaxOutputChars)
	}
	// MCP call with a tight explicit output cap returns a valid bounded envelope.
	input := rpcLine(t, "tools/call", 1, map[string]any{
		"name": "subagent_trace",
		"arguments": map[string]any{
			"sessionId": "c1", "maxOutputChars": 1200,
		},
	})
	var out bytes.Buffer
	if err := serveMCP(context.Background(), strings.NewReader(input), &out, EnvConfig{DBPath: db}); err != nil {
		t.Fatal(err)
	}
	responses := parseResponses(t, out.String())
	callResult := responses[0]["result"].(map[string]any)
	if callResult["isError"] == true {
		t.Fatalf("trace MCP cap call errored: %v", callResult)
	}
	text := callResult["content"].([]any)[0].(map[string]any)["text"].(string)
	if len(text) > 1500 {
		t.Fatalf("capped MCP text too large: %d", len(text))
	}
	var envelope map[string]any
	if err := json.Unmarshal([]byte(text), &envelope); err != nil {
		t.Fatalf("capped MCP output is not valid JSON: %v: %s", err, text)
	}
	if envelope["truncated"] != true || envelope["preview"] == "" || envelope["maxOutputChars"].(float64) != 1200 {
		t.Fatalf("unexpected cap envelope: %+v", envelope)
	}
	// CLI default cap envelope.
	t.Setenv("HARBOR_MAX_OUTPUT_CHARS", "1500")
	var cliOut, cliErr strings.Builder
	if code := run([]string{"trace", "--session-id", "c1", "--db", db}, strings.NewReader(""), &cliOut, &cliErr); code != 0 {
		t.Fatalf("trace CLI failed: code=%d err=%s", code, cliErr.String())
	}
	if len(cliOut.String()) > 2500 {
		t.Fatalf("CLI capped output too large: %d", len(cliOut.String()))
	}
	var cliEnv map[string]any
	if err := json.Unmarshal([]byte(cliOut.String()), &cliEnv); err != nil || cliEnv["truncated"] != true {
		t.Fatalf("CLI cap envelope invalid: err=%v out=%s", err, cliOut.String())
	}
}

func TestSessionNotesCompactDefaultAndFull(t *testing.T) {
	requireSQLite(t)
	workDir := t.TempDir()
	db := filepath.Join(workDir, "opencode.db")
	writeNotesDB(t, db)
	projectsDir := filepath.Join(workDir, "projects")
	rootDir := filepath.Join(projectsDir, noteTestSlug, noteTestRoot)
	var lines []string
	for i := 0; i < 400; i++ {
		lines = append(lines, "line "+strconv.Itoa(i)+" "+strings.Repeat("a", 50))
	}
	writeNoteFile(t, filepath.Join(rootDir, "huge-note.md"), strings.Join(lines, "\n")+"\n")
	ctx := context.Background()
	val, err := sessionNotes(ctx, SessionNotesOptions{
		Action: "read", CallerSessionID: noteTestRoot, Path: "huge-note.md",
		DBPath: db, ProjectsDir: projectsDir, Now: timeMustUTC("2026-12-26T12:00:00Z"),
	})
	if err != nil {
		t.Fatal(err)
	}
	small := val.(SessionNotesReadResult)
	if !small.Truncated || small.BytesRead > defaultNoteMaxBytes || small.Lines > defaultNoteMaxLines {
		t.Fatalf("default note read not compact: %+v", small)
	}
	fullVal, err := sessionNotes(ctx, SessionNotesOptions{
		Action: "read", CallerSessionID: noteTestRoot, Path: "huge-note.md",
		MaxBytes: 64 * 1024, MaxLines: 2000, DBPath: db, ProjectsDir: projectsDir, Now: timeMustUTC("2026-12-26T12:00:00Z"),
	})
	if err != nil {
		t.Fatal(err)
	}
	full := fullVal.(SessionNotesReadResult)
	if full.BytesRead <= small.BytesRead || full.Lines <= small.Lines {
		t.Fatalf("opt-in higher limits did not return more: small=%+v full=%+v", small, full)
	}
}

func TestNotesSearchDefaultBoundedAndOptIn(t *testing.T) {
	if _, err := exec.LookPath("sqlite3"); err != nil {
		t.Skip("sqlite3 CLI not available")
	}
	if err := checkSQLiteFTS5(context.Background()); err != nil {
		t.Skipf("FTS5 unavailable: %v", err)
	}
	dir := t.TempDir()
	repoDir := filepath.Join(dir, "repo")
	if err := os.MkdirAll(repoDir, 0o755); err != nil {
		t.Fatal(err)
	}
	slug, err := openCodeProjectSlug(repoDir)
	if err != nil {
		t.Fatal(err)
	}
	db := filepath.Join(dir, "opencode.db")
	writeSQLiteFixture(t, db, `CREATE TABLE session_v2 (id text PRIMARY KEY, parent_id text, directory text); INSERT INTO session_v2 VALUES ('ses_root','',`+traceSQLString(repoDir)+`);`)
	projectsDir := filepath.Join(dir, "projects")
	for i := 0; i < 30; i++ {
		content := "---\ntitle: Bounded note " + strconv.Itoa(i) + "\nstatus: DONE\ntags: [budget]\n---\n# Note\nboundedterm " + strings.Repeat("detail ", 80) + "\n"
		writeSearchNoteFile(t, filepath.Join(projectsDir, slug, "ses_root", fmt.Sprintf("note-%02d.md", i)), content)
	}
	notesDB := filepath.Join(dir, "notes.db")
	res, err := notesSearch(context.Background(), NotesSearchOptions{
		Query: "boundedterm", CallerSessionID: "ses_root", DBPath: db, NotesDBPath: notesDB, ProjectsDir: projectsDir,
	})
	if err != nil {
		t.Fatal(err)
	}
	if res.Count != defaultNotesSearchLimit || !res.HasMore || !res.Truncated || res.TotalMatched != 30 {
		t.Fatalf("default notes search bounds mismatch: count=%d total=%d hasMore=%v truncated=%v", res.Count, res.TotalMatched, res.HasMore, res.Truncated)
	}
	for _, hit := range res.Results {
		if len([]rune(strings.TrimSuffix(hit.Snippet, "…"))) > defaultNotesSnippet {
			t.Fatalf("default snippet over cap: %q", hit.Snippet)
		}
	}
	data, _ := json.Marshal(res)
	if len(data) >= defaultMaxOutputChars {
		t.Fatalf("default notes search output %d exceeds budget", len(data))
	}
	optIn, err := notesSearch(context.Background(), NotesSearchOptions{
		Query: "boundedterm", CallerSessionID: "ses_root", Limit: 50, MaxSnippetChars: 800,
		DBPath: db, NotesDBPath: notesDB, ProjectsDir: projectsDir,
	})
	if err != nil {
		t.Fatal(err)
	}
	if optIn.Count != 30 || optIn.HasMore || optIn.Truncated {
		t.Fatalf("opt-in notes search limits mismatch: count=%d hasMore=%v", optIn.Count, optIn.HasMore)
	}
}

func TestProjectAffectedCappedLists(t *testing.T) {
	res := AffectedResult{
		Files:            make([]FileMapping, 60),
		AffectedProjects: make([]AffectedProject, 60),
		AffectedTests:    make([]AffectedTest, 60),
	}
	for i := range res.Files {
		res.Files[i] = FileMapping{File: "f" + strconv.Itoa(i)}
		res.AffectedProjects[i] = AffectedProject{Name: "P" + strconv.Itoa(i)}
		res.AffectedTests[i] = AffectedTest{Name: "T" + strconv.Itoa(i)}
	}
	capped := capAffectedResult(res, 0)
	if len(capped.Files) != defaultAffectedLimit || len(capped.AffectedProjects) != defaultAffectedLimit || len(capped.AffectedTests) != defaultAffectedLimit {
		t.Fatalf("affected lists not capped: files=%d projects=%d tests=%d", len(capped.Files), len(capped.AffectedProjects), len(capped.AffectedTests))
	}
	if capped.AffectedProjectsTotal != 60 || capped.AffectedTestsTotal != 60 || capped.FilesTotal != 60 || !capped.Truncated || !capped.HasMore {
		t.Fatalf("affected cap metadata mismatch: %+v", capped)
	}
	all := capAffectedResult(res, maxAffectedLimit)
	if len(all.AffectedProjects) != 60 || all.Truncated || all.HasMore {
		t.Fatalf("higher limit should return all: len=%d truncated=%v", len(all.AffectedProjects), all.Truncated)
	}
}
