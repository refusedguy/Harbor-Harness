package main

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"math"
	"os"
	"os/exec"
	"path/filepath"
	"sort"
	"strconv"
	"strings"
	"time"
)

const (
	defaultSessionLimit = 20
	maxSessionLimit     = 200
	maxChildrenDetail   = 20
)

type SessionRow struct {
	ID               string
	ParentID         string
	Title            string
	Directory        string
	Path             string
	Agent            string
	Model            string
	Cost             float64
	TokensInput      int64
	TokensOutput     int64
	TokensReasoning  int64
	TokensCacheRead  int64
	TokensCacheWrite int64
	TimeCreated      int64
	TimeUpdated      int64
	Archived         bool
	Messages         int64
}

type TokenCounts struct {
	Input      int64 `json:"input"`
	Output     int64 `json:"output"`
	Reasoning  int64 `json:"reasoning"`
	CacheRead  int64 `json:"cacheRead"`
	CacheWrite int64 `json:"cacheWrite"`
	Total      int64 `json:"total"`
}

func (t *TokenCounts) Add(other TokenCounts) {
	t.Input += other.Input
	t.Output += other.Output
	t.Reasoning += other.Reasoning
	t.CacheRead += other.CacheRead
	t.CacheWrite += other.CacheWrite
	t.Total += other.Total
}

func (r SessionRow) Tokens() TokenCounts {
	t := TokenCounts{
		Input:      r.TokensInput,
		Output:     r.TokensOutput,
		Reasoning:  r.TokensReasoning,
		CacheRead:  r.TokensCacheRead,
		CacheWrite: r.TokensCacheWrite,
	}
	t.Total = t.Input + t.Output + t.Reasoning + t.CacheRead + t.CacheWrite
	return t
}

type SessionChild struct {
	SessionID  string      `json:"sessionId"`
	ParentID   string      `json:"parentId,omitempty"`
	Title      string      `json:"title,omitempty"`
	Agent      string      `json:"agent,omitempty"`
	Model      string      `json:"model,omitempty"`
	DurationMs int64       `json:"durationMs"`
	Tokens     TokenCounts `json:"tokens"`
	CostUSD    float64     `json:"costUsd"`
	Messages   int64       `json:"messages"`
}

type SessionSummary struct {
	SessionID         string         `json:"sessionId"`
	ParentID          string         `json:"parentId,omitempty"`
	Title             string         `json:"title,omitempty"`
	Agent             string         `json:"agent,omitempty"`
	Model             string         `json:"model,omitempty"`
	StartedAt         string         `json:"startedAt,omitempty"`
	UpdatedAt         string         `json:"updatedAt,omitempty"`
	TimeCreatedMs     int64          `json:"timeCreatedMs"`
	TimeUpdatedMs     int64          `json:"timeUpdatedMs"`
	DurationMs        int64          `json:"durationMs"`
	OwnDurationMs     int64          `json:"ownDurationMs"`
	Tokens            TokenCounts    `json:"tokens"`
	CostUSD           float64        `json:"costUsd"`
	Messages          int64          `json:"messages"`
	ChildCount        int            `json:"childCount"`
	Children          []SessionChild `json:"children,omitempty"`
	ChildrenTruncated bool           `json:"childrenTruncated,omitempty"`
}

type SessionTotals struct {
	Roots      int         `json:"roots"`
	Sessions   int         `json:"sessions"`
	Tokens     TokenCounts `json:"tokens"`
	CostUSD    float64     `json:"costUsd"`
	Messages   int64       `json:"messages"`
	DurationMs int64       `json:"durationMs"`
}

type SessionsStatsResult struct {
	DBPath      string           `json:"dbPath"`
	Table       string           `json:"sessionTable"`
	Filter      SessionFilter    `json:"filter"`
	Totals      SessionTotals    `json:"totals"`
	Sessions    []SessionSummary `json:"sessions"`
	Notes       []string         `json:"notes,omitempty"`
	Matched     int              `json:"matchedRoots"`
	Truncated   bool             `json:"truncated"`
	GeneratedAt string           `json:"generatedAt"`
}

type SessionFilter struct {
	Since             string `json:"since,omitempty"`
	SinceMs           int64  `json:"sinceMs,omitempty"`
	Limit             int    `json:"limit"`
	SessionID         string `json:"sessionId,omitempty"`
	AggregateChildren bool   `json:"aggregateChildren"`
}

type SessionStatsOptions struct {
	SinceMs           int64
	Limit             int
	SessionID         string
	AggregateChildren bool
	Compact           bool
	DBPath            string
	SinceLabel        string
}

func defaultOpenCodeDB() string {
	if p := strings.TrimSpace(os.Getenv("HARBOR_OPENCODE_DB")); p != "" {
		return p
	}
	home, err := os.UserHomeDir()
	if err != nil || home == "" {
		return filepath.Join(".local", "share", "opencode", "opencode.db")
	}
	return filepath.Join(home, ".local", "share", "opencode", "opencode.db")
}

// parseSince accepts RFC3339, local-ish ISO timestamps, YYYY-MM-DD, a Go
// duration (24h), day/week shorthand (7d, 2w), or a unix timestamp in seconds
// or milliseconds. The returned time is always UTC.
func parseSince(raw string, now time.Time) (int64, error) {
	s := strings.TrimSpace(raw)
	if s == "" {
		return 0, nil
	}
	if allDigits(s) {
		n, err := strconv.ParseInt(s, 10, 64)
		if err != nil {
			return 0, fmt.Errorf("invalid unix timestamp %q", raw)
		}
		if n > 1_000_000_000_000 {
			return n, nil
		}
		return n * 1000, nil
	}
	lower := strings.ToLower(s)
	if strings.HasSuffix(lower, "d") || strings.HasSuffix(lower, "w") {
		unit := lower[len(lower)-1]
		num, err := strconv.ParseFloat(strings.TrimSpace(lower[:len(lower)-1]), 64)
		if err == nil {
			hours := num * 24
			if unit == 'w' {
				hours *= 7
			}
			return now.Add(-time.Duration(hours * float64(time.Hour))).UnixMilli(), nil
		}
	}
	if d, err := time.ParseDuration(lower); err == nil {
		return now.Add(-d).UnixMilli(), nil
	}
	layouts := []string{
		time.RFC3339Nano,
		time.RFC3339,
		"2006-01-02T15:04:05",
		"2006-01-02 15:04:05",
		"2006-01-02",
	}
	for _, layout := range layouts {
		if t, err := time.Parse(layout, s); err == nil {
			return t.UTC().UnixMilli(), nil
		}
	}
	return 0, fmt.Errorf("cannot parse since %q: use RFC3339, YYYY-MM-DD, a duration like 24h or 7d, or a unix timestamp", raw)
}

func allDigits(s string) bool {
	if s == "" {
		return false
	}
	for _, r := range s {
		if r < '0' || r > '9' {
			return false
		}
	}
	return true
}

func runSQLiteJSON(ctx context.Context, db, sql string) ([]map[string]any, error) {
	if _, err := exec.LookPath("sqlite3"); err != nil {
		return nil, errors.New("sqlite3 CLI not found on PATH (install sqlite3 to read the OpenCode database)")
	}
	info, err := os.Stat(db)
	if err != nil {
		if os.IsNotExist(err) {
			return nil, fmt.Errorf("OpenCode database not found at %s (set HARBOR_OPENCODE_DB or pass --db to point at opencode.db)", db)
		}
		return nil, fmt.Errorf("stat OpenCode database %s: %w", db, err)
	}
	if info.IsDir() {
		return nil, fmt.Errorf("OpenCode database path %s is a directory", db)
	}
	cmd := exec.CommandContext(ctx, "sqlite3", "-readonly", "-json", db, sql)
	var stdout, stderr bytes.Buffer
	cmd.Stdout = &stdout
	cmd.Stderr = &stderr
	if err := cmd.Run(); err != nil {
		msg := strings.TrimSpace(stderr.String())
		if msg == "" {
			msg = err.Error()
		}
		return nil, fmt.Errorf("sqlite3 query failed: %s", msg)
	}
	out := bytes.TrimSpace(stdout.Bytes())
	if len(out) == 0 {
		return nil, nil
	}
	decoder := json.NewDecoder(bytes.NewReader(out))
	decoder.UseNumber()
	var rows []map[string]any
	if err := decoder.Decode(&rows); err != nil {
		return nil, fmt.Errorf("decode sqlite3 JSON output: %w", err)
	}
	return rows, nil
}

func anyString(m map[string]any, key string) string {
	v, ok := m[key]
	if !ok || v == nil {
		return ""
	}
	switch t := v.(type) {
	case string:
		return t
	case json.Number:
		return t.String()
	default:
		return fmt.Sprint(t)
	}
}

func anyInt64(m map[string]any, key string) int64 {
	v, ok := m[key]
	if !ok || v == nil {
		return 0
	}
	switch t := v.(type) {
	case json.Number:
		if i, err := t.Int64(); err == nil {
			return i
		}
		if f, err := t.Float64(); err == nil {
			return int64(f)
		}
	case float64:
		return int64(t)
	case string:
		if i, err := strconv.ParseInt(strings.TrimSpace(t), 10, 64); err == nil {
			return i
		}
		if f, err := strconv.ParseFloat(strings.TrimSpace(t), 64); err == nil {
			return int64(f)
		}
	}
	return 0
}

func anyFloat64(m map[string]any, key string) float64 {
	v, ok := m[key]
	if !ok || v == nil {
		return 0
	}
	switch t := v.(type) {
	case json.Number:
		f, _ := t.Float64()
		return f
	case float64:
		return t
	case string:
		f, _ := strconv.ParseFloat(strings.TrimSpace(t), 64)
		return f
	}
	return 0
}

func stringsFromRows(rows []map[string]any, key string) []string {
	out := make([]string, 0, len(rows))
	for _, row := range rows {
		if s := anyString(row, key); s != "" {
			out = append(out, s)
		}
	}
	return out
}

func tableColumns(ctx context.Context, db, table string) (map[string]bool, error) {
	rows, err := runSQLiteJSON(ctx, db, fmt.Sprintf(`PRAGMA table_info("%s")`, table))
	if err != nil {
		return nil, err
	}
	cols := map[string]bool{}
	for _, row := range rows {
		if name := anyString(row, "name"); name != "" {
			cols[strings.ToLower(name)] = true
		}
	}
	return cols, nil
}

func loadSessionRows(ctx context.Context, db string) (rows []SessionRow, table string, notes []string, err error) {
	if db == "" {
		db = defaultOpenCodeDB()
	}
	tablesJSON, err := runSQLiteJSON(ctx, db, `SELECT name FROM sqlite_master WHERE type IN ('table','view') ORDER BY name`)
	if err != nil {
		return nil, "", nil, err
	}
	available := map[string]bool{}
	for _, name := range stringsFromRows(tablesJSON, "name") {
		available[strings.ToLower(name)] = true
	}
	switch {
	case available["session_v2"]:
		table = "session_v2"
	case available["session"]:
		table = "session"
		notes = append(notes, "using legacy session table; session_v2 is absent")
	default:
		return nil, "", nil, fmt.Errorf("no session_v2 or session table in %s", db)
	}
	cols, err := tableColumns(ctx, db, table)
	if err != nil {
		return nil, table, notes, err
	}
	if !cols["id"] {
		return nil, table, notes, fmt.Errorf("table %s has no id column", table)
	}
	textCols := []string{"id", "parent_id", "title", "agent", "model"}
	intCols := []string{
		"tokens_input", "tokens_output", "tokens_reasoning",
		"tokens_cache_read", "tokens_cache_write",
		"time_created", "time_updated",
	}
	selects := make([]string, 0, len(textCols)+len(intCols)+1)
	for _, c := range textCols {
		if cols[c] {
			selects = append(selects, fmt.Sprintf(`COALESCE("%s",'') AS "%s"`, c, c))
		} else {
			selects = append(selects, fmt.Sprintf(`'' AS "%s"`, c))
		}
	}
	if cols["cost"] {
		selects = append(selects, `COALESCE("cost",0) AS "cost"`)
	} else {
		selects = append(selects, `0 AS "cost"`)
	}
	for _, c := range intCols {
		if cols[c] {
			selects = append(selects, fmt.Sprintf(`COALESCE("%s",0) AS "%s"`, c, c))
		} else {
			selects = append(selects, fmt.Sprintf(`0 AS "%s"`, c))
		}
	}
	query := fmt.Sprintf(`SELECT %s FROM "%s"`, strings.Join(selects, ", "), table)
	rawRows, err := runSQLiteJSON(ctx, db, query)
	if err != nil {
		return nil, table, notes, err
	}
	rows = make([]SessionRow, 0, len(rawRows))
	for _, r := range rawRows {
		row := SessionRow{
			ID:               strings.TrimSpace(anyString(r, "id")),
			ParentID:         strings.TrimSpace(anyString(r, "parent_id")),
			Title:            truncateText(anyString(r, "title"), 200),
			Agent:            strings.TrimSpace(anyString(r, "agent")),
			Model:            simplifyModel(anyString(r, "model")),
			Cost:             anyFloat64(r, "cost"),
			TokensInput:      anyInt64(r, "tokens_input"),
			TokensOutput:     anyInt64(r, "tokens_output"),
			TokensReasoning:  anyInt64(r, "tokens_reasoning"),
			TokensCacheRead:  anyInt64(r, "tokens_cache_read"),
			TokensCacheWrite: anyInt64(r, "tokens_cache_write"),
			TimeCreated:      anyInt64(r, "time_created"),
			TimeUpdated:      anyInt64(r, "time_updated"),
		}
		if row.ID == "" {
			continue
		}
		if row.ParentID == row.ID {
			row.ParentID = ""
		}
		rows = append(rows, row)
	}

	messages, msgNote := loadMessageCounts(ctx, db, available)
	notes = append(notes, msgNote...)
	for i := range rows {
		rows[i].Messages = messages[rows[i].ID]
	}
	return rows, table, notes, nil
}

func loadMessageCounts(ctx context.Context, db string, available map[string]bool) (map[string]int64, []string) {
	out := map[string]int64{}
	count := func(table, where, note string) bool {
		cols, err := tableColumns(ctx, db, table)
		if err != nil {
			return false
		}
		if !cols["session_id"] {
			return false
		}
		query := fmt.Sprintf(`SELECT "session_id" AS session_id, COUNT(*) AS messages FROM "%s"`, table)
		if where != "" {
			if !cols["type"] {
				return false
			}
			query += " WHERE " + where
		}
		query += ` GROUP BY "session_id"`
		rows, err := runSQLiteJSON(ctx, db, query)
		if err != nil {
			return false
		}
		for _, r := range rows {
			if id := anyString(r, "session_id"); id != "" {
				out[id] = anyInt64(r, "messages")
			}
		}
		return note != ""
	}
	if available["session_message"] {
		if count("session_message", `"type" IN ('user','assistant')`, "messages count user and assistant entries in session_message") {
			return out, []string{"messages count user and assistant entries in session_message"}
		}
		if count("session_message", "", "messages count every row in session_message") {
			return out, []string{"messages count every row in session_message (type column unavailable)"}
		}
	}
	if available["message"] {
		if count("message", "", "messages count rows in legacy message table") {
			return out, []string{"messages count rows in legacy message table"}
		}
	}
	return out, []string{"message table unavailable; message counts are 0"}
}

func simplifyModel(raw string) string {
	s := strings.TrimSpace(raw)
	if s == "" {
		return ""
	}
	if strings.HasPrefix(s, "{") {
		var obj map[string]any
		if err := json.Unmarshal([]byte(s), &obj); err == nil {
			if id, ok := obj["id"].(string); ok && id != "" {
				if prov, ok := obj["providerID"].(string); ok && prov != "" && !strings.Contains(id, "/") {
					return truncateText(prov+"/"+id, 120)
				}
				return truncateText(id, 120)
			}
		}
	}
	return truncateText(s, 120)
}

func truncateText(s string, max int) string {
	if max <= 0 || len(s) <= max {
		return s
	}
	return s[:max] + "…"
}

func roundCost(v float64) float64 {
	return math.Round(v*1e6) / 1e6
}

func msToRFC3339(ms int64) string {
	if ms <= 0 {
		return ""
	}
	return time.UnixMilli(ms).UTC().Format(time.RFC3339)
}

func computeSessionsStats(rows []SessionRow, opts SessionStatsOptions) SessionsStatsResult {
	limit := opts.Limit
	if limit <= 0 {
		limit = defaultSessionLimit
	}
	if limit > maxSessionLimit {
		limit = maxSessionLimit
	}
	dbPath := opts.DBPath
	if dbPath == "" {
		dbPath = defaultOpenCodeDB()
	}
	result := SessionsStatsResult{
		DBPath: dbPath,
		Filter: SessionFilter{
			Since:             opts.SinceLabel,
			SinceMs:           opts.SinceMs,
			Limit:             limit,
			SessionID:         opts.SessionID,
			AggregateChildren: opts.AggregateChildren,
		},
		Sessions:    []SessionSummary{},
		GeneratedAt: time.Now().UTC().Format(time.RFC3339),
	}
	byID := map[string]*SessionRow{}
	for i := range rows {
		byID[rows[i].ID] = &rows[i]
	}

	if !opts.AggregateChildren {
		matches := make([]SessionRow, 0, len(rows))
		for _, r := range rows {
			if opts.SinceMs > 0 && r.TimeUpdated < opts.SinceMs {
				continue
			}
			if opts.SessionID != "" && r.ID != opts.SessionID {
				continue
			}
			matches = append(matches, r)
		}
		sort.Slice(matches, func(i, j int) bool {
			if matches[i].TimeUpdated != matches[j].TimeUpdated {
				return matches[i].TimeUpdated > matches[j].TimeUpdated
			}
			return matches[i].ID < matches[j].ID
		})
		result.Matched = len(matches)
		if len(matches) > limit {
			matches = matches[:limit]
			result.Truncated = true
		}
		for _, r := range matches {
			entry := summaryForNode(r)
			result.Sessions = append(result.Sessions, entry)
			result.Totals.Tokens.Add(entry.Tokens)
			result.Totals.CostUSD += entry.CostUSD
			result.Totals.Messages += entry.Messages
			result.Totals.DurationMs += entry.OwnDurationMs
			result.Totals.Sessions++
		}
		result.Totals.Roots = len(result.Sessions)
		result.Totals.CostUSD = roundCost(result.Totals.CostUSD)
		return result
	}

	children := map[string][]string{}
	for _, r := range rows {
		if r.ParentID == "" {
			continue
		}
		if _, ok := byID[r.ParentID]; !ok {
			continue
		}
		children[r.ParentID] = append(children[r.ParentID], r.ID)
	}
	for k := range children {
		sort.Strings(children[k])
	}
	rootOf := func(id string) string {
		current := id
		seen := map[string]bool{current: true}
		for {
			r, ok := byID[current]
			if !ok || r.ParentID == "" {
				return current
			}
			parent, ok := byID[r.ParentID]
			if !ok || parent.ID == "" || seen[parent.ID] {
				return current
			}
			seen[parent.ID] = true
			current = parent.ID
		}
	}
	groups := map[string][]string{}
	for _, r := range rows {
		root := rootOf(r.ID)
		groups[root] = append(groups[root], r.ID)
	}
	type built struct {
		summary SessionSummary
		latest  int64
	}
	entries := make([]built, 0, len(groups))
	for rootID, members := range groups {
		root, ok := byID[rootID]
		if !ok {
			continue
		}
		// Prefer the direct tree walk so cycles cannot add a node twice.
		seen := map[string]bool{}
		order := []string{}
		var walk func(string)
		walk = func(id string) {
			if seen[id] {
				return
			}
			seen[id] = true
			order = append(order, id)
			for _, child := range children[id] {
				walk(child)
			}
		}
		walk(rootID)
		for _, id := range members {
			if !seen[id] {
				seen[id] = true
				order = append(order, id)
			}
		}

		matched := true
		if opts.SessionID != "" {
			matched = false
			for _, id := range order {
				if id == opts.SessionID {
					matched = true
					break
				}
			}
		}
		latest := int64(0)
		for _, id := range order {
			if r := byID[id]; r != nil && r.TimeUpdated > latest {
				latest = r.TimeUpdated
			}
		}
		if matched && opts.SinceMs > 0 {
			matched = false
			for _, id := range order {
				if r := byID[id]; r != nil && r.TimeUpdated >= opts.SinceMs {
					matched = true
					break
				}
			}
		}
		if !matched {
			continue
		}

		start := int64(0)
		end := int64(0)
		for _, id := range order {
			r := byID[id]
			if r == nil {
				continue
			}
			if r.TimeCreated > 0 && (start == 0 || r.TimeCreated < start) {
				start = r.TimeCreated
			}
			if r.TimeUpdated > end {
				end = r.TimeUpdated
			}
		}
		duration := int64(0)
		if start > 0 && end >= start {
			duration = end - start
		}
		entry := SessionSummary{
			SessionID:     root.ID,
			ParentID:      root.ParentID,
			Title:         root.Title,
			Agent:         root.Agent,
			Model:         root.Model,
			StartedAt:     msToRFC3339(start),
			UpdatedAt:     msToRFC3339(end),
			TimeCreatedMs: root.TimeCreated,
			TimeUpdatedMs: end,
			DurationMs:    duration,
			OwnDurationMs: maxInt64(0, root.TimeUpdated-root.TimeCreated),
			CostUSD:       0,
			Messages:      0,
		}
		if len(order) > 1 {
			entry.ChildCount = len(order) - 1
		}
		for _, id := range order {
			r := byID[id]
			if r == nil {
				continue
			}
			tokens := r.Tokens()
			entry.Tokens.Add(tokens)
			entry.CostUSD += r.Cost
			entry.Messages += r.Messages
			if id == rootID || opts.Compact {
				continue
			}
			childDuration := maxInt64(0, r.TimeUpdated-r.TimeCreated)
			entry.Children = append(entry.Children, SessionChild{
				SessionID:  r.ID,
				ParentID:   r.ParentID,
				Title:      r.Title,
				Agent:      r.Agent,
				Model:      r.Model,
				DurationMs: childDuration,
				Tokens:     tokens,
				CostUSD:    roundCost(r.Cost),
				Messages:   r.Messages,
			})
		}
		entry.CostUSD = roundCost(entry.CostUSD)
		sort.Slice(entry.Children, func(i, j int) bool {
			if entry.Children[i].CostUSD != entry.Children[j].CostUSD {
				return entry.Children[i].CostUSD > entry.Children[j].CostUSD
			}
			return entry.Children[i].SessionID < entry.Children[j].SessionID
		})
		if len(entry.Children) > maxChildrenDetail {
			entry.Children = entry.Children[:maxChildrenDetail]
			entry.ChildrenTruncated = true
		}
		entries = append(entries, built{summary: entry, latest: latest})
	}
	sort.Slice(entries, func(i, j int) bool {
		if entries[i].latest != entries[j].latest {
			return entries[i].latest > entries[j].latest
		}
		return entries[i].summary.SessionID < entries[j].summary.SessionID
	})
	result.Matched = len(entries)
	if opts.SessionID != "" && len(entries) == 0 {
		result.Notes = append(result.Notes, fmt.Sprintf("sessionId %q not found", opts.SessionID))
	}
	if len(entries) > limit {
		entries = entries[:limit]
		result.Truncated = true
	}
	for _, e := range entries {
		result.Sessions = append(result.Sessions, e.summary)
		result.Totals.Tokens.Add(e.summary.Tokens)
		result.Totals.CostUSD += e.summary.CostUSD
		result.Totals.Messages += e.summary.Messages
		result.Totals.DurationMs += e.summary.DurationMs
		result.Totals.Sessions += 1 + e.summary.ChildCount
	}
	result.Totals.Roots = len(result.Sessions)
	result.Totals.CostUSD = roundCost(result.Totals.CostUSD)
	return result
}

func summaryForNode(r SessionRow) SessionSummary {
	return SessionSummary{
		SessionID:     r.ID,
		ParentID:      r.ParentID,
		Title:         r.Title,
		Agent:         r.Agent,
		Model:         r.Model,
		StartedAt:     msToRFC3339(r.TimeCreated),
		UpdatedAt:     msToRFC3339(r.TimeUpdated),
		TimeCreatedMs: r.TimeCreated,
		TimeUpdatedMs: r.TimeUpdated,
		DurationMs:    maxInt64(0, r.TimeUpdated-r.TimeCreated),
		OwnDurationMs: maxInt64(0, r.TimeUpdated-r.TimeCreated),
		Tokens:        r.Tokens(),
		CostUSD:       roundCost(r.Cost),
		Messages:      r.Messages,
		ChildCount:    0,
	}
}

func maxInt64(a, b int64) int64 {
	if a > b {
		return a
	}
	return b
}

func sessionsStats(ctx context.Context, db string, opts SessionStatsOptions) (SessionsStatsResult, error) {
	if opts.DBPath == "" {
		opts.DBPath = db
	}
	if opts.DBPath == "" {
		opts.DBPath = defaultOpenCodeDB()
	}
	rows, table, notes, err := loadSessionRows(ctx, opts.DBPath)
	if err != nil {
		return SessionsStatsResult{}, err
	}
	result := computeSessionsStats(rows, opts)
	result.Table = table
	result.Notes = append(notes, result.Notes...)
	return result, nil
}
