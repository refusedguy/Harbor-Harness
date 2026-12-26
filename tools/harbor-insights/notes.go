package main

import (
	"bytes"
	"context"
	"errors"
	"fmt"
	"io"
	"io/fs"
	"os"
	"path/filepath"
	"regexp"
	"strings"
	"time"
)

const (
	defaultNoteMaxBytes = 32 * 1024
	maxNoteMaxBytes     = 256 * 1024
	defaultNoteMaxLines = 400
	maxNoteMaxLines     = 2000
	maxNoteListFiles    = 500
	sessionNotesMetaKey = "ai.opencode/sessionID"
)

type SessionNotesOptions struct {
	Action          string
	CallerSessionID string
	Path            string
	MaxBytes        int
	MaxLines        int
	DBPath          string
	ProjectsDir     string
	Now             time.Time
}

type SessionNoteFile struct {
	Path       string `json:"path"`
	SizeBytes  int64  `json:"sizeBytes"`
	ModifiedAt string `json:"modifiedAt,omitempty"`
}

type SessionNotesListResult struct {
	Action          string            `json:"action"`
	CallerSessionID string            `json:"callerSessionId"`
	RootSessionID   string            `json:"rootSessionId"`
	ProjectSlug     string            `json:"projectSlug"`
	RootPath        string            `json:"rootPath"`
	Path            string            `json:"path,omitempty"`
	Files           []SessionNoteFile `json:"files"`
	Count           int               `json:"count"`
	Truncated       bool              `json:"truncated"`
	Notes           []string          `json:"notes,omitempty"`
	GeneratedAt     string            `json:"generatedAt"`
}

type SessionNotesReadResult struct {
	Action          string   `json:"action"`
	CallerSessionID string   `json:"callerSessionId"`
	RootSessionID   string   `json:"rootSessionId"`
	ProjectSlug     string   `json:"projectSlug"`
	RootPath        string   `json:"rootPath"`
	Path            string   `json:"path"`
	SizeBytes       int64    `json:"sizeBytes"`
	BytesRead       int      `json:"bytesRead"`
	MaxBytes        int      `json:"maxBytes"`
	MaxLines        int      `json:"maxLines"`
	Lines           int      `json:"lines"`
	Content         string   `json:"content"`
	Truncated       bool     `json:"truncated"`
	Notes           []string `json:"notes,omitempty"`
	GeneratedAt     string   `json:"generatedAt"`
}

type sessionNoteSessionInfo struct {
	ID        string
	ParentID  string
	Directory string
}

type sessionNoteCaller struct {
	CallerID  string
	RootID    string
	IsRoot    bool
	Directory string
	Notes     []string
}

var notePrivateKeyRE = regexp.MustCompile(`(?s)-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----.*?-----END [A-Z0-9 ]*PRIVATE KEY-----`)

func defaultOpenCodeProjectsDir() (string, error) {
	home, err := os.UserHomeDir()
	if err != nil || strings.TrimSpace(home) == "" {
		return "", errors.New("cannot resolve user home directory for OpenCode project notes")
	}
	return filepath.Join(home, ".local", "share", "opencode", "projects"), nil
}

func redactNoteContent(s string) string {
	s = notePrivateKeyRE.ReplaceAllString(s, "***")
	return redactExtendedSecrets(s)
}

func openCodeProjectSlug(directory string) (string, error) {
	dir := strings.TrimSpace(directory)
	if dir == "" {
		return "", errors.New("cannot derive project slug from an empty session directory")
	}
	dir = strings.ReplaceAll(dir, "\\", "/")
	if !filepath.IsAbs(dir) {
		if abs, err := filepath.Abs(dir); err == nil {
			dir = abs
		}
	}
	clean := filepath.Clean(dir)
	if clean == string(os.PathSeparator) || clean == "." {
		return "", fmt.Errorf("cannot derive project slug from %q", directory)
	}
	slug := strings.TrimPrefix(clean, "/")
	slug = strings.ReplaceAll(slug, "/", "__")
	if err := validatePathComponent(slug, "project slug"); err != nil {
		return "", err
	}
	return slug, nil
}

func validatePathComponent(value, label string) error {
	s := strings.TrimSpace(value)
	if s == "" {
		return fmt.Errorf("%s is empty", label)
	}
	if s == "." || s == ".." {
		return fmt.Errorf("invalid %s %q", label, value)
	}
	if strings.ContainsAny(s, "/\\") || strings.ContainsRune(s, 0) {
		return fmt.Errorf("invalid %s %q: contains a path separator or NUL byte", label, value)
	}
	return nil
}

func fallbackNoteDirectory(ctx context.Context) (string, error) {
	if root, err := resolveRepoRoot(ctx, ""); err == nil && strings.TrimSpace(root) != "" {
		return root, nil
	}
	cwd, err := os.Getwd()
	if err != nil {
		return "", fmt.Errorf("detect directory for session notes: %w", err)
	}
	return filepath.Clean(cwd), nil
}

func loadSessionNoteSessions(ctx context.Context, db string) (map[string]sessionNoteSessionInfo, string, error) {
	if db == "" {
		db = defaultOpenCodeDB()
	}
	tablesJSON, err := runSQLiteJSON(ctx, db, `SELECT name FROM sqlite_master WHERE type IN ('table','view') ORDER BY name`)
	if err != nil {
		return nil, "", err
	}
	available := map[string]bool{}
	for _, name := range stringsFromRows(tablesJSON, "name") {
		available[strings.ToLower(name)] = true
	}
	table := ""
	switch {
	case available["session_v2"]:
		table = "session_v2"
	case available["session"]:
		table = "session"
	default:
		return nil, "", fmt.Errorf("no session_v2 or session table in %s", db)
	}
	cols, err := tableColumns(ctx, db, table)
	if err != nil {
		return nil, table, err
	}
	if !cols["id"] {
		return nil, table, fmt.Errorf("table %s has no id column", table)
	}
	parentExpr := `''`
	if cols["parent_id"] {
		parentExpr = `COALESCE("parent_id",'')`
	}
	dirExpr := `''`
	if cols["directory"] {
		dirExpr = `COALESCE("directory",'')`
	}
	query := fmt.Sprintf(`SELECT COALESCE("id",'') AS id, %s AS parent_id, %s AS directory FROM "%s"`, parentExpr, dirExpr, table)
	rows, err := runSQLiteJSON(ctx, db, query)
	if err != nil {
		return nil, table, err
	}
	out := make(map[string]sessionNoteSessionInfo, len(rows))
	for _, r := range rows {
		id := strings.TrimSpace(anyString(r, "id"))
		if id == "" {
			continue
		}
		out[id] = sessionNoteSessionInfo{
			ID:        id,
			ParentID:  strings.TrimSpace(anyString(r, "parent_id")),
			Directory: strings.TrimSpace(anyString(r, "directory")),
		}
	}
	return out, table, nil
}

func resolveSessionNoteCaller(ctx context.Context, opts SessionNotesOptions) (sessionNoteCaller, error) {
	callerID := strings.TrimSpace(opts.CallerSessionID)
	if callerID == "" {
		return sessionNoteCaller{}, fmt.Errorf("caller session id is required: OpenCode MCP _meta[%q] or sessionId/--session-id", sessionNotesMetaKey)
	}
	if err := validatePathComponent(callerID, "session id"); err != nil {
		return sessionNoteCaller{}, err
	}
	dbPath := opts.DBPath
	if dbPath == "" {
		dbPath = defaultOpenCodeDB()
	}
	infos, table, err := loadSessionNoteSessions(ctx, dbPath)
	info, found := infos[callerID]
	if err != nil || !found {
		notes := make([]string, 0, 1)
		if err != nil {
			notes = append(notes, fmt.Sprintf("session lookup unavailable (%s); using standalone session folder", truncateText(redactSecrets(err.Error()), 200)))
		} else {
			notes = append(notes, fmt.Sprintf("session %s not found in %s; using standalone session folder", callerID, table))
		}
		dir, dirErr := fallbackNoteDirectory(ctx)
		if dirErr != nil {
			return sessionNoteCaller{}, dirErr
		}
		return sessionNoteCaller{
			CallerID:  callerID,
			RootID:    callerID,
			IsRoot:    true,
			Directory: dir,
			Notes:     notes,
		}, nil
	}
	rootID := callerID
	seen := map[string]bool{callerID: true}
	current := callerID
	notes := make([]string, 0)
	for {
		cur := infos[current]
		parent := strings.TrimSpace(cur.ParentID)
		if parent == "" || parent == current {
			rootID = current
			break
		}
		if seen[parent] {
			notes = append(notes, fmt.Sprintf("session parent cycle detected; using %s as root", current))
			rootID = current
			break
		}
		if _, ok := infos[parent]; !ok {
			notes = append(notes, fmt.Sprintf("parent session %s not found; using %s as root", parent, current))
			rootID = current
			break
		}
		seen[parent] = true
		current = parent
	}
	if err := validatePathComponent(rootID, "root session id"); err != nil {
		return sessionNoteCaller{}, err
	}
	dir := strings.TrimSpace(info.Directory)
	if dir == "" {
		if rootInfo, ok := infos[rootID]; ok {
			dir = strings.TrimSpace(rootInfo.Directory)
		}
	}
	if dir == "" {
		fallback, dirErr := fallbackNoteDirectory(ctx)
		if dirErr != nil {
			return sessionNoteCaller{}, dirErr
		}
		dir = fallback
		notes = append(notes, "session directory unavailable; using current repo root for project slug")
	}
	return sessionNoteCaller{
		CallerID:  callerID,
		RootID:    rootID,
		IsRoot:    callerID == rootID,
		Directory: dir,
		Notes:     notes,
	}, nil
}

func evalPathAllowMissing(path string) (string, error) {
	abs, err := filepath.Abs(path)
	if err != nil {
		return "", err
	}
	current := filepath.Clean(abs)
	var missing []string
	for {
		if _, err := os.Lstat(current); err == nil {
			break
		} else if !os.IsNotExist(err) {
			return "", err
		}
		parent := filepath.Dir(current)
		if parent == current {
			break
		}
		missing = append(missing, filepath.Base(current))
		current = parent
	}
	resolved := current
	if eval, err := filepath.EvalSymlinks(current); err == nil {
		resolved = eval
	}
	for i := len(missing) - 1; i >= 0; i-- {
		resolved = filepath.Join(resolved, missing[i])
	}
	return filepath.Clean(resolved), nil
}

func prepareSessionNotesRoot(projectsDir, slug, rootID, callerID string, isRoot bool) (rootPath, resolvedRoot string, exists bool, err error) {
	if err := validatePathComponent(slug, "project slug"); err != nil {
		return "", "", false, err
	}
	if err := validatePathComponent(rootID, "root session id"); err != nil {
		return "", "", false, err
	}
	if !isRoot {
		if err := validatePathComponent(callerID, "session id"); err != nil {
			return "", "", false, err
		}
	}
	baseAbs, err := filepath.Abs(projectsDir)
	if err != nil {
		return "", "", false, err
	}
	parts := []string{slug, rootID}
	if !isRoot {
		parts = append(parts, callerID)
	}
	rootPath = filepath.Join(append([]string{baseAbs}, parts...)...)
	baseResolved, err := evalPathAllowMissing(baseAbs)
	if err != nil {
		return "", "", false, err
	}
	current := baseResolved
	for i, part := range parts {
		current = filepath.Join(current, part)
		info, statErr := os.Lstat(current)
		if statErr != nil {
			if os.IsNotExist(statErr) {
				for _, rest := range parts[i+1:] {
					current = filepath.Join(current, rest)
				}
				return rootPath, filepath.Clean(current), false, nil
			}
			return "", "", false, fmt.Errorf("stat session notes path %s: %w", current, statErr)
		}
		if info.Mode()&os.ModeSymlink != 0 {
			return "", "", false, fmt.Errorf("session notes path component %s is a symlink; refusing to follow", current)
		}
		if !info.IsDir() {
			return "", "", false, fmt.Errorf("session notes path %s is not a directory", current)
		}
	}
	return rootPath, filepath.Clean(current), true, nil
}

func cleanNoteRelPath(raw string) (string, error) {
	s := strings.TrimSpace(raw)
	if s == "" || s == "." {
		return "", nil
	}
	if strings.ContainsRune(s, 0) {
		return "", errors.New("path contains a NUL byte")
	}
	if strings.Contains(s, "\\") {
		return "", errors.New("path must use forward slashes")
	}
	if strings.HasPrefix(s, "/") || filepath.IsAbs(s) {
		return "", errors.New("absolute paths are not allowed")
	}
	parts := strings.Split(s, "/")
	clean := make([]string, 0, len(parts))
	for _, part := range parts {
		if part == "" || part == "." {
			continue
		}
		if part == ".." {
			return "", errors.New("path traversal is not allowed")
		}
		clean = append(clean, part)
	}
	if len(clean) == 0 {
		return "", nil
	}
	return strings.Join(clean, "/"), nil
}

func resolveNoteTarget(resolvedRoot, cleanRel string) (string, error) {
	if cleanRel == "" {
		return resolvedRoot, nil
	}
	candidate := filepath.Join(resolvedRoot, filepath.FromSlash(cleanRel))
	rel, err := filepath.Rel(resolvedRoot, candidate)
	if err != nil || rel == ".." || strings.HasPrefix(rel, ".."+string(os.PathSeparator)) || filepath.IsAbs(rel) {
		return "", errors.New("path escapes session notes root")
	}
	target, err := filepath.EvalSymlinks(candidate)
	if err != nil {
		return "", err
	}
	relEval, err := filepath.Rel(resolvedRoot, target)
	if err != nil || relEval == ".." || strings.HasPrefix(relEval, ".."+string(os.PathSeparator)) || filepath.IsAbs(relEval) {
		return "", fmt.Errorf("path %q escapes session notes root", cleanRel)
	}
	return target, nil
}

func normalizeNoteLimits(maxBytes, maxLines int) (int, int) {
	if maxBytes <= 0 {
		maxBytes = defaultNoteMaxBytes
	}
	if maxBytes > maxNoteMaxBytes {
		maxBytes = maxNoteMaxBytes
	}
	if maxLines <= 0 {
		maxLines = defaultNoteMaxLines
	}
	if maxLines > maxNoteMaxLines {
		maxLines = maxNoteMaxLines
	}
	return maxBytes, maxLines
}

func sessionNotes(ctx context.Context, opts SessionNotesOptions) (any, error) {
	action := strings.ToLower(strings.TrimSpace(opts.Action))
	if action == "" {
		action = "list"
	}
	if action != "list" && action != "read" {
		return nil, fmt.Errorf("action %q is not supported: use list or read", opts.Action)
	}
	maxBytes, maxLines := normalizeNoteLimits(opts.MaxBytes, opts.MaxLines)
	now := opts.Now
	if now.IsZero() {
		now = time.Now().UTC()
	}
	caller, err := resolveSessionNoteCaller(ctx, opts)
	if err != nil {
		return nil, err
	}
	slug, err := openCodeProjectSlug(caller.Directory)
	if err != nil {
		return nil, err
	}
	projectsDir := strings.TrimSpace(opts.ProjectsDir)
	if projectsDir == "" {
		projectsDir, err = defaultOpenCodeProjectsDir()
		if err != nil {
			return nil, err
		}
	}
	rootPath, resolvedRoot, exists, err := prepareSessionNotesRoot(projectsDir, slug, caller.RootID, caller.CallerID, caller.IsRoot)
	if err != nil {
		return nil, err
	}
	cleanRel, err := cleanNoteRelPath(opts.Path)
	if err != nil {
		return nil, err
	}
	if action == "list" {
		result := SessionNotesListResult{
			Action:          "list",
			CallerSessionID: caller.CallerID,
			RootSessionID:   caller.RootID,
			ProjectSlug:     slug,
			RootPath:        rootPath,
			Path:            cleanRel,
			Files:           []SessionNoteFile{},
			Notes:           append([]string(nil), caller.Notes...),
			GeneratedAt:     now.UTC().Format(time.RFC3339),
		}
		if !exists {
			result.Notes = append(result.Notes, "session notes folder does not exist yet")
			return result, nil
		}
		target, err := resolveNoteTarget(resolvedRoot, cleanRel)
		if err != nil {
			return result, fmt.Errorf("list notes: %w", err)
		}
		info, err := os.Stat(target)
		if err != nil {
			if os.IsNotExist(err) {
				return result, fmt.Errorf("notes path %q does not exist", cleanRel)
			}
			return result, fmt.Errorf("stat notes path %q: %w", cleanRel, err)
		}
		if !info.IsDir() {
			return result, fmt.Errorf("notes path %q is not a directory", cleanRel)
		}
		skipped := false
		truncated := false
		walkErr := filepath.WalkDir(target, func(p string, d fs.DirEntry, err error) error {
			if err != nil {
				return err
			}
			if p == target {
				return nil
			}
			if d.Type()&os.ModeSymlink != 0 {
				skipped = true
				return nil
			}
			if d.IsDir() {
				return nil
			}
			if !d.Type().IsRegular() {
				skipped = true
				return nil
			}
			if len(result.Files) >= maxNoteListFiles {
				truncated = true
				return fs.SkipAll
			}
			rel, err := filepath.Rel(resolvedRoot, p)
			if err != nil {
				return err
			}
			info, err := d.Info()
			if err != nil {
				return err
			}
			result.Files = append(result.Files, SessionNoteFile{
				Path:       filepath.ToSlash(rel),
				SizeBytes:  info.Size(),
				ModifiedAt: info.ModTime().UTC().Format(time.RFC3339),
			})
			return nil
		})
		if walkErr != nil {
			return result, fmt.Errorf("list notes: %w", walkErr)
		}
		if skipped {
			result.Notes = append(result.Notes, "symlink or non-regular entries skipped")
		}
		if truncated {
			result.Truncated = true
			result.Notes = append(result.Notes, fmt.Sprintf("file list capped at %d entries", maxNoteListFiles))
		}
		result.Count = len(result.Files)
		return result, nil
	}

	result := SessionNotesReadResult{
		Action:          "read",
		CallerSessionID: caller.CallerID,
		RootSessionID:   caller.RootID,
		ProjectSlug:     slug,
		RootPath:        rootPath,
		Path:            cleanRel,
		MaxBytes:        maxBytes,
		MaxLines:        maxLines,
		Notes:           append([]string(nil), caller.Notes...),
		GeneratedAt:     now.UTC().Format(time.RFC3339),
	}
	if cleanRel == "" {
		return result, errors.New("path is required for read")
	}
	if !exists {
		result.Notes = append(result.Notes, "session notes folder does not exist yet")
		return result, fmt.Errorf("session notes folder does not exist yet for session %s", caller.CallerID)
	}
	target, err := resolveNoteTarget(resolvedRoot, cleanRel)
	if err != nil {
		if os.IsNotExist(err) {
			return result, fmt.Errorf("note file %q not found", cleanRel)
		}
		return result, fmt.Errorf("read note: %w", err)
	}
	info, err := os.Stat(target)
	if err != nil {
		if os.IsNotExist(err) {
			return result, fmt.Errorf("note file %q not found", cleanRel)
		}
		return result, fmt.Errorf("stat note file %q: %w", cleanRel, err)
	}
	if !info.Mode().IsRegular() {
		return result, fmt.Errorf("note path %q is not a regular file", cleanRel)
	}
	result.SizeBytes = info.Size()
	f, err := os.Open(target)
	if err != nil {
		return result, fmt.Errorf("open note file %q: %w", cleanRel, err)
	}
	defer f.Close()
	data, err := io.ReadAll(io.LimitReader(f, int64(maxBytes)+1))
	if err != nil {
		return result, fmt.Errorf("read note file %q: %w", cleanRel, err)
	}
	byteTruncated := false
	if len(data) > maxBytes {
		data = data[:maxBytes]
		byteTruncated = true
	}
	if bytes.IndexByte(data, 0) >= 0 {
		return result, fmt.Errorf("note file %q appears to be binary; refusing to read", cleanRel)
	}
	result.BytesRead = len(data)
	content := redactNoteContent(strings.ToValidUTF8(string(data), "\uFFFD"))
	lines := strings.Split(content, "\n")
	lineTruncated := false
	if len(lines) > maxLines {
		lines = lines[:maxLines]
		content = strings.Join(lines, "\n")
		lineTruncated = true
	}
	if content == "" {
		result.Lines = 0
	} else {
		result.Lines = len(strings.Split(content, "\n"))
	}
	result.Content = content
	result.Truncated = byteTruncated || lineTruncated
	if byteTruncated {
		result.Notes = append(result.Notes, fmt.Sprintf("content truncated to %d bytes", maxBytes))
	}
	if lineTruncated {
		result.Notes = append(result.Notes, fmt.Sprintf("content truncated to %d lines", maxLines))
	}
	return result, nil
}
