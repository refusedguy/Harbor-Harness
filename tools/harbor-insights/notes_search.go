package main

import (
	"bytes"
	"context"
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"regexp"
	"sort"
	"strconv"
	"strings"
	"time"
	"unicode/utf8"
)

const (
	defaultNotesSearchLimit = 20
	maxNotesSearchLimit     = 100
	defaultNotesSnippet     = 240
	maxNotesSnippet         = 2000
	maxNotesIndexFiles      = 2000
	maxNotesDiagnostics     = 50
)

type NotesSearchFilter struct {
	Query           string `json:"query,omitempty"`
	Project         string `json:"project,omitempty"`
	Session         string `json:"session,omitempty"`
	Topic           string `json:"topic,omitempty"`
	Status          string `json:"status,omitempty"`
	Tag             string `json:"tag,omitempty"`
	Limit           int    `json:"limit"`
	MaxSnippetChars int    `json:"maxSnippetChars"`
	AllProjects     bool   `json:"allProjects"`
	Rebuild         bool   `json:"rebuild"`
}

type NotesSyncSummary struct {
	Scanned   int  `json:"scanned"`
	Inserted  int  `json:"inserted"`
	Updated   int  `json:"updated"`
	Unchanged int  `json:"unchanged"`
	Removed   int  `json:"removed"`
	Skipped   int  `json:"skipped"`
	Rebuilt   bool `json:"rebuilt,omitempty"`
}

type NotesSearchHit struct {
	Project       string   `json:"project"`
	RootSessionID string   `json:"rootSessionId"`
	SessionID     string   `json:"sessionId"`
	Topic         string   `json:"topic"`
	Title         string   `json:"title"`
	Status        string   `json:"status,omitempty"`
	Tags          []string `json:"tags,omitempty"`
	Updated       string   `json:"updated,omitempty"`
	Snippet       string   `json:"snippet,omitempty"`
	Score         float64  `json:"score,omitempty"`
}

type NotesSearchResult struct {
	DBPath          string            `json:"dbPath"`
	ProjectsDir     string            `json:"projectsDir"`
	Filter          NotesSearchFilter `json:"filter"`
	CallerSessionID string            `json:"callerSessionId,omitempty"`
	RootSessionID   string            `json:"rootSessionId,omitempty"`
	ProjectSlug     string            `json:"projectSlug,omitempty"`
	Scope           string            `json:"scope"`
	Sync            NotesSyncSummary  `json:"sync"`
	TotalMatched    int               `json:"totalMatched"`
	Count           int               `json:"count"`
	HasMore         bool              `json:"hasMore"`
	Truncated       bool              `json:"truncated"`
	Results         []NotesSearchHit  `json:"results"`
	Diagnostics     []string          `json:"diagnostics,omitempty"`
	Notes           []string          `json:"notes,omitempty"`
	GeneratedAt     string            `json:"generatedAt"`
}

type NotesSearchOptions struct {
	Query           string
	CallerSessionID string
	ProjectFilter   string
	SessionFilter   string
	TopicFilter     string
	StatusFilter    string
	TagFilter       string
	Limit           int
	MaxSnippetChars int
	AllProjects     bool
	Rebuild         bool
	DBPath          string
	NotesDBPath     string
	ProjectsDir     string
	Now             time.Time
}

type parsedNote struct {
	Title   string
	Status  string
	Tags    []string
	Updated string
	Content string
}

type notesIngress struct {
	AbsPath string
	Project string
	Root    string
	Session string
	Topic   string
}

type notesRecord struct {
	Path    string
	Project string
	Root    string
	Session string
	Topic   string
	Title   string
	Status  string
	Tags    string
	Updated string
	Hash    string
	Content string
}

var (
	notesTitleRE     = regexp.MustCompile(`^#\s+(.+?)\s*#*\s*$`)
	notesKeyRE       = regexp.MustCompile(`^[a-z][a-z0-9_-]*$`)
	notesTagRE       = regexp.MustCompile(`^[A-Za-z0-9][A-Za-z0-9._/-]{0,63}$`)
	notesFrontmatter = map[string]bool{"title": true, "status": true, "tags": true, "updated": true}
	notesAllowedExt  = map[string]bool{".md": true, ".markdown": true}
)

func defaultNotesDB() string {
	if p := strings.TrimSpace(os.Getenv("HARBOR_NOTES_DB")); p != "" {
		return p
	}
	cache := strings.TrimSpace(os.Getenv("XDG_CACHE_HOME"))
	if cache == "" {
		if home, err := os.UserHomeDir(); err == nil && home != "" {
			cache = filepath.Join(home, ".cache")
		} else {
			cache = ".cache"
		}
	}
	return filepath.Join(cache, "harbor-insights", "notes.db")
}

func resolveNotesProjectsDir(raw string) (string, error) {
	if s := strings.TrimSpace(raw); s != "" {
		return s, nil
	}
	if s := strings.TrimSpace(os.Getenv("HARBOR_OPENCODE_PROJECTS_DIR")); s != "" {
		return s, nil
	}
	return defaultOpenCodeProjectsDir()
}

func parseNoteTags(raw string) ([]string, error) {
	s := strings.TrimSpace(raw)
	if s == "" {
		return nil, nil
	}
	if strings.HasPrefix(s, "[") || strings.HasSuffix(s, "]") {
		if !strings.HasPrefix(s, "[") || !strings.HasSuffix(s, "]") {
			return nil, errors.New("malformed tags: expected [a, b] or comma-separated list")
		}
		s = strings.TrimSpace(s[1 : len(s)-1])
	}
	if s == "" {
		return nil, nil
	}
	seen := map[string]bool{}
	out := make([]string, 0)
	for _, part := range strings.Split(s, ",") {
		tag := strings.TrimSpace(part)
		if tag == "" {
			continue
		}
		tag = strings.Trim(tag, `"'`)
		if !notesTagRE.MatchString(tag) {
			return nil, fmt.Errorf("invalid tag %q: use letters, digits, and . _ / -", tag)
		}
		if !seen[tag] {
			seen[tag] = true
			out = append(out, tag)
		}
	}
	if len(out) > 20 {
		return nil, errors.New("too many tags (max 20)")
	}
	sort.Strings(out)
	return out, nil
}

func noteHeadingTitle(raw string) string {
	lines := strings.Split(strings.ReplaceAll(raw, "\r\n", "\n"), "\n")
	if len(lines) > 100 {
		lines = lines[:100]
	}
	for _, line := range lines {
		t := strings.TrimSpace(strings.TrimPrefix(line, "\ufeff"))
		if t == "" {
			continue
		}
		if m := notesTitleRE.FindStringSubmatch(t); len(m) == 2 {
			title := truncateRunes(strings.TrimSpace(m[1]), 200)
			if title != "" {
				return title
			}
		}
	}
	return ""
}

func validateNoteUpdated(raw string) error {
	if _, err := time.Parse("2006-01-02", raw); err == nil {
		return nil
	}
	if _, err := time.Parse(time.RFC3339, raw); err == nil {
		return nil
	}
	if _, err := time.Parse(time.RFC3339Nano, raw); err == nil {
		return nil
	}
	return fmt.Errorf("invalid updated %q: use YYYY-MM-DD or RFC3339", raw)
}

func parseNoteMarkdown(raw string, baseName string, modTime time.Time) (parsedNote, error) {
	if !utf8.ValidString(raw) {
		return parsedNote{}, errors.New("file is not valid UTF-8")
	}
	normalized := strings.ReplaceAll(raw, "\r\n", "\n")
	body := normalized
	title := ""
	status := ""
	var tags []string
	updated := ""
	hasFrontmatter := false
	lines := strings.Split(normalized, "\n")
	if len(lines) > 0 && strings.TrimSpace(strings.TrimPrefix(lines[0], "\ufeff")) == "---" {
		hasFrontmatter = true
		closeIdx := -1
		for i := 1; i < len(lines); i++ {
			if strings.TrimSpace(lines[i]) == "---" {
				closeIdx = i
				break
			}
		}
		if closeIdx < 0 {
			return parsedNote{}, errors.New("malformed frontmatter: missing closing ---")
		}
		seen := map[string]bool{}
		for i := 1; i < closeIdx; i++ {
			line := strings.TrimSpace(lines[i])
			if line == "" || strings.HasPrefix(line, "#") {
				continue
			}
			idx := strings.Index(line, ":")
			if idx <= 0 {
				return parsedNote{}, fmt.Errorf("malformed frontmatter line %d: expected key: value", i+1)
			}
			key := strings.ToLower(strings.TrimSpace(line[:idx]))
			if !notesKeyRE.MatchString(key) || !notesFrontmatter[key] {
				return parsedNote{}, fmt.Errorf("malformed frontmatter: unknown key %q (supported: title, status, tags, updated)", key)
			}
			if seen[key] {
				return parsedNote{}, fmt.Errorf("malformed frontmatter: duplicate key %q", key)
			}
			seen[key] = true
			val := strings.TrimSpace(line[idx+1:])
			if len(val) >= 2 && ((strings.HasPrefix(val, `"`) && strings.HasSuffix(val, `"`)) || (strings.HasPrefix(val, `'`) && strings.HasSuffix(val, `'`))) {
				val = val[1 : len(val)-1]
			}
			switch key {
			case "title":
				if strings.TrimSpace(val) == "" {
					return parsedNote{}, errors.New("malformed frontmatter: title is empty")
				}
				title = truncateRunes(strings.TrimSpace(val), 200)
			case "status":
				if strings.TrimSpace(val) == "" {
					return parsedNote{}, errors.New("malformed frontmatter: status is empty")
				}
				if utf8.RuneCountInString(val) > 80 {
					return parsedNote{}, errors.New("malformed frontmatter: status is too long")
				}
				status = strings.TrimSpace(val)
			case "tags":
				parsed, err := parseNoteTags(val)
				if err != nil {
					return parsedNote{}, err
				}
				tags = parsed
			case "updated":
				val = strings.TrimSpace(val)
				if err := validateNoteUpdated(val); err != nil {
					return parsedNote{}, err
				}
				updated = val
			}
		}
		if closeIdx+1 < len(lines) {
			body = strings.Join(lines[closeIdx+1:], "\n")
		} else {
			body = ""
		}
		body = strings.TrimLeft(body, "\n")
	}
	if title == "" {
		title = noteHeadingTitle(body)
	}
	if title == "" && !hasFrontmatter {
		title = noteHeadingTitle(normalized)
	}
	if title == "" {
		title = strings.TrimSuffix(baseName, filepath.Ext(baseName))
		if title == "" {
			title = "untitled"
		}
	}
	if updated == "" {
		updated = modTime.UTC().Format(time.RFC3339)
	}
	return parsedNote{Title: title, Status: status, Tags: tags, Updated: updated, Content: body}, nil
}

func runSQLiteScript(ctx context.Context, db, sql string) error {
	if _, err := exec.LookPath("sqlite3"); err != nil {
		return errors.New("sqlite3 CLI not found on PATH (install sqlite3 to write the notes cache)")
	}
	cmd := exec.CommandContext(ctx, "sqlite3", "-bail", db)
	cmd.Stdin = strings.NewReader(sql)
	var stdout, stderr bytes.Buffer
	cmd.Stdout = &stdout
	cmd.Stderr = &stderr
	if err := cmd.Run(); err != nil {
		msg := strings.TrimSpace(stderr.String())
		if msg == "" {
			msg = err.Error()
		}
		return fmt.Errorf("sqlite3 notes cache failed: %s", truncateText(redactSecrets(msg), 600))
	}
	return nil
}

func checkSQLiteFTS5(ctx context.Context) error {
	if _, err := exec.LookPath("sqlite3"); err != nil {
		return errors.New("sqlite3 CLI not found on PATH (install sqlite3 with FTS5 to index notes)")
	}
	cmd := exec.CommandContext(ctx, "sqlite3", "-batch", ":memory:", "CREATE VIRTUAL TABLE t USING fts5(x);")
	var stderr bytes.Buffer
	cmd.Stderr = &stderr
	if err := cmd.Run(); err != nil {
		msg := strings.TrimSpace(stderr.String())
		if msg == "" {
			msg = err.Error()
		}
		return fmt.Errorf("SQLite FTS5 is unavailable: %s", truncateText(redactSecrets(msg), 300))
	}
	return nil
}

func ensureNotesSchema(ctx context.Context, notesDB string) error {
	if err := checkSQLiteFTS5(ctx); err != nil {
		return err
	}
	if err := os.MkdirAll(filepath.Dir(notesDB), 0o755); err != nil {
		return fmt.Errorf("create notes cache directory: %w", err)
	}
	schema := `
PRAGMA busy_timeout=5000;
CREATE TABLE IF NOT EXISTS notes (
  id INTEGER PRIMARY KEY,
  path TEXT NOT NULL UNIQUE,
  project TEXT NOT NULL,
  root_session TEXT NOT NULL,
  session_id TEXT NOT NULL,
  topic TEXT NOT NULL,
  title TEXT NOT NULL,
  status TEXT NOT NULL DEFAULT '',
  tags TEXT NOT NULL DEFAULT '',
  updated TEXT NOT NULL,
  content_hash TEXT NOT NULL,
  content TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS notes_scope_idx ON notes(project, root_session, session_id);
CREATE INDEX IF NOT EXISTS notes_updated_idx ON notes(updated);
CREATE VIRTUAL TABLE IF NOT EXISTS notes_fts USING fts5(title, topic, tags, content);
`
	if err := runSQLiteScript(ctx, notesDB, schema); err != nil {
		return fmt.Errorf("initialize notes cache: %w", err)
	}
	return nil
}

type notesExistingRow struct {
	ID      int64
	Path    string
	Project string
	Root    string
	Session string
	Hash    string
	Updated string
}

func loadExistingNotes(ctx context.Context, notesDB string) (map[string]notesExistingRow, error) {
	rows, err := runSQLiteJSON(ctx, notesDB, `SELECT id, path, project, root_session, session_id, content_hash, updated FROM notes`)
	if err != nil {
		return nil, err
	}
	out := make(map[string]notesExistingRow, len(rows))
	for _, r := range rows {
		row := notesExistingRow{
			ID:      anyInt64(r, "id"),
			Path:    anyString(r, "path"),
			Project: anyString(r, "project"),
			Root:    anyString(r, "root_session"),
			Session: anyString(r, "session_id"),
			Hash:    anyString(r, "content_hash"),
			Updated: anyString(r, "updated"),
		}
		if row.Path != "" {
			out[row.Path] = row
		}
	}
	return out, nil
}

func writeNotesSyncScript(ctx context.Context, notesDB string, deletes []int64, inserts, updates []notesRecord, updateIDs map[string]int64) error {
	var b strings.Builder
	b.WriteString("PRAGMA busy_timeout=5000;\nBEGIN IMMEDIATE;\n")
	for _, id := range deletes {
		fmt.Fprintf(&b, "DELETE FROM notes_fts WHERE rowid=%d;\nDELETE FROM notes WHERE id=%d;\n", id, id)
	}
	for _, rec := range updates {
		id := updateIDs[rec.Path]
		fmt.Fprintf(&b, "DELETE FROM notes_fts WHERE rowid=%d;\n", id)
		fmt.Fprintf(&b, "UPDATE notes SET path=%s, project=%s, root_session=%s, session_id=%s, topic=%s, title=%s, status=%s, tags=%s, updated=%s, content_hash=%s, content=%s WHERE id=%d;\n",
			sqliteQuote(rec.Path), sqliteQuote(rec.Project), sqliteQuote(rec.Root), sqliteQuote(rec.Session),
			sqliteQuote(rec.Topic), sqliteQuote(rec.Title), sqliteQuote(rec.Status), sqliteQuote(rec.Tags),
			sqliteQuote(rec.Updated), sqliteQuote(rec.Hash), sqliteQuote(rec.Content), id)
		fmt.Fprintf(&b, "INSERT INTO notes_fts(rowid,title,topic,tags,content) VALUES(%d,%s,%s,%s,%s);\n",
			id, sqliteQuote(rec.Title), sqliteQuote(rec.Topic), sqliteQuote(rec.Tags), sqliteQuote(rec.Content))
	}
	for _, rec := range inserts {
		fmt.Fprintf(&b, "INSERT INTO notes(path, project, root_session, session_id, topic, title, status, tags, updated, content_hash, content) VALUES(%s,%s,%s,%s,%s,%s,%s,%s,%s,%s,%s);\n",
			sqliteQuote(rec.Path), sqliteQuote(rec.Project), sqliteQuote(rec.Root), sqliteQuote(rec.Session),
			sqliteQuote(rec.Topic), sqliteQuote(rec.Title), sqliteQuote(rec.Status), sqliteQuote(rec.Tags),
			sqliteQuote(rec.Updated), sqliteQuote(rec.Hash), sqliteQuote(rec.Content))
		fmt.Fprintf(&b, "INSERT INTO notes_fts(rowid,title,topic,tags,content) VALUES(last_insert_rowid(),%s,%s,%s,%s);\n",
			sqliteQuote(rec.Title), sqliteQuote(rec.Topic), sqliteQuote(rec.Tags), sqliteQuote(rec.Content))
	}
	b.WriteString("COMMIT;\n")
	return runSQLiteScript(ctx, notesDB, b.String())
}

func notesDiagnostic(diags []string, rel, format string, args ...any) []string {
	if len(diags) >= maxNotesDiagnostics {
		return diags
	}
	return append(diags, rel+": "+fmt.Sprintf(format, args...))
}

func collectNotesIngress(ctx context.Context, projectsDir string, roots []string, allProjects bool) ([]notesIngress, []string, bool) {
	baseAbs, err := filepath.Abs(projectsDir)
	if err != nil {
		return nil, []string{"resolve projects dir: " + err.Error()}, false
	}
	var diags []string
	var out []notesIngress
	capped := false
	sawMissing := false
	walkRoot := func(root string) {
		info, statErr := os.Stat(root)
		if statErr != nil {
			if os.IsNotExist(statErr) {
				sawMissing = true
				return
			}
			diags = notesDiagnostic(diags, root, "stat failed: %v", statErr)
			return
		}
		if !info.IsDir() {
			diags = notesDiagnostic(diags, root, "not a directory")
			return
		}
		walkErr := filepath.WalkDir(root, func(p string, d os.DirEntry, err error) error {
			if err != nil {
				diags = notesDiagnostic(diags, p, "walk error: %v", err)
				return nil
			}
			if p == root {
				return nil
			}
			if d.Type()&os.ModeSymlink != 0 || !d.Type().IsRegular() {
				if d.IsDir() {
					return nil
				}
				return nil
			}
			ext := strings.ToLower(filepath.Ext(p))
			if !notesAllowedExt[ext] {
				return nil
			}
			if len(out) >= maxNotesIndexFiles {
				capped = true
				return filepath.SkipAll
			}
			if !allProjects {
				// Roots are already limited to allowed sessions/projects.
			}
			rel, relErr := filepath.Rel(baseAbs, p)
			if relErr != nil {
				diags = notesDiagnostic(diags, p, "rel path failed: %v", relErr)
				return nil
			}
			parts := strings.Split(filepath.ToSlash(rel), "/")
			if len(parts) < 3 {
				return nil
			}
			project, rootID := parts[0], parts[1]
			rest := parts[2:]
			if project == "" || rootID == "" {
				return nil
			}
			sessionID := rootID
			topicParts := rest
			if len(rest) >= 2 && strings.HasPrefix(rest[0], "ses_") {
				sessionID = rest[0]
				topicParts = rest[1:]
			}
			if len(topicParts) == 0 {
				return nil
			}
			out = append(out, notesIngress{
				AbsPath: p,
				Project: project,
				Root:    rootID,
				Session: sessionID,
				Topic:   strings.Join(topicParts, "/"),
			})
			return nil
		})
		if walkErr != nil {
			diags = notesDiagnostic(diags, root, "walk failed: %v", walkErr)
		}
	}
	for _, root := range roots {
		walkRoot(root)
	}
	if capped {
		diags = append(diags, fmt.Sprintf("note scan capped at %d markdown files", maxNotesIndexFiles))
	}
	sort.Slice(out, func(i, j int) bool { return out[i].AbsPath < out[j].AbsPath })
	return out, diags, sawMissing
}

func notesSessionDescendants(ctx context.Context, dbPath string, rootID string) map[string]bool {
	allowed := map[string]bool{rootID: true}
	infos, _, err := loadSessionNoteSessions(ctx, dbPath)
	if err != nil {
		return allowed
	}
	changed := true
	for changed {
		changed = false
		for id, info := range infos {
			if allowed[id] {
				continue
			}
			if info.ParentID != "" && allowed[info.ParentID] {
				allowed[id] = true
				changed = true
			}
		}
	}
	return allowed
}

func syncNotesIndex(ctx context.Context, notesDB string, ingress []notesIngress, scope struct {
	AllProjects bool
	Project     string
	Root        string
	Session     string
}, rebuild bool) (NotesSyncSummary, []string, error) {
	summary := NotesSyncSummary{Scanned: len(ingress), Rebuilt: rebuild}
	var diags []string
	if err := ensureNotesSchema(ctx, notesDB); err != nil {
		return summary, nil, err
	}
	existing, err := loadExistingNotes(ctx, notesDB)
	if err != nil {
		return summary, nil, fmt.Errorf("load notes cache: %w", err)
	}
	scopeMatch := func(row notesExistingRow) bool {
		if scope.AllProjects {
			return true
		}
		if row.Project != scope.Project || row.Root != scope.Root {
			return false
		}
		if scope.Session != "" && row.Session != scope.Session {
			return false
		}
		return true
	}
	var deletes []int64
	updateIDs := map[string]int64{}
	if rebuild {
		for _, row := range existing {
			if scopeMatch(row) {
				deletes = append(deletes, row.ID)
				summary.Removed++
			}
		}
		existing = map[string]notesExistingRow{}
	}
	var inserts, updates []notesRecord
	seenPaths := map[string]bool{}
	for _, item := range ingress {
		seenPaths[item.AbsPath] = true
		rel := item.Project + "/" + item.Root + "/" + item.Session + "/" + item.Topic
		info, statErr := os.Stat(item.AbsPath)
		if statErr != nil {
			if os.IsNotExist(statErr) {
				continue
			}
			diags = notesDiagnostic(diags, rel, "stat failed: %v", statErr)
			summary.Skipped++
			continue
		}
		if info.Size() > maxIndexedNoteBytes {
			diags = notesDiagnostic(diags, rel, "skipped: file exceeds %d bytes", maxIndexedNoteBytes)
			summary.Skipped++
			if row, ok := existing[item.AbsPath]; ok {
				deletes = append(deletes, row.ID)
				summary.Removed++
			}
			continue
		}
		data, readErr := os.ReadFile(item.AbsPath)
		if readErr != nil {
			diags = notesDiagnostic(diags, rel, "read failed: %v", readErr)
			summary.Skipped++
			continue
		}
		if bytes.IndexByte(data, 0) >= 0 {
			diags = notesDiagnostic(diags, rel, "skipped: file appears binary (NUL byte)")
			summary.Skipped++
			if row, ok := existing[item.AbsPath]; ok {
				deletes = append(deletes, row.ID)
				summary.Removed++
			}
			continue
		}
		raw := string(data)
		parsed, parseErr := parseNoteMarkdown(raw, filepath.Base(item.AbsPath), info.ModTime())
		if parseErr != nil {
			diags = notesDiagnostic(diags, rel, "skipped: %v", parseErr)
			summary.Skipped++
			if row, ok := existing[item.AbsPath]; ok {
				deletes = append(deletes, row.ID)
				summary.Removed++
			}
			continue
		}
		sum := sha256.Sum256(data)
		rec := notesRecord{
			Path:    item.AbsPath,
			Project: item.Project,
			Root:    item.Root,
			Session: item.Session,
			Topic:   item.Topic,
			Title:   parsed.Title,
			Status:  parsed.Status,
			Tags:    strings.Join(parsed.Tags, ","),
			Updated: parsed.Updated,
			Hash:    hex.EncodeToString(sum[:]),
			Content: parsed.Content,
		}
		if row, ok := existing[item.AbsPath]; ok {
			if row.Hash == rec.Hash && row.Updated == rec.Updated {
				summary.Unchanged++
			} else {
				updates = append(updates, rec)
				updateIDs[rec.Path] = row.ID
				summary.Updated++
			}
		} else {
			inserts = append(inserts, rec)
			summary.Inserted++
		}
	}
	// Remove stale entries that disappeared from the scanned scope.
	for path, row := range existing {
		if !scopeMatch(row) {
			continue
		}
		if !seenPaths[path] {
			deletes = append(deletes, row.ID)
			summary.Removed++
		}
	}
	if len(deletes) > 0 || len(inserts) > 0 || len(updates) > 0 {
		if err := writeNotesSyncScript(ctx, notesDB, deletes, inserts, updates, updateIDs); err != nil {
			return summary, diags, err
		}
	}
	if len(diags) > maxNotesDiagnostics {
		diags = diags[:maxNotesDiagnostics]
	}
	return summary, diags, nil
}

func buildNotesFTSQuery(raw string) string {
	fields := strings.Fields(strings.TrimSpace(raw))
	if len(fields) == 0 {
		return ""
	}
	parts := make([]string, 0, len(fields))
	for _, field := range fields {
		prefix := strings.HasSuffix(field, "*") && len(field) > 1
		if prefix {
			field = strings.TrimSuffix(field, "*")
		}
		field = strings.ReplaceAll(field, `"`, `""`)
		if prefix {
			parts = append(parts, `"`+field+`"*`)
		} else {
			parts = append(parts, `"`+field+`"`)
		}
	}
	return strings.Join(parts, " ")
}

func notesSearch(ctx context.Context, opts NotesSearchOptions) (NotesSearchResult, error) {
	now := opts.Now
	if now.IsZero() {
		now = time.Now().UTC()
	}
	limit := opts.Limit
	if limit <= 0 {
		limit = defaultNotesSearchLimit
	}
	if limit > maxNotesSearchLimit {
		limit = maxNotesSearchLimit
	}
	maxSnippet := opts.MaxSnippetChars
	if maxSnippet <= 0 {
		maxSnippet = defaultNotesSnippet
	}
	if maxSnippet > maxNotesSnippet {
		maxSnippet = maxNotesSnippet
	}
	projectFilter := strings.TrimSpace(opts.ProjectFilter)
	sessionFilter := strings.TrimSpace(opts.SessionFilter)
	topicFilter := strings.TrimSpace(opts.TopicFilter)
	statusFilter := strings.TrimSpace(opts.StatusFilter)
	tagFilter := strings.TrimSpace(opts.TagFilter)
	if projectFilter != "" {
		if err := validatePathComponent(projectFilter, "project filter"); err != nil {
			return NotesSearchResult{}, err
		}
	}
	if sessionFilter != "" {
		if err := validatePathComponent(sessionFilter, "session filter"); err != nil {
			return NotesSearchResult{}, err
		}
	}
	if strings.ContainsRune(topicFilter, 0) || strings.ContainsRune(statusFilter, 0) || strings.ContainsRune(tagFilter, 0) {
		return NotesSearchResult{}, errors.New("filters must not contain NUL bytes")
	}
	if tagFilter != "" {
		if !notesTagRE.MatchString(tagFilter) {
			return NotesSearchResult{}, fmt.Errorf("invalid tag filter %q: use letters, digits, and . _ / -", tagFilter)
		}
	}
	notesDB := strings.TrimSpace(opts.NotesDBPath)
	if notesDB == "" {
		notesDB = defaultNotesDB()
	}
	projectsDir, err := resolveNotesProjectsDir(opts.ProjectsDir)
	if err != nil {
		return NotesSearchResult{}, err
	}
	projectsDirAbs, err := filepath.Abs(projectsDir)
	if err != nil {
		return NotesSearchResult{}, fmt.Errorf("resolve notes projects dir: %w", err)
	}
	result := NotesSearchResult{
		DBPath:      notesDB,
		ProjectsDir: projectsDirAbs,
		Filter: NotesSearchFilter{
			Query:           strings.TrimSpace(opts.Query),
			Project:         projectFilter,
			Session:         sessionFilter,
			Topic:           topicFilter,
			Status:          statusFilter,
			Tag:             tagFilter,
			Limit:           limit,
			MaxSnippetChars: maxSnippet,
			AllProjects:     opts.AllProjects,
			Rebuild:         opts.Rebuild,
		},
		Results:     []NotesSearchHit{},
		GeneratedAt: now.UTC().Format(time.RFC3339),
	}
	var ingress []notesIngress
	var diags []string
	scopeKind := struct {
		AllProjects bool
		Project     string
		Root        string
		Session     string
	}{}
	var scopeSQL []string
	var searchNotes []string
	if opts.AllProjects {
		result.Scope = "all_projects"
		roots := []string{projectsDirAbs}
		ingress, diags, _ = collectNotesIngress(ctx, projectsDirAbs, roots, true)
		scopeKind.AllProjects = true
		if projectFilter != "" {
			scopeSQL = append(scopeSQL, "m.project = "+sqliteQuote(projectFilter))
		}
		if sessionFilter != "" {
			scopeSQL = append(scopeSQL, "m.session_id = "+sqliteQuote(sessionFilter))
		}
	} else {
		callerID := strings.TrimSpace(opts.CallerSessionID)
		if callerID == "" {
			return NotesSearchResult{}, fmt.Errorf("caller session id is required: MCP _meta[%q] or sessionId/--session-id (or pass allProjects/--all-projects explicitly)", sessionNotesMetaKey)
		}
		caller, err := resolveSessionNoteCaller(ctx, SessionNotesOptions{
			CallerSessionID: callerID,
			DBPath:          opts.DBPath,
			ProjectsDir:     projectsDirAbs,
		})
		if err != nil {
			return NotesSearchResult{}, err
		}
		slug, err := openCodeProjectSlug(caller.Directory)
		if err != nil {
			return NotesSearchResult{}, err
		}
		if projectFilter != "" && projectFilter != slug {
			return NotesSearchResult{}, fmt.Errorf("access denied: project %q is outside caller project %q (pass allProjects/--all-projects for an explicit cross-project search)", projectFilter, slug)
		}
		if !caller.IsRoot && sessionFilter != "" && sessionFilter != caller.CallerID {
			return NotesSearchResult{}, fmt.Errorf("access denied: session %q is outside caller session %q", sessionFilter, caller.CallerID)
		}
		allowedSessions := map[string]bool{caller.RootID: true}
		if caller.IsRoot {
			allowedSessions = notesSessionDescendants(ctx, opts.DBPath, caller.RootID)
		} else {
			allowedSessions = map[string]bool{caller.CallerID: true}
		}
		if caller.IsRoot && sessionFilter != "" && !allowedSessions[sessionFilter] {
			return NotesSearchResult{}, fmt.Errorf("access denied: session %q is outside caller session tree %q", sessionFilter, caller.RootID)
		}
		result.CallerSessionID = caller.CallerID
		result.RootSessionID = caller.RootID
		result.ProjectSlug = slug
		searchNotes = append(searchNotes, caller.Notes...)
		if caller.IsRoot {
			result.Scope = "caller_tree"
		} else {
			result.Scope = "caller_session"
		}
		rootPath, _, exists, err := prepareSessionNotesRoot(projectsDirAbs, slug, caller.RootID, caller.CallerID, caller.IsRoot)
		if err != nil {
			return NotesSearchResult{}, err
		}
		if exists {
			ingress, diags, _ = collectNotesIngress(ctx, projectsDirAbs, []string{rootPath}, false)
		} else {
			searchNotes = append(searchNotes, "session notes folder does not exist yet")
		}
		scopeKind.Project = slug
		scopeKind.Root = caller.RootID
		scopeSQL = append(scopeSQL, "m.project = "+sqliteQuote(slug), "m.root_session = "+sqliteQuote(caller.RootID))
		if !caller.IsRoot {
			scopeKind.Session = caller.CallerID
			scopeSQL = append(scopeSQL, "m.session_id = "+sqliteQuote(caller.CallerID))
		}
	}
	if projectFilter != "" && !opts.AllProjects {
		// already validated; redundant SQL filter is harmless.
	}
	if projectFilter != "" {
		scopeSQL = append(scopeSQL, "m.project = "+sqliteQuote(projectFilter))
	}
	if sessionFilter != "" {
		scopeSQL = append(scopeSQL, "m.session_id = "+sqliteQuote(sessionFilter))
	}
	if topicFilter != "" {
		scopeSQL = append(scopeSQL, fmt.Sprintf("instr(lower(m.topic), lower(%s)) > 0", sqliteQuote(topicFilter)))
	}
	if statusFilter != "" {
		scopeSQL = append(scopeSQL, fmt.Sprintf("lower(m.status) = lower(%s)", sqliteQuote(statusFilter)))
	}
	if tagFilter != "" {
		commaTag := "," + strings.ToLower(tagFilter) + ","
		scopeSQL = append(scopeSQL, fmt.Sprintf("instr(lower(',' || m.tags || ','), %s) > 0", sqliteQuote(commaTag)))
	}
	syncSummary, syncDiags, err := syncNotesIndex(ctx, notesDB, ingress, scopeKind, opts.Rebuild)
	if err != nil {
		return NotesSearchResult{}, err
	}
	result.Sync = syncSummary
	diags = append(diags, syncDiags...)
	if len(diags) > maxNotesDiagnostics {
		diags = diags[:maxNotesDiagnostics]
	}
	result.Diagnostics = diags
	result.Notes = append(result.Notes, searchNotes...)
	where := "1=1"
	if len(scopeSQL) > 0 {
		where = strings.Join(scopeSQL, " AND ")
	}
	ftsQuery := buildNotesFTSQuery(opts.Query)
	var countRows []map[string]any
	var rows []map[string]any
	if ftsQuery != "" {
		match := sqliteQuote(ftsQuery)
		countQuery := fmt.Sprintf(`SELECT COUNT(*) AS n FROM notes_fts JOIN notes m ON m.id = notes_fts.rowid WHERE notes_fts MATCH %s AND %s`, match, where)
		countRows, err = runSQLiteJSON(ctx, notesDB, countQuery)
		if err != nil {
			return NotesSearchResult{}, fmt.Errorf("notes search count failed: %w", err)
		}
		query := fmt.Sprintf(`SELECT m.path AS path, m.project AS project, m.root_session AS root_session, m.session_id AS session_id, m.topic AS topic, m.title AS title, m.status AS status, m.tags AS tags, m.updated AS updated, snippet(notes_fts, -1, '[', ']', '...', 24) AS snippet, -bm25(notes_fts) AS score FROM notes_fts JOIN notes m ON m.id = notes_fts.rowid WHERE notes_fts MATCH %s AND %s ORDER BY bm25(notes_fts) ASC, m.updated DESC, m.path ASC LIMIT %d`, match, where, limit+1)
		rows, err = runSQLiteJSON(ctx, notesDB, query)
		if err != nil {
			return NotesSearchResult{}, fmt.Errorf("notes search failed: %w", err)
		}
	} else {
		contentLen := maxSnippet*2 + 32
		countQuery := fmt.Sprintf(`SELECT COUNT(*) AS n FROM notes m WHERE %s`, where)
		countRows, err = runSQLiteJSON(ctx, notesDB, countQuery)
		if err != nil {
			return NotesSearchResult{}, fmt.Errorf("notes listing count failed: %w", err)
		}
		query := fmt.Sprintf(`SELECT m.path AS path, m.project AS project, m.root_session AS root_session, m.session_id AS session_id, m.topic AS topic, m.title AS title, m.status AS status, m.tags AS tags, m.updated AS updated, substr(m.content, 1, %d) AS snippet, 0 AS score FROM notes m WHERE %s ORDER BY m.updated DESC, m.path ASC LIMIT %d`, contentLen, where, limit+1)
		rows, err = runSQLiteJSON(ctx, notesDB, query)
		if err != nil {
			return NotesSearchResult{}, fmt.Errorf("notes listing failed: %w", err)
		}
	}
	if len(countRows) > 0 {
		result.TotalMatched = int(anyInt64(countRows[0], "n"))
	}
	if len(rows) > limit {
		rows = rows[:limit]
		result.HasMore = true
		result.Truncated = true
	}
	result.Count = len(rows)
	for _, r := range rows {
		var tags []string
		if rawTags := strings.TrimSpace(anyString(r, "tags")); rawTags != "" {
			for _, t := range strings.Split(rawTags, ",") {
				if t = strings.TrimSpace(t); t != "" {
					tags = append(tags, t)
				}
			}
		}
		hit := NotesSearchHit{
			Project:       anyString(r, "project"),
			RootSessionID: anyString(r, "root_session"),
			SessionID:     anyString(r, "session_id"),
			Topic:         anyString(r, "topic"),
			Title:         anyString(r, "title"),
			Status:        anyString(r, "status"),
			Tags:          tags,
			Updated:       anyString(r, "updated"),
			Snippet:       boundedTraceText(anyString(r, "snippet"), maxSnippet),
			Score:         anyFloat64(r, "score"),
		}
		result.Results = append(result.Results, hit)
	}
	return result, nil
}

func notesSearchCLIQuery(fsArgs []string) string {
	return strings.TrimSpace(strings.Join(fsArgs, " "))
}

func itoa10(n int) string { return strconv.Itoa(n) }
