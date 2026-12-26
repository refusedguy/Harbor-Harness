package main

import (
	"context"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

func writeSearchNoteFile(t *testing.T, path, content string) {
	t.Helper()
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(path, []byte(content), 0o644); err != nil {
		t.Fatal(err)
	}
}

func TestParseNoteMarkdownFormats(t *testing.T) {
	mod := timeMustUTC("2026-12-26T12:00:00Z")
	parsed, err := parseNoteMarkdown("---\ntitle: \"Panel trace\"\nstatus: READY_FOR_MERGE\ntags: [ui, panels]\nupdated: 2026-12-26\n---\n# Ignored heading\nbody text\n", "x.md", mod)
	if err != nil {
		t.Fatalf("valid frontmatter rejected: %v", err)
	}
	if parsed.Title != "Panel trace" || parsed.Status != "READY_FOR_MERGE" || strings.Join(parsed.Tags, ",") != "panels,ui" || parsed.Updated != "2026-12-26" {
		t.Fatalf("frontmatter mismatch: %+v", parsed)
	}
	if !strings.Contains(parsed.Content, "body text") || strings.Contains(parsed.Content, "Panel trace") {
		t.Fatalf("frontmatter body mismatch: %q", parsed.Content)
	}
	fallback, err := parseNoteMarkdown("# Fallback title\ncontent\n", "file.md", mod)
	if err != nil || fallback.Title != "Fallback title" || fallback.Content != "# Fallback title\ncontent\n" || fallback.Updated != "2026-12-26T12:00:00Z" {
		t.Fatalf("fallback parse mismatch: %+v err=%v", fallback, err)
	}
	badCases := []struct {
		name string
		raw  string
		want string
	}{
		{"missing close", "---\ntitle: x\nbody", "missing closing"},
		{"bad line", "---\ntitle: x\nnot-a-pair\n---\nbody", "expected key: value"},
		{"unknown key", "---\nowner: x\n---\nbody", "unknown key"},
		{"duplicate", "---\ntitle: a\ntitle: b\n---\nbody", "duplicate key"},
		{"bad tags", "---\ntags: [a, b\n---\nbody", "malformed tags"},
		{"bad tag char", "---\ntags: [ok, bad$tag]\n---\nbody", "invalid tag"},
		{"bad updated", "---\nupdated: yesterday\n---\nbody", "invalid updated"},
		{"empty title", "---\ntitle: \"\"\n---\nbody", "title is empty"},
	}
	for _, c := range badCases {
		if _, err := parseNoteMarkdown(c.raw, "x.md", mod); err == nil || !strings.Contains(err.Error(), c.want) {
			t.Fatalf("%s: got err %v want containing %q", c.name, err, c.want)
		}
	}
}

func timeMustUTC(s string) (t time.Time) {
	parsed, err := time.Parse(time.RFC3339, s)
	if err != nil {
		panic(err)
	}
	return parsed
}

func TestNotesSearchSyncIdempotencyUpdateDeleteFTSAndScope(t *testing.T) {
	if _, err := exec.LookPath("sqlite3"); err != nil {
		t.Skip("sqlite3 CLI not available")
	}
	if err := checkSQLiteFTS5(context.Background()); err != nil {
		t.Skipf("FTS5 unavailable: %v", err)
	}
	dir := t.TempDir()
	repoDir := filepath.Join(dir, "repo-one")
	otherDir := filepath.Join(dir, "repo-two")
	if err := os.MkdirAll(repoDir, 0o755); err != nil {
		t.Fatal(err)
	}
	if err := os.MkdirAll(otherDir, 0o755); err != nil {
		t.Fatal(err)
	}
	slug1, err := openCodeProjectSlug(repoDir)
	if err != nil {
		t.Fatal(err)
	}
	slug2, err := openCodeProjectSlug(otherDir)
	if err != nil {
		t.Fatal(err)
	}
	db := filepath.Join(dir, "opencode.db")
	writeSQLiteFixture(t, db, `
CREATE TABLE session_v2 (id text PRIMARY KEY, parent_id text, title text, directory text, time_created integer, time_updated integer);
INSERT INTO session_v2 VALUES ('ses_root','','Root',`+traceSQLString(repoDir)+`,0,1000);
INSERT INTO session_v2 VALUES ('ses_c1','ses_root','Child one',`+traceSQLString(repoDir)+`,0,1000);
INSERT INTO session_v2 VALUES ('ses_c2','ses_root','Child two',`+traceSQLString(repoDir)+`,0,1000);
INSERT INTO session_v2 VALUES ('ses_other','','Other',`+traceSQLString(otherDir)+`,0,1000);
`)
	projectsDir := filepath.Join(dir, "projects")
	rootDir := filepath.Join(projectsDir, slug1, "ses_root")
	writeSearchNoteFile(t, filepath.Join(rootDir, "notes.md"), "---\ntitle: Root notes\nstatus: DONE\ntags: [trace, root]\nupdated: 2026-12-26\n---\n# Root\nphase breakdown alpha token=supersecretvalue\n")
	writeSearchNoteFile(t, filepath.Join(rootDir, "ses_c1", "report.md"), "---\ntitle: Child report\nstatus: READY_FOR_MERGE\ntags: [ui, panels]\nupdated: 2026-12-26\n---\n# Child\npanel interaction alpha\n")
	writeSearchNoteFile(t, filepath.Join(rootDir, "ses_c2", "notes.md"), "# Child two\nunique beta content\n")
	writeSearchNoteFile(t, filepath.Join(rootDir, "rank-a.md"), "---\ntitle: Ranking Term\ntags: [rank]\n---\nrankingterm rankingterm rankingterm repeated\n")
	writeSearchNoteFile(t, filepath.Join(rootDir, "rank-b.md"), "---\ntitle: Other note\ntags: [rank]\n---\nrankingterm once\n")
	writeSearchNoteFile(t, filepath.Join(rootDir, "bad.md"), "---\ntitle: broken\nthis is not valid frontmatter\n")
	writeSearchNoteFile(t, filepath.Join(projectsDir, slug2, "ses_other", "notes.md"), "# Other project\nalpha in other project\n")
	notesDB := filepath.Join(dir, "cache", "notes.db")
	opts := NotesSearchOptions{
		Query: "alpha", CallerSessionID: "ses_root", Limit: 10, MaxSnippetChars: 80,
		DBPath: db, NotesDBPath: notesDB, ProjectsDir: projectsDir,
	}
	res, err := notesSearch(context.Background(), opts)
	if err != nil {
		t.Fatalf("notesSearch: %v", err)
	}
	if res.Scope != "caller_tree" || res.ProjectSlug != slug1 || res.RootSessionID != "ses_root" {
		t.Fatalf("scope metadata mismatch: %+v", res)
	}
	if res.Sync.Scanned != 6 || res.Sync.Inserted != 5 || res.Sync.Skipped != 1 || res.Sync.Removed != 0 {
		t.Fatalf("first sync mismatch: %+v", res.Sync)
	}
	if len(res.Diagnostics) != 1 || !strings.Contains(res.Diagnostics[0], "bad.md") || !strings.Contains(res.Diagnostics[0], "malformed frontmatter") {
		t.Fatalf("expected malformed diagnostic for bad.md, got %v", res.Diagnostics)
	}
	if res.TotalMatched != 2 || res.Count != 2 {
		t.Fatalf("root alpha results mismatch: total=%d count=%d results=%+v", res.TotalMatched, res.Count, res.Results)
	}
	for _, hit := range res.Results {
		if hit.Project != slug1 || hit.RootSessionID != "ses_root" {
			t.Fatalf("scope leak: %+v", hit)
		}
		if hit.Project == slug2 || hit.SessionID == "ses_other" {
			t.Fatalf("cross-project leak: %+v", hit)
		}
		if len([]rune(strings.TrimSuffix(hit.Snippet, "…"))) > 80 {
			t.Fatalf("snippet over cap: %q", hit.Snippet)
		}
		if strings.Contains(hit.Snippet, "supersecretvalue") {
			t.Fatalf("snippet leaked secret: %q", hit.Snippet)
		}
	}
	foundSecretRedacted := false
	for _, hit := range res.Results {
		if hit.Topic == "notes.md" && strings.Contains(hit.Snippet, "***") {
			foundSecretRedacted = true
		}
	}
	if !foundSecretRedacted {
		t.Fatalf("expected redacted secret snippet: %+v", res.Results)
	}

	// Idempotent second run.
	idem, err := notesSearch(context.Background(), opts)
	if err != nil {
		t.Fatal(err)
	}
	if idem.Sync.Inserted != 0 || idem.Sync.Updated != 0 || idem.Sync.Unchanged != 5 || idem.Sync.Removed != 0 {
		t.Fatalf("sync not idempotent: %+v", idem.Sync)
	}

	// Subagent scope sees only own folder.
	sub, err := notesSearch(context.Background(), NotesSearchOptions{
		Query: "alpha", CallerSessionID: "ses_c1", Limit: 10, DBPath: db, NotesDBPath: notesDB, ProjectsDir: projectsDir,
	})
	if err != nil {
		t.Fatalf("subagent search: %v", err)
	}
	if sub.Scope != "caller_session" || sub.Count != 1 || sub.Results[0].SessionID != "ses_c1" || sub.Results[0].Topic != "report.md" {
		t.Fatalf("subagent scope mismatch: %+v", sub)
	}
	// Root filter for child session allowed.
	filtered, err := notesSearch(context.Background(), NotesSearchOptions{
		Query: "beta", CallerSessionID: "ses_root", SessionFilter: "ses_c2", Limit: 10, DBPath: db, NotesDBPath: notesDB, ProjectsDir: projectsDir,
	})
	if err != nil || filtered.Count != 1 || filtered.Results[0].SessionID != "ses_c2" {
		t.Fatalf("session filter: err=%v res=%+v", err, filtered)
	}
	// Status and tag filters.
	byStatus, err := notesSearch(context.Background(), NotesSearchOptions{
		Query: "alpha", CallerSessionID: "ses_root", StatusFilter: "ready_for_merge", TagFilter: "panels", Limit: 10, DBPath: db, NotesDBPath: notesDB, ProjectsDir: projectsDir,
	})
	if err != nil || byStatus.Count != 1 || byStatus.Results[0].SessionID != "ses_c1" || byStatus.Results[0].Topic != "report.md" {
		t.Fatalf("status/tag filter mismatch: err=%v res=%+v", err, byStatus.Results)
	}
	// Root cannot access other session tree without allProjects.
	if _, err := notesSearch(context.Background(), NotesSearchOptions{
		CallerSessionID: "ses_root", SessionFilter: "ses_other", Limit: 5, DBPath: db, NotesDBPath: notesDB, ProjectsDir: projectsDir,
	}); err == nil || !strings.Contains(err.Error(), "access denied") {
		t.Fatalf("expected session access denial, got %v", err)
	}
	if _, err := notesSearch(context.Background(), NotesSearchOptions{
		CallerSessionID: "ses_root", ProjectFilter: slug2, Limit: 5, DBPath: db, NotesDBPath: notesDB, ProjectsDir: projectsDir,
	}); err == nil || !strings.Contains(err.Error(), "access denied") {
		t.Fatalf("expected project access denial, got %v", err)
	}
	// Subagent cannot filter outside own session.
	if _, err := notesSearch(context.Background(), NotesSearchOptions{
		CallerSessionID: "ses_c1", SessionFilter: "ses_c2", Limit: 5, DBPath: db, NotesDBPath: notesDB, ProjectsDir: projectsDir,
	}); err == nil || !strings.Contains(err.Error(), "access denied") {
		t.Fatalf("expected subagent session access denial, got %v", err)
	}
	// Explicit allProjects opt-in can search other project slugs.
	all, err := notesSearch(context.Background(), NotesSearchOptions{
		Query: "alpha", AllProjects: true, Limit: 10, DBPath: db, NotesDBPath: notesDB, ProjectsDir: projectsDir,
	})
	if err != nil {
		t.Fatalf("all projects search: %v", err)
	}
	sawOther := false
	for _, hit := range all.Results {
		if hit.Project == slug2 && hit.RootSessionID == "ses_other" {
			sawOther = true
		}
	}
	if all.Scope != "all_projects" || !sawOther {
		t.Fatalf("allProjects did not include other project: scope=%s results=%+v", all.Scope, all.Results)
	}

	// FTS ranking: note with term in title and repeated in content ranks first.
	ranked, err := notesSearch(context.Background(), NotesSearchOptions{
		Query: "rankingterm", CallerSessionID: "ses_root", Limit: 10, DBPath: db, NotesDBPath: notesDB, ProjectsDir: projectsDir,
	})
	if err != nil || ranked.Count != 2 || ranked.Results[0].Topic != "rank-a.md" {
		t.Fatalf("FTS ranking mismatch: err=%v res=%+v", err, ranked.Results)
	}
	if ranked.Results[0].Score <= ranked.Results[1].Score {
		t.Fatalf("expected higher score first: %+v", ranked.Results)
	}

	// Update and delete propagation.
	writeSearchNoteFile(t, filepath.Join(rootDir, "notes.md"), "---\ntitle: Root notes updated\nstatus: DONE\ntags: [trace, root]\nupdated: 2026-12-27\n---\n# Root\nphase breakdown alpha updatedterm\n")
	if err := os.Remove(filepath.Join(rootDir, "ses_c1", "report.md")); err != nil {
		t.Fatal(err)
	}
	updated, err := notesSearch(context.Background(), NotesSearchOptions{
		Query: "updatedterm", CallerSessionID: "ses_root", Limit: 10, DBPath: db, NotesDBPath: notesDB, ProjectsDir: projectsDir,
	})
	if err != nil {
		t.Fatal(err)
	}
	if updated.Sync.Updated != 1 || updated.Sync.Removed != 1 || updated.Sync.Unchanged == 0 {
		t.Fatalf("update/delete sync mismatch: %+v", updated.Sync)
	}
	if updated.Count != 1 || updated.Results[0].Title != "Root notes updated" {
		t.Fatalf("updated search mismatch: %+v", updated.Results)
	}
	gone, err := notesSearch(context.Background(), NotesSearchOptions{
		Query: "alpha", CallerSessionID: "ses_c1", Limit: 10, DBPath: db, NotesDBPath: notesDB, ProjectsDir: projectsDir,
	})
	if err != nil || gone.Count != 0 {
		t.Fatalf("deleted note still searchable: err=%v count=%d", err, gone.Count)
	}
	// Rebuild refreshes scope rows.
	rebuilt, err := notesSearch(context.Background(), NotesSearchOptions{
		CallerSessionID: "ses_root", Rebuild: true, Limit: 20, DBPath: db, NotesDBPath: notesDB, ProjectsDir: projectsDir,
	})
	if err != nil {
		t.Fatal(err)
	}
	if !rebuilt.Sync.Rebuilt || rebuilt.Sync.Inserted == 0 || rebuilt.Sync.Unchanged != 0 || rebuilt.Count == 0 {
		t.Fatalf("rebuild mismatch: %+v count=%d", rebuilt.Sync, rebuilt.Count)
	}
}

func TestNotesSearchCLIErrorsAndDefaults(t *testing.T) {
	var out, errOut strings.Builder
	code := run([]string{"notes-search", "--tag", "bad$tag", "--session-id", "x"}, strings.NewReader(""), &out, &errOut)
	if code != 2 || !strings.Contains(errOut.String(), "invalid tag filter") {
		t.Fatalf("invalid tag should exit 2: code=%d err=%s", code, errOut.String())
	}
	out.Reset()
	errOut.Reset()
	code = run([]string{"notes-search", "--query", "x"}, strings.NewReader(""), &out, &errOut)
	if code != 2 || !strings.Contains(errOut.String(), "caller session id is required") {
		t.Fatalf("missing caller should exit 2: code=%d err=%s", code, errOut.String())
	}
}
