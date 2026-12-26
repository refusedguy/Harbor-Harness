package main

import (
	"context"
	"encoding/json"
	"fmt"
	"regexp"
	"sort"
	"strconv"
	"strings"
	"time"
)

const (
	defaultSubagentLimit = 10
	maxSubagentLimit     = 200
	activeWindowMs       = 5 * 60 * 1000
	maxToolSummaryRunes  = 120
	maxPartScanRows      = 5000
	maxLegacyMessageRows = 5000
	maxToolNameRunes     = 80
	maxSubagentPathRunes = 500
	subagentMessageTable = "session_message"
	subagentPartsTable   = "session_part"
	legacyMessageTable   = "message"
	legacyPartsTable     = "part"
)

type SubagentFilter struct {
	Since      string `json:"since,omitempty"`
	SinceMs    int64  `json:"sinceMs,omitempty"`
	Limit      int    `json:"limit"`
	ParentID   string `json:"parentId,omitempty"`
	SessionID  string `json:"sessionId,omitempty"`
	ActiveOnly bool   `json:"activeOnly"`
}

type SubagentActivity struct {
	SessionID       string      `json:"sessionId"`
	ParentID        string      `json:"parentId,omitempty"`
	Title           string      `json:"title,omitempty"`
	Directory       string      `json:"directory,omitempty"`
	Worktree        string      `json:"worktree,omitempty"`
	Agent           string      `json:"agent,omitempty"`
	Model           string      `json:"model,omitempty"`
	StartedAt       string      `json:"startedAt,omitempty"`
	UpdatedAt       string      `json:"updatedAt,omitempty"`
	LastActivityAt  string      `json:"lastActivityAt,omitempty"`
	LastAssistantAt string      `json:"lastAssistantAt,omitempty"`
	TimeCreatedMs   int64       `json:"timeCreatedMs"`
	TimeUpdatedMs   int64       `json:"timeUpdatedMs"`
	DurationMs      int64       `json:"durationMs"`
	Messages        int64       `json:"messages"`
	Tokens          TokenCounts `json:"tokens"`
	CostUSD         float64     `json:"costUsd"`
	Archived        bool        `json:"archived,omitempty"`
	Active          bool        `json:"active"`
	LastToolName    string      `json:"lastToolName,omitempty"`
	LastToolSummary string      `json:"lastToolSummary,omitempty"`
	LastToolStatus  string      `json:"lastToolStatus,omitempty"`
	LastToolAt      string      `json:"lastToolAt,omitempty"`
}

type SubagentTotals struct {
	Subagents int         `json:"subagents"`
	Messages  int64       `json:"messages"`
	Tokens    TokenCounts `json:"tokens"`
	CostUSD   float64     `json:"costUsd"`
}

type SubagentActivityResult struct {
	DBPath              string             `json:"dbPath"`
	SessionTable        string             `json:"sessionTable"`
	MessageSource       string             `json:"messageSource,omitempty"`
	PartsSource         string             `json:"partsSource,omitempty"`
	Filter              SubagentFilter     `json:"filter"`
	Count               int                `json:"count"`
	Matched             int                `json:"matched"`
	Truncated           bool               `json:"truncated"`
	ActiveWindowSeconds int                `json:"activeWindowSeconds"`
	Totals              SubagentTotals     `json:"totals"`
	Subagents           []SubagentActivity `json:"subagents"`
	Notes               []string           `json:"notes,omitempty"`
	GeneratedAt         string             `json:"generatedAt"`
}

type SubagentOptions struct {
	SinceMs    int64
	SinceLabel string
	Limit      int
	ParentID   string
	SessionID  string
	ActiveOnly bool
	DBPath     string
	Now        time.Time
}

type subagentMessageInfo struct {
	Messages        int64
	LastAssistantMs int64
}

type subagentToolInfo struct {
	Name    string
	Summary string
	Status  string
	AtMs    int64
}

var (
	toolSecretFlagRE = regexp.MustCompile(`(?i)(--?(?:token|secret|password|passwd|api[_-]?key|authorization|auth)\s+)\S+`)
	toolURLSecretRE  = regexp.MustCompile(`(?i)([?&][^=\s&]*(?:token|secret|key|password|passwd|auth|signature)[^=\s&]*=)[^&\s]*`)
	summarySpaceRE   = regexp.MustCompile(`\s+`)
)

func truncateRunes(s string, max int) string {
	if max <= 0 {
		return ""
	}
	runes := []rune(s)
	if len(runes) <= max {
		return s
	}
	return string(runes[:max]) + "…"
}

func redactExtendedSecrets(s string) string {
	s = redactSecrets(s)
	s = toolSecretFlagRE.ReplaceAllString(s, "${1}***")
	s = toolURLSecretRE.ReplaceAllString(s, "${1}***")
	return s
}

func sanitizeToolSummary(raw string) string {
	s := ansiRE.ReplaceAllString(raw, "")
	s = ctrlRE.ReplaceAllString(s, " ")
	s = summarySpaceRE.ReplaceAllString(s, " ")
	s = strings.TrimSpace(s)
	if s == "" {
		return ""
	}
	s = redactExtendedSecrets(s)
	return truncateRunes(s, maxToolSummaryRunes)
}

func safeToolArg(m map[string]any, keys ...string) string {
	for _, key := range keys {
		v, ok := m[key]
		if !ok || v == nil {
			continue
		}
		switch t := v.(type) {
		case string:
			if strings.TrimSpace(t) != "" {
				return t
			}
		case json.Number:
			return t.String()
		case float64:
			if t == float64(int64(t)) {
				return strconv.FormatInt(int64(t), 10)
			}
			return strconv.FormatFloat(t, 'f', -1, 64)
		case int:
			return strconv.Itoa(t)
		case int64:
			return strconv.FormatInt(t, 10)
		}
	}
	return ""
}

func summarizeToolInput(name string, input map[string]any) string {
	if len(input) == 0 {
		return ""
	}
	switch strings.ToLower(strings.TrimSpace(name)) {
	case "shell", "bash", "command", "terminal":
		if cmd := safeToolArg(input, "command"); cmd != "" {
			return sanitizeToolSummary(cmd)
		}
		return sanitizeToolSummary(safeToolArg(input, "workdir", "path"))
	case "read", "edit", "write", "notebook":
		return sanitizeToolSummary(safeToolArg(input, "path", "filePath", "file"))
	case "grep", "glob":
		pattern := safeToolArg(input, "pattern")
		path := safeToolArg(input, "path")
		if pattern != "" && path != "" {
			return sanitizeToolSummary(pattern + " in " + path)
		}
		if pattern != "" {
			return sanitizeToolSummary(pattern)
		}
		return sanitizeToolSummary(path)
	case "webfetch":
		return sanitizeToolSummary(safeToolArg(input, "url"))
	case "websearch":
		return sanitizeToolSummary(safeToolArg(input, "query"))
	case "skill":
		return sanitizeToolSummary(safeToolArg(input, "id", "name"))
	case "subagent":
		agent := safeToolArg(input, "agent")
		sid := safeToolArg(input, "sessionID", "sessionId")
		parts := make([]string, 0, 2)
		if agent != "" {
			parts = append(parts, "agent="+agent)
		}
		if sid != "" {
			parts = append(parts, "session="+sid)
		}
		return sanitizeToolSummary(strings.Join(parts, " "))
	case "execute":
		// Execute bodies are arbitrary code and can carry prose or secrets.
		return ""
	default:
		return sanitizeToolSummary(safeToolArg(input, "path", "filePath", "file", "pattern", "query", "url", "command", "id"))
	}
}

func parsePartTool(data string, ts int64) (subagentToolInfo, bool) {
	var raw struct {
		Type  string          `json:"type"`
		Name  string          `json:"name"`
		Tool  string          `json:"tool"`
		State json.RawMessage `json:"state"`
	}
	if err := json.Unmarshal([]byte(data), &raw); err != nil {
		return subagentToolInfo{}, false
	}
	if raw.Type != "" && raw.Type != "tool" {
		return subagentToolInfo{}, false
	}
	name := strings.TrimSpace(raw.Name)
	if name == "" {
		name = strings.TrimSpace(raw.Tool)
	}
	if name == "" {
		return subagentToolInfo{}, false
	}
	var state struct {
		Status string         `json:"status"`
		Input  map[string]any `json:"input"`
	}
	if len(raw.State) > 0 {
		if err := json.Unmarshal(raw.State, &state); err != nil {
			var statusOnly struct {
				Status string `json:"status"`
			}
			if json.Unmarshal(raw.State, &statusOnly) == nil {
				state.Status = statusOnly.Status
			}
		}
	}
	status := truncateRunes(redactSecrets(strings.TrimSpace(state.Status)), 40)
	return subagentToolInfo{
		Name:    truncateRunes(name, maxToolNameRunes),
		Summary: summarizeToolInput(name, state.Input),
		Status:  status,
		AtMs:    ts,
	}, true
}

func sqliteQuote(s string) string {
	return "'" + strings.ReplaceAll(s, "'", "''") + "'"
}

func sqliteInList(ids []string) string {
	quoted := make([]string, len(ids))
	for i, id := range ids {
		quoted[i] = sqliteQuote(id)
	}
	return strings.Join(quoted, ",")
}

func sqliteTimeExpr(cols map[string]bool) string {
	hasCreated := cols["time_created"]
	hasUpdated := cols["time_updated"]
	switch {
	case hasCreated && hasUpdated:
		return `COALESCE(NULLIF("time_updated",0), NULLIF("time_created",0), 0)`
	case hasUpdated:
		return `COALESCE("time_updated",0)`
	case hasCreated:
		return `COALESCE("time_created",0)`
	default:
		return "0"
	}
}

func loadSubagentSessionRows(ctx context.Context, db string) (rows []SessionRow, table string, notes []string, err error) {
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
	if !cols["parent_id"] {
		notes = append(notes, fmt.Sprintf("table %s has no parent_id column; no subagent sessions", table))
		return nil, table, notes, nil
	}
	textCols := []string{"id", "parent_id", "title", "directory", "path", "agent", "model"}
	intCols := []string{
		"tokens_input", "tokens_output", "tokens_reasoning",
		"tokens_cache_read", "tokens_cache_write",
		"time_created", "time_updated", "time_archived",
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
	query := fmt.Sprintf(`SELECT %s FROM "%s" WHERE TRIM(COALESCE("parent_id",'')) <> ''`, strings.Join(selects, ", "), table)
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
			Directory:        truncateRunes(strings.TrimSpace(anyString(r, "directory")), maxSubagentPathRunes),
			Path:             truncateRunes(strings.TrimSpace(anyString(r, "path")), maxSubagentPathRunes),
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
			Archived:         anyInt64(r, "time_archived") > 0,
		}
		if row.ID == "" || row.ParentID == "" || row.ParentID == row.ID {
			continue
		}
		rows = append(rows, row)
	}
	return rows, table, notes, nil
}

func loadSubagentMessages(ctx context.Context, db string, available map[string]bool, ids []string) (map[string]subagentMessageInfo, string, []string) {
	out := map[string]subagentMessageInfo{}
	if len(ids) == 0 {
		return out, "", nil
	}
	inList := sqliteInList(ids)
	if available[subagentMessageTable] {
		cols, err := tableColumns(ctx, db, subagentMessageTable)
		if err == nil && cols["session_id"] {
			if cols["type"] {
				timeExpr := sqliteTimeExpr(cols)
				assistantExpr := fmt.Sprintf(`CASE WHEN "type"='assistant' THEN %s ELSE 0 END`, timeExpr)
				query := fmt.Sprintf(`SELECT "session_id" AS session_id, SUM(CASE WHEN "type" IN ('user','assistant') THEN 1 ELSE 0 END) AS messages, MAX(%s) AS last_assistant FROM "%s" WHERE "session_id" IN (%s) GROUP BY "session_id"`, assistantExpr, subagentMessageTable, inList)
				rows, err := runSQLiteJSON(ctx, db, query)
				if err == nil {
					for _, r := range rows {
						id := anyString(r, "session_id")
						if id == "" {
							continue
						}
						info := out[id]
						info.Messages = anyInt64(r, "messages")
						info.LastAssistantMs = anyInt64(r, "last_assistant")
						out[id] = info
					}
					return out, subagentMessageTable, nil
				}
				note := "session_message query failed; falling back to legacy message table"
				legacy, source, notes := loadLegacyMessages(ctx, db, available, ids)
				if source != "" {
					return legacy, source, append([]string{note}, notes...)
				}
				return out, subagentMessageTable, []string{note}
			}
			query := fmt.Sprintf(`SELECT "session_id" AS session_id, COUNT(*) AS messages FROM "%s" WHERE "session_id" IN (%s) GROUP BY "session_id"`, subagentMessageTable, inList)
			rows, err := runSQLiteJSON(ctx, db, query)
			if err == nil {
				for _, r := range rows {
					if id := anyString(r, "session_id"); id != "" {
						out[id] = subagentMessageInfo{Messages: anyInt64(r, "messages")}
					}
				}
				return out, subagentMessageTable, []string{"session_message type column unavailable; messages count every row and lastAssistantAt is unavailable"}
			}
		}
	}
	return loadLegacyMessages(ctx, db, available, ids)
}

func loadLegacyMessages(ctx context.Context, db string, available map[string]bool, ids []string) (map[string]subagentMessageInfo, string, []string) {
	out := map[string]subagentMessageInfo{}
	inList := sqliteInList(ids)
	if !available[legacyMessageTable] {
		return out, "", []string{"message tables unavailable; message counts are 0"}
	}
	cols, err := tableColumns(ctx, db, legacyMessageTable)
	if err != nil || !cols["session_id"] {
		return out, "", []string{"legacy message table has no session_id; message counts are 0"}
	}
	timeExpr := sqliteTimeExpr(cols)
	query := fmt.Sprintf(`SELECT "session_id" AS session_id, COUNT(*) AS messages FROM "%s" WHERE "session_id" IN (%s) GROUP BY "session_id"`, legacyMessageTable, inList)
	rows, err := runSQLiteJSON(ctx, db, query)
	if err != nil {
		return out, "", []string{"legacy message query failed; message counts are 0"}
	}
	for _, r := range rows {
		id := anyString(r, "session_id")
		if id == "" {
			continue
		}
		out[id] = subagentMessageInfo{Messages: anyInt64(r, "messages")}
	}
	if cols["data"] && (cols["time_created"] || cols["time_updated"]) {
		detailQuery := fmt.Sprintf(`SELECT "session_id" AS session_id, %s AS ts, "data" AS data FROM "%s" WHERE "session_id" IN (%s) ORDER BY ts DESC LIMIT %d`, timeExpr, legacyMessageTable, inList, maxLegacyMessageRows)
		if detailRows, err := runSQLiteJSON(ctx, db, detailQuery); err == nil {
			for _, r := range detailRows {
				var meta struct {
					Role string `json:"role"`
					Type string `json:"type"`
				}
				if json.Unmarshal([]byte(anyString(r, "data")), &meta) != nil {
					continue
				}
				role := strings.ToLower(strings.TrimSpace(meta.Role))
				if role == "" {
					role = strings.ToLower(strings.TrimSpace(meta.Type))
				}
				if role != "assistant" {
					continue
				}
				id := anyString(r, "session_id")
				if id == "" {
					continue
				}
				info := out[id]
				if ts := anyInt64(r, "ts"); ts > info.LastAssistantMs {
					info.LastAssistantMs = ts
				}
				out[id] = info
			}
		}
	}
	return out, legacyMessageTable, []string{"messages count rows in legacy message table"}
}

func loadSubagentTools(ctx context.Context, db string, available map[string]bool, ids []string) (map[string]subagentToolInfo, string, []string) {
	out := map[string]subagentToolInfo{}
	if len(ids) == 0 {
		return out, "", nil
	}
	inList := sqliteInList(ids)
	for _, candidate := range []struct {
		name      string
		preferred bool
	}{
		{subagentPartsTable, true},
		{legacyPartsTable, false},
	} {
		if !available[candidate.name] {
			continue
		}
		cols, err := tableColumns(ctx, db, candidate.name)
		if err != nil || !cols["session_id"] || !cols["data"] {
			continue
		}
		timeExpr := sqliteTimeExpr(cols)
		if cols["type"] {
			query := fmt.Sprintf(`SELECT "session_id" AS session_id, MAX(%s) AS ts, "data" AS data FROM "%s" WHERE "session_id" IN (%s) AND "type"='tool' GROUP BY "session_id"`, timeExpr, candidate.name, inList)
			rows, err := runSQLiteJSON(ctx, db, query)
			if err != nil {
				return out, candidate.name, []string{fmt.Sprintf("tool part query failed on %s; last tool fields are unavailable", candidate.name)}
			}
			for _, r := range rows {
				id := anyString(r, "session_id")
				if id == "" {
					continue
				}
				if info, ok := parsePartTool(anyString(r, "data"), anyInt64(r, "ts")); ok {
					out[id] = info
				}
			}
			return out, candidate.name, nil
		}
		query := fmt.Sprintf(`SELECT "session_id" AS session_id, %s AS ts, "data" AS data FROM "%s" WHERE "session_id" IN (%s) ORDER BY ts DESC LIMIT %d`, timeExpr, candidate.name, inList, maxPartScanRows)
		rows, err := runSQLiteJSON(ctx, db, query)
		if err != nil {
			continue
		}
		seen := map[string]bool{}
		for _, r := range rows {
			id := anyString(r, "session_id")
			if id == "" || seen[id] {
				continue
			}
			if info, ok := parsePartTool(anyString(r, "data"), anyInt64(r, "ts")); ok {
				out[id] = info
				seen[id] = true
			}
		}
		var notes []string
		if len(rows) >= maxPartScanRows {
			notes = append(notes, fmt.Sprintf("tool part scan capped at %d rows on %s", maxPartScanRows, candidate.name))
		}
		return out, candidate.name, notes
	}
	return out, "", []string{"tool part tables unavailable; last tool fields are unavailable"}
}

func filterAndSortSubagentRows(rows []SessionRow, opts SubagentOptions, now time.Time) (selected []SessionRow, matched int, truncated bool) {
	limit := opts.Limit
	if limit <= 0 {
		limit = defaultSubagentLimit
	}
	if limit > maxSubagentLimit {
		limit = maxSubagentLimit
	}
	nowMs := now.UnixMilli()
	cutoffMs := nowMs - activeWindowMs
	parentID := strings.TrimSpace(opts.ParentID)
	sessionID := strings.TrimSpace(opts.SessionID)
	candidates := make([]SessionRow, 0, len(rows))
	for _, r := range rows {
		if r.ParentID == "" || r.ParentID == r.ID {
			continue
		}
		if parentID != "" && r.ParentID != parentID {
			continue
		}
		if sessionID != "" && r.ID != sessionID {
			continue
		}
		if opts.SinceMs > 0 && r.TimeUpdated < opts.SinceMs {
			continue
		}
		if opts.ActiveOnly && (r.Archived || r.TimeUpdated < cutoffMs) {
			continue
		}
		candidates = append(candidates, r)
	}
	sort.Slice(candidates, func(i, j int) bool {
		if candidates[i].TimeUpdated != candidates[j].TimeUpdated {
			return candidates[i].TimeUpdated > candidates[j].TimeUpdated
		}
		return candidates[i].ID < candidates[j].ID
	})
	matched = len(candidates)
	if len(candidates) > limit {
		candidates = candidates[:limit]
		truncated = true
	}
	return candidates, matched, truncated
}

func buildSubagentActivity(selected []SessionRow, messages map[string]subagentMessageInfo, tools map[string]subagentToolInfo, opts SubagentOptions, matched int, truncated bool, now time.Time, dbPath, table, messageSource, partsSource string, notes []string) SubagentActivityResult {
	limit := opts.Limit
	if limit <= 0 {
		limit = defaultSubagentLimit
	}
	if limit > maxSubagentLimit {
		limit = maxSubagentLimit
	}
	if dbPath == "" {
		dbPath = opts.DBPath
	}
	nowMs := now.UnixMilli()
	cutoffMs := nowMs - activeWindowMs
	result := SubagentActivityResult{
		DBPath:        dbPath,
		SessionTable:  table,
		MessageSource: messageSource,
		PartsSource:   partsSource,
		Filter: SubagentFilter{
			Since:      opts.SinceLabel,
			SinceMs:    opts.SinceMs,
			Limit:      limit,
			ParentID:   strings.TrimSpace(opts.ParentID),
			SessionID:  strings.TrimSpace(opts.SessionID),
			ActiveOnly: opts.ActiveOnly,
		},
		Matched:             matched,
		Truncated:           truncated,
		ActiveWindowSeconds: activeWindowMs / 1000,
		Subagents:           make([]SubagentActivity, 0, len(selected)),
		Notes:               append([]string(nil), notes...),
		GeneratedAt:         now.UTC().Format(time.RFC3339),
	}
	for _, r := range selected {
		msg := messages[r.ID]
		tool := tools[r.ID]
		lastActivityMs := r.TimeUpdated
		if msg.LastAssistantMs > lastActivityMs {
			lastActivityMs = msg.LastAssistantMs
		}
		if tool.AtMs > lastActivityMs {
			lastActivityMs = tool.AtMs
		}
		active := !r.Archived && r.TimeUpdated >= cutoffMs
		entry := SubagentActivity{
			SessionID:       r.ID,
			ParentID:        r.ParentID,
			Title:           truncateText(r.Title, 200),
			Directory:       truncateRunes(r.Directory, maxSubagentPathRunes),
			Worktree:        truncateRunes(r.Path, maxSubagentPathRunes),
			Agent:           r.Agent,
			Model:           r.Model,
			StartedAt:       msToRFC3339(r.TimeCreated),
			UpdatedAt:       msToRFC3339(r.TimeUpdated),
			LastActivityAt:  msToRFC3339(lastActivityMs),
			LastAssistantAt: msToRFC3339(msg.LastAssistantMs),
			TimeCreatedMs:   r.TimeCreated,
			TimeUpdatedMs:   r.TimeUpdated,
			DurationMs:      maxInt64(0, r.TimeUpdated-r.TimeCreated),
			Messages:        msg.Messages,
			Tokens:          r.Tokens(),
			CostUSD:         roundCost(r.Cost),
			Archived:        r.Archived,
			Active:          active,
			LastToolName:    tool.Name,
			LastToolSummary: sanitizeToolSummary(tool.Summary),
			LastToolStatus:  tool.Status,
			LastToolAt:      msToRFC3339(tool.AtMs),
		}
		result.Subagents = append(result.Subagents, entry)
		result.Totals.Messages += entry.Messages
		result.Totals.Tokens.Add(entry.Tokens)
		result.Totals.CostUSD += entry.CostUSD
		result.Totals.Subagents++
	}
	result.Totals.CostUSD = roundCost(result.Totals.CostUSD)
	result.Count = len(result.Subagents)
	return result
}

func computeSubagentActivity(rows []SessionRow, messages map[string]subagentMessageInfo, tools map[string]subagentToolInfo, opts SubagentOptions, now time.Time) SubagentActivityResult {
	selected, matched, truncated := filterAndSortSubagentRows(rows, opts, now)
	dbPath := opts.DBPath
	if dbPath == "" {
		dbPath = defaultOpenCodeDB()
	}
	return buildSubagentActivity(selected, messages, tools, opts, matched, truncated, now, dbPath, "", "", "", nil)
}

func subagentActivity(ctx context.Context, db string, opts SubagentOptions) (SubagentActivityResult, error) {
	if opts.DBPath == "" {
		opts.DBPath = db
	}
	if opts.DBPath == "" {
		opts.DBPath = defaultOpenCodeDB()
	}
	now := opts.Now
	if now.IsZero() {
		now = time.Now().UTC()
	}
	rows, table, notes, err := loadSubagentSessionRows(ctx, opts.DBPath)
	if err != nil {
		return SubagentActivityResult{}, err
	}
	tablesJSON, err := runSQLiteJSON(ctx, opts.DBPath, `SELECT name FROM sqlite_master WHERE type IN ('table','view') ORDER BY name`)
	if err != nil {
		return SubagentActivityResult{}, err
	}
	available := map[string]bool{}
	for _, name := range stringsFromRows(tablesJSON, "name") {
		available[strings.ToLower(name)] = true
	}
	selected, matched, truncated := filterAndSortSubagentRows(rows, opts, now)
	ids := make([]string, len(selected))
	for i, r := range selected {
		ids[i] = r.ID
	}
	messages, messageSource, messageNotes := loadSubagentMessages(ctx, opts.DBPath, available, ids)
	tools, partsSource, partNotes := loadSubagentTools(ctx, opts.DBPath, available, ids)
	notes = append(notes, messageNotes...)
	notes = append(notes, partNotes...)
	return buildSubagentActivity(selected, messages, tools, opts, matched, truncated, now, opts.DBPath, table, messageSource, partsSource, notes), nil
}
