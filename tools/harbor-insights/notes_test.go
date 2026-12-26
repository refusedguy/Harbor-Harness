package main

import (
	"bytes"
	"context"
	"encoding/json"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

const (
	noteTestRoot    = "ses_root"
	noteTestChild   = "ses_child"
	noteTestGrand   = "ses_grand"
	noteTestSibling = "ses_sibling"
	noteTestOther   = "ses_other"
	noteTestEmpty   = "ses_empty"
	noteTestSlug    = "repo__project"
)

func requireSQLite(t *testing.T) {
	t.Helper()
	if _, err := exec.LookPath("sqlite3"); err != nil {
		t.Skip("sqlite3 CLI not available")
	}
}

func writeNotesDB(t *testing.T, db string) {
	t.Helper()
	requireSQLite(t)
	writeSQLiteFixture(t, db, `
CREATE TABLE session_v2 (id text PRIMARY KEY, parent_id text, directory text);
INSERT INTO session_v2 VALUES ('`+noteTestRoot+`','','/repo/project');
INSERT INTO session_v2 VALUES ('`+noteTestChild+`','`+noteTestRoot+`','/repo/project');
INSERT INTO session_v2 VALUES ('`+noteTestGrand+`','`+noteTestChild+`','/repo/project');
INSERT INTO session_v2 VALUES ('`+noteTestSibling+`','`+noteTestRoot+`','/repo/project');
INSERT INTO session_v2 VALUES ('`+noteTestOther+`','','/repo/project');
INSERT INTO session_v2 VALUES ('`+noteTestEmpty+`','','/repo/project');
`)
}

func writeNoteFile(t *testing.T, path, content string) {
	t.Helper()
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(path, []byte(content), 0o644); err != nil {
		t.Fatal(err)
	}
}

func setupNotesStore(t *testing.T, projectsDir string) (rootDir string) {
	t.Helper()
	rootDir = filepath.Join(projectsDir, noteTestSlug, noteTestRoot)
	writeNoteFile(t, filepath.Join(rootDir, "notes.md"), "root notes\n")
	writeNoteFile(t, filepath.Join(rootDir, "plan", "task.md"), "plan content\n")
	writeNoteFile(t, filepath.Join(rootDir, noteTestChild, "report.md"), "child report\n")
	writeNoteFile(t, filepath.Join(rootDir, noteTestGrand, "report.md"), "grand report\n")
	writeNoteFile(t, filepath.Join(rootDir, noteTestSibling, "secret.md"), "sibling secret\n")
	writeNoteFile(t, filepath.Join(projectsDir, noteTestSlug, noteTestOther, "secret.md"), "other root secret\n")
	writeNoteFile(t, filepath.Join(projectsDir, "other__slug", noteTestRoot, "secret.md"), "other project secret\n")
	outside := filepath.Join(filepath.Dir(projectsDir), "outside-secret.txt")
	writeNoteFile(t, outside, "OUTSIDE_SECRET\n")
	if err := os.Symlink(outside, filepath.Join(rootDir, "escape.md")); err != nil {
		t.Fatalf("create escape symlink: %v", err)
	}
	tmp := []string{
		"token=supersecretvalue",
		"Authorization: Bearer abcdefghijklmnopqrstuvwxyz",
		"curl --token flagsecret https://example/x?access_token=querysecret",
		"-----BEGIN PRIVATE KEY-----\nKEYDATA\n-----END PRIVATE KEY-----",
	}
	for i := 0; i < 30; i++ {
		tmp = append(tmp, "line "+strings.Repeat("z", 40)+"\n")
	}
	writeNoteFile(t, filepath.Join(rootDir, "big.md"), strings.Join(tmp, "\n"))
	return rootDir
}

func listNotePaths(res SessionNotesListResult) map[string]bool {
	out := map[string]bool{}
	for _, f := range res.Files {
		out[f.Path] = true
	}
	return out
}

func TestSessionNotesRootAndSubagentAccess(t *testing.T) {
	requireSQLite(t)
	workDir := t.TempDir()
	db := filepath.Join(workDir, "opencode.db")
	writeNotesDB(t, db)
	projectsDir := filepath.Join(workDir, "projects")
	rootDir := setupNotesStore(t, projectsDir)
	now := time.Date(2026, 12, 26, 12, 0, 0, 0, time.UTC)
	ctx := context.Background()

	rootListValue, err := sessionNotes(ctx, SessionNotesOptions{
		Action: "list", CallerSessionID: noteTestRoot, DBPath: db, ProjectsDir: projectsDir, Now: now,
	})
	if err != nil {
		t.Fatalf("root list: %v", err)
	}
	rootList, ok := rootListValue.(SessionNotesListResult)
	if !ok {
		t.Fatalf("root list type: %T", rootListValue)
	}
	if rootList.CallerSessionID != noteTestRoot || rootList.RootSessionID != noteTestRoot || rootList.ProjectSlug != noteTestSlug {
		t.Fatalf("root list identity mismatch: %+v", rootList)
	}
	if filepath.Clean(rootList.RootPath) != filepath.Clean(rootDir) {
		t.Fatalf("rootPath=%q want %q", rootList.RootPath, rootDir)
	}
	paths := listNotePaths(rootList)
	for _, want := range []string{"notes.md", "plan/task.md", noteTestChild + "/report.md", noteTestGrand + "/report.md", noteTestSibling + "/secret.md"} {
		if !paths[want] {
			t.Fatalf("root list missing %q: %v", want, paths)
		}
	}
	for _, forbidden := range []string{"escape.md", noteTestOther + "/secret.md"} {
		if paths[forbidden] {
			t.Fatalf("root list exposed forbidden %q: %v", forbidden, paths)
		}
	}
	if rootList.Truncated || rootList.Count != 6 {
		t.Fatalf("unexpected root list count/truncated: count=%d truncated=%v", rootList.Count, rootList.Truncated)
	}
	if len(rootList.Notes) == 0 || !strings.Contains(strings.Join(rootList.Notes, " "), "symlink") {
		t.Fatalf("expected symlink skip note, got %v", rootList.Notes)
	}

	readValue, err := sessionNotes(ctx, SessionNotesOptions{
		Action: "read", CallerSessionID: noteTestRoot, Path: noteTestChild + "/report.md",
		DBPath: db, ProjectsDir: projectsDir, Now: now,
	})
	if err != nil {
		t.Fatalf("root read child: %v", err)
	}
	readRes := readValue.(SessionNotesReadResult)
	if readRes.Content != "child report\n" || readRes.RootSessionID != noteTestRoot {
		t.Fatalf("unexpected root read result: %+v", readRes)
	}

	for _, badPath := range []string{"../" + noteTestOther + "/secret.md", "/etc/passwd", "plan/../../x", "escape.md"} {
		val, err := sessionNotes(ctx, SessionNotesOptions{
			Action: "read", CallerSessionID: noteTestRoot, Path: badPath,
			DBPath: db, ProjectsDir: projectsDir, Now: now,
		})
		if err == nil {
			t.Fatalf("root read %q should be denied: %+v", badPath, val)
		}
		if strings.Contains(err.Error(), "OUTSIDE_SECRET") || strings.Contains(err.Error(), "other root secret") {
			t.Fatalf("denied read leaked content: %v", err)
		}
		if res, ok := val.(SessionNotesReadResult); ok && strings.Contains(res.Content, "OUTSIDE_SECRET") {
			t.Fatalf("denied read returned outside content: %+v", res)
		}
	}

	childListValue, err := sessionNotes(ctx, SessionNotesOptions{
		Action: "list", CallerSessionID: noteTestChild, DBPath: db, ProjectsDir: projectsDir, Now: now,
	})
	if err != nil {
		t.Fatalf("child list: %v", err)
	}
	childList := childListValue.(SessionNotesListResult)
	if childList.RootSessionID != noteTestRoot || childList.CallerSessionID != noteTestChild {
		t.Fatalf("child identity mismatch: %+v", childList)
	}
	if filepath.Clean(childList.RootPath) != filepath.Join(rootDir, noteTestChild) {
		t.Fatalf("child rootPath=%q", childList.RootPath)
	}
	childPaths := listNotePaths(childList)
	if len(childPaths) != 1 || !childPaths["report.md"] {
		t.Fatalf("child should list only own folder: %v", childPaths)
	}
	childReadValue, err := sessionNotes(ctx, SessionNotesOptions{
		Action: "read", CallerSessionID: noteTestChild, Path: "report.md",
		DBPath: db, ProjectsDir: projectsDir, Now: now,
	})
	if err != nil || childReadValue.(SessionNotesReadResult).Content != "child report\n" {
		t.Fatalf("child own read failed: err=%v val=%+v", err, childReadValue)
	}
	for _, badPath := range []string{"../notes.md", "../" + noteTestSibling + "/secret.md", "../../" + noteTestOther + "/secret.md", "notes.md"} {
		val, err := sessionNotes(ctx, SessionNotesOptions{
			Action: "read", CallerSessionID: noteTestChild, Path: badPath,
			DBPath: db, ProjectsDir: projectsDir, Now: now,
		})
		if err == nil {
			t.Fatalf("child read %q should be denied: %+v", badPath, val)
		}
		if res, ok := val.(SessionNotesReadResult); ok && strings.Contains(res.Content, "root notes") {
			t.Fatalf("child read %q leaked root notes", badPath)
		}
	}

	grandListValue, err := sessionNotes(ctx, SessionNotesOptions{
		Action: "list", CallerSessionID: noteTestGrand, DBPath: db, ProjectsDir: projectsDir, Now: now,
	})
	if err != nil {
		t.Fatalf("grandchild list: %v", err)
	}
	grandList := grandListValue.(SessionNotesListResult)
	if grandList.RootSessionID != noteTestRoot || filepath.Clean(grandList.RootPath) != filepath.Join(rootDir, noteTestGrand) {
		t.Fatalf("grandchild identity/root mismatch: %+v", grandList)
	}
	if paths := listNotePaths(grandList); len(paths) != 1 || !paths["report.md"] {
		t.Fatalf("grandchild list mismatch: %v", paths)
	}

	otherListValue, err := sessionNotes(ctx, SessionNotesOptions{
		Action: "list", CallerSessionID: noteTestOther, DBPath: db, ProjectsDir: projectsDir, Now: now,
	})
	if err != nil {
		t.Fatalf("other root list: %v", err)
	}
	otherList := otherListValue.(SessionNotesListResult)
	if otherList.RootSessionID != noteTestOther || listNotePaths(otherList)["../"+noteTestRoot+"/notes.md"] {
		t.Fatalf("other root list mismatch: %+v", otherList)
	}
	if _, err := sessionNotes(ctx, SessionNotesOptions{
		Action: "read", CallerSessionID: noteTestOther, Path: "../" + noteTestRoot + "/notes.md",
		DBPath: db, ProjectsDir: projectsDir, Now: now,
	}); err == nil {
		t.Fatalf("other root read across traversal should be denied")
	}

	emptyListValue, err := sessionNotes(ctx, SessionNotesOptions{
		Action: "list", CallerSessionID: noteTestEmpty, DBPath: db, ProjectsDir: projectsDir, Now: now,
	})
	if err != nil {
		t.Fatalf("empty session list: %v", err)
	}
	emptyList := emptyListValue.(SessionNotesListResult)
	if len(emptyList.Files) != 0 || !strings.Contains(strings.Join(emptyList.Notes, " "), "does not exist yet") {
		t.Fatalf("empty session list mismatch: %+v", emptyList)
	}

	bigValue, err := sessionNotes(ctx, SessionNotesOptions{
		Action: "read", CallerSessionID: noteTestRoot, Path: "big.md",
		MaxBytes: 500, MaxLines: 6, DBPath: db, ProjectsDir: projectsDir, Now: now,
	})
	if err != nil {
		t.Fatalf("read big: %v", err)
	}
	big := bigValue.(SessionNotesReadResult)
	if !big.Truncated || big.BytesRead > 500 || big.Lines > 6 || big.SizeBytes <= 500 {
		t.Fatalf("big read bounds mismatch: %+v", big)
	}
	for _, leak := range []string{"supersecretvalue", "abcdefghijklmnopqrstuvwxyz", "flagsecret", "querysecret", "PRIVATE KEY", "KEYDATA"} {
		if strings.Contains(big.Content, leak) {
			t.Fatalf("note content leaked %q: %q", leak, big.Content)
		}
	}
	if !strings.Contains(big.Content, "***") {
		t.Fatalf("note content not redacted: %q", big.Content)
	}

	if _, err := sessionNotes(ctx, SessionNotesOptions{
		Action: "delete", CallerSessionID: noteTestRoot, DBPath: db, ProjectsDir: projectsDir, Now: now,
	}); err == nil || !strings.Contains(err.Error(), "not supported") {
		t.Fatalf("unsupported action should error: %v", err)
	}
	if _, err := sessionNotes(ctx, SessionNotesOptions{
		Action: "read", CallerSessionID: noteTestRoot, DBPath: db, ProjectsDir: projectsDir, Now: now,
	}); err == nil {
		t.Fatalf("read without path should error")
	}
}

func TestCleanNoteRelPath(t *testing.T) {
	valid := map[string]string{
		"":             "",
		".":            "",
		"notes.md":     "notes.md",
		"./notes.md":   "notes.md",
		"a//b/c.md":    "a/b/c.md",
		"dir/notes.md": "dir/notes.md",
	}
	for in, want := range valid {
		got, err := cleanNoteRelPath(in)
		if err != nil || got != want {
			t.Fatalf("cleanNoteRelPath(%q) = %q,%v want %q", in, got, err, want)
		}
	}
	for _, bad := range []string{"../x", "a/../b", "/abs", "a\\b", "a\x00b", ".."} {
		if got, err := cleanNoteRelPath(bad); err == nil {
			t.Fatalf("cleanNoteRelPath(%q) should fail, got %q", bad, got)
		}
	}
}

func TestSessionNotesFallbackWithoutDB(t *testing.T) {
	if _, err := exec.LookPath("git"); err != nil {
		t.Skip("git CLI not available")
	}
	repo, _, _, _ := createWorktreeFixture(t)
	t.Setenv("HARBOR_REPO_ROOT", repo)
	resolvedRepo, err := resolveRepoRoot(context.Background(), repo)
	if err != nil {
		t.Fatalf("resolve repo root: %v", err)
	}
	slug, err := openCodeProjectSlug(resolvedRepo)
	if err != nil {
		t.Fatalf("slug: %v", err)
	}
	workDir := t.TempDir()
	projectsDir := filepath.Join(workDir, "projects")
	writeNoteFile(t, filepath.Join(projectsDir, slug, "ses_standalone", "notes.md"), "standalone note\n")
	val, err := sessionNotes(context.Background(), SessionNotesOptions{
		Action: "list", CallerSessionID: "ses_standalone",
		DBPath: filepath.Join(workDir, "missing.db"), ProjectsDir: projectsDir,
	})
	if err != nil {
		t.Fatalf("fallback list: %v", err)
	}
	list := val.(SessionNotesListResult)
	if list.ProjectSlug != slug || list.RootSessionID != "ses_standalone" || !listNotePaths(list)["notes.md"] {
		t.Fatalf("fallback list mismatch: %+v", list)
	}
	if len(list.Notes) == 0 {
		t.Fatalf("expected fallback lookup note")
	}
	readVal, err := sessionNotes(context.Background(), SessionNotesOptions{
		Action: "read", CallerSessionID: "ses_standalone", Path: "notes.md",
		DBPath: filepath.Join(workDir, "missing.db"), ProjectsDir: projectsDir,
	})
	if err != nil || !strings.Contains(readVal.(SessionNotesReadResult).Content, "standalone note") {
		t.Fatalf("fallback read: err=%v val=%+v", err, readVal)
	}
}

func TestSessionNotesMCPMetaAndCLI(t *testing.T) {
	requireSQLite(t)
	workDir := t.TempDir()
	homeDir := filepath.Join(workDir, "home")
	t.Setenv("HOME", homeDir)
	storeDir := filepath.Join(homeDir, ".local", "share", "opencode", "projects")
	rootDir := setupNotesStore(t, storeDir)
	db := filepath.Join(workDir, "opencode.db")
	writeNotesDB(t, db)

	metaParams := map[string]any{
		"name":      "session_notes",
		"arguments": map[string]any{"action": "list", "sessionId": noteTestChild},
		"_meta":     map[string]any{sessionNotesMetaKey: noteTestRoot},
	}
	input := rpcLine(t, "tools/call", 1, metaParams)
	var out bytes.Buffer
	if err := serveMCP(context.Background(), strings.NewReader(input), &out, EnvConfig{DBPath: db}); err != nil {
		t.Fatalf("serveMCP meta: %v", err)
	}
	responses := parseResponses(t, out.String())
	callResult := responses[0]["result"].(map[string]any)
	if _, isErr := callResult["isError"]; isErr {
		t.Fatalf("session_notes meta call failed: %v", callResult)
	}
	content := callResult["content"].([]any)[0].(map[string]any)["text"].(string)
	var metaList SessionNotesListResult
	if err := json.Unmarshal([]byte(content), &metaList); err != nil {
		t.Fatalf("decode meta list: %v", err)
	}
	if metaList.CallerSessionID != noteTestRoot || metaList.RootSessionID != noteTestRoot || filepath.Clean(metaList.RootPath) != filepath.Clean(rootDir) {
		t.Fatalf("MCP _meta caller did not win over explicit sessionId: %+v", metaList)
	}
	if !listNotePaths(metaList)["notes.md"] {
		t.Fatalf("meta root list missing notes.md: %+v", metaList)
	}

	fallbackInput := rpcLine(t, "tools/call", 2, map[string]any{
		"name":      "session_notes",
		"arguments": map[string]any{"action": "list", "sessionId": noteTestChild},
	})
	out.Reset()
	if err := serveMCP(context.Background(), strings.NewReader(fallbackInput), &out, EnvConfig{DBPath: db}); err != nil {
		t.Fatalf("serveMCP fallback: %v", err)
	}
	fallbackResponses := parseResponses(t, out.String())
	fallbackContent := fallbackResponses[0]["result"].(map[string]any)["content"].([]any)[0].(map[string]any)["text"].(string)
	var fallbackList SessionNotesListResult
	if err := json.Unmarshal([]byte(fallbackContent), &fallbackList); err != nil {
		t.Fatalf("decode fallback list: %v", err)
	}
	if fallbackList.CallerSessionID != noteTestChild || fallbackList.RootSessionID != noteTestRoot {
		t.Fatalf("explicit sessionId fallback mismatch: %+v", fallbackList)
	}
	if paths := listNotePaths(fallbackList); len(paths) != 1 || !paths["report.md"] {
		t.Fatalf("MCP fallback child list mismatch: %v", paths)
	}

	var cliOut, cliErr strings.Builder
	code := run([]string{"notes", "list", "--session-id", noteTestRoot, "--db", db}, strings.NewReader(""), &cliOut, &cliErr)
	if code != 0 {
		t.Fatalf("notes CLI list exit %d: %s", code, cliErr.String())
	}
	var cliList SessionNotesListResult
	if err := json.Unmarshal([]byte(cliOut.String()), &cliList); err != nil {
		t.Fatalf("decode CLI list: %v: %s", err, cliOut.String())
	}
	if cliList.CallerSessionID != noteTestRoot || !listNotePaths(cliList)["notes.md"] {
		t.Fatalf("unexpected CLI list: %+v", cliList)
	}
	cliOut.Reset()
	cliErr.Reset()
	code = run([]string{"notes", "read", "--session-id", noteTestChild, "--path", "report.md", "--db", db}, strings.NewReader(""), &cliOut, &cliErr)
	if code != 0 {
		t.Fatalf("notes CLI read exit %d: %s", code, cliErr.String())
	}
	var cliRead SessionNotesReadResult
	if err := json.Unmarshal([]byte(cliOut.String()), &cliRead); err != nil {
		t.Fatalf("decode CLI read: %v", err)
	}
	if cliRead.Content != "child report\n" {
		t.Fatalf("unexpected CLI read content: %+v", cliRead)
	}
	cliOut.Reset()
	cliErr.Reset()
	code = run([]string{"notes", "read", "--session-id", noteTestChild, "--path", "../notes.md", "--db", db}, strings.NewReader(""), &cliOut, &cliErr)
	if code != 2 || !strings.Contains(cliErr.String(), "traversal") {
		t.Fatalf("CLI traversal should exit 2: code=%d err=%s", code, cliErr.String())
	}
	cliOut.Reset()
	cliErr.Reset()
	code = run([]string{"notes", "list"}, strings.NewReader(""), &cliOut, &cliErr)
	if code != 2 || !strings.Contains(cliErr.String(), "caller session id is required") {
		t.Fatalf("CLI missing session should exit 2: code=%d err=%s", code, cliErr.String())
	}
}
