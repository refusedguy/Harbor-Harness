package main

import (
	"context"
	"encoding/json"
	"fmt"
	"strconv"
	"strings"
	"time"
)

const (
	defaultMaxOutputChars = 32000
	maxMaxOutputChars     = 500000
)

type EnvConfig struct {
	Repo             string
	RepoRoot         string
	GraphPath        string
	DBPath           string
	NotesDBPath      string
	NotesProjectsDir string
	CallerSessionID  string
}

type ToolSpec struct {
	Name        string         `json:"name"`
	Description string         `json:"description"`
	InputSchema map[string]any `json:"inputSchema"`
}

type ToolCallResult struct {
	Content []ToolContent `json:"content"`
	IsError bool          `json:"isError,omitempty"`
}

type ToolContent struct {
	Type string `json:"type"`
	Text string `json:"text"`
}

func allToolSpecs() []ToolSpec {
	specs := []ToolSpec{
		{
			Name:        "session_notes",
			Description: "Read-only access to OpenCode session notes under ~/.local/share/opencode/projects/<cwd-slug>/<root-session-id>/. Caller is identified by MCP CallToolRequest _meta[\"ai.opencode/sessionID\"] when present, else the sessionId argument. A root/parent session may list/read its own session tree (own folder plus descendant subagent folders); a subagent may list/read only its own folder. Other project slug folders, path traversal, and symlink escapes are rejected. Actions: list files (metadata only, capped at 100) or read one bounded head of a file (default 4KiB/120 lines; raise maxBytes/maxLines or pass full for 32KiB/2000 lines); secrets are redacted; no writes.",
			InputSchema: map[string]any{
				"type": "object",
				"properties": map[string]any{
					"action": map[string]any{
						"type":        "string",
						"enum":        []string{"list", "read"},
						"default":     "list",
						"description": "list notes files recursively under the allowed session root, or read one note file (default list).",
					},
					"sessionId": map[string]any{
						"type":        "string",
						"description": "Caller session id used only when MCP _meta[\"ai.opencode/sessionID\"] is absent (CLI uses --session-id).",
					},
					"path": map[string]any{
						"type":        "string",
						"description": "Relative path inside the allowed session notes root: file path for read, optional subdirectory for list. Absolute paths, backslashes, and .. components are rejected.",
					},
					"maxBytes": map[string]any{
						"type":        "integer",
						"minimum":     1,
						"maximum":     maxNoteMaxBytes,
						"default":     defaultNoteMaxBytes,
						"description": "Maximum bytes read from a note file (default 4096, max 262144; pass full or raise this for more).",
					},
					"maxLines": map[string]any{
						"type":        "integer",
						"minimum":     1,
						"maximum":     maxNoteMaxLines,
						"default":     defaultNoteMaxLines,
						"description": "Maximum lines returned from a note file (default 120, max 2000; pass full or raise this for more).",
					},
					"full": map[string]any{
						"type":        "boolean",
						"default":     false,
						"description": "Opt in to a larger read window (32KiB/2000 lines) unless maxBytes/maxLines are explicitly set.",
					},
				},
				"additionalProperties": false,
			},
		},
		{
			Name:        "subagent_activity",
			Description: "Read-only recent child/subagent sessions from opencode.db with parent id, title, directory/worktree, agent, model, duration, message count, tokens/cost, last assistant time, and the latest tool name plus a redacted short command/target summary from tool parts. No message contents, prompts, or secrets are returned. Compact default limit 10 (max 200); filters: since, limit, parentId, sessionId, activeOnly.",
			InputSchema: map[string]any{
				"type": "object",
				"properties": map[string]any{
					"since": map[string]any{
						"type":        "string",
						"description": "Only include child sessions updated at or after this time: RFC3339, YYYY-MM-DD, a duration like 30m, 24h or 7d, or unix seconds/milliseconds. Omit for all child sessions.",
					},
					"limit": map[string]any{
						"type":        "integer",
						"minimum":     1,
						"maximum":     maxSubagentLimit,
						"default":     defaultSubagentLimit,
						"description": "Maximum child sessions to return (default 10, max 200; newest updated first).",
					},
					"parentId": map[string]any{
						"type":        "string",
						"description": "Only return direct child sessions whose parent_id equals this session id.",
					},
					"sessionId": map[string]any{
						"type":        "string",
						"description": "Only return this exact child session id.",
					},
					"activeOnly": map[string]any{
						"type":        "boolean",
						"default":     false,
						"description": "Only return non-archived child sessions updated within the last 5 minutes.",
					},
				},
				"additionalProperties": false,
			},
		},
		{
			Name:        "subagent_trace",
			Description: "Read-only action trace analyzer for an OpenCode session (child/subagent or root) from opencode.db. Compact defaults: maxEvents 40, top lists 5, maxTextChars 200, output preview off (raise maxEvents/maxTextChars or includeOutputPreview=true for detail). Returns session summary (metadata, wall time, cost, tokens/cache ratio, cost per minute/tool call, message/tool counts, tool durations, shell command categories, edit/write vs shell/python-edit counts, read/search output volume, output size buckets, wait/watch wall time, phase breakdown, milestones, commit count/dirty phase, CI metrics, PR/merge/cleanup and self-merge indicators, repeated commands/file reads), a bounded chronological tool timeline with redacted input summaries and conservative suspected-failure reasons, top outputs, top slow tools, and actionable flags. No message prose, reasoning content, full script bodies, or secrets. Defaults to newest matching child session when sessionId is omitted.",
			InputSchema: map[string]any{
				"type": "object",
				"properties": map[string]any{
					"sessionId": map[string]any{
						"type":        "string",
						"description": "Target session id to trace (child or root). Omit to select the most recently updated child session matching parentId/since.",
					},
					"parentId": map[string]any{
						"type":        "string",
						"description": "Optional parent session id filter used only when choosing a default child session.",
					},
					"since": map[string]any{
						"type":        "string",
						"description": "Optional time filter used only when choosing a default child session (RFC3339, YYYY-MM-DD, 24h, 7d, or unix seconds/ms).",
					},
					"limit": map[string]any{
						"type":        "integer",
						"minimum":     1,
						"maximum":     maxTraceLimit,
						"default":     defaultTraceLimit,
						"description": "Maximum candidate child sessions returned in selection.candidates when sessionId is omitted (default 20, max 200).",
					},
					"maxEvents": map[string]any{
						"type":        "integer",
						"minimum":     1,
						"maximum":     maxTraceMaxEvents,
						"default":     defaultTraceMaxEvents,
						"description": "Maximum chronological timeline events to return (default 40, max 1000).",
					},
					"maxTextChars": map[string]any{
						"type":        "integer",
						"minimum":     1,
						"maximum":     maxTraceMaxTextChars,
						"default":     defaultTraceMaxTextChars,
						"description": "Maximum characters per input summary, failure summary, or output preview (default 200, max 2000).",
					},
					"includeOutputPreview": map[string]any{
						"type":        "boolean",
						"default":     false,
						"description": "Include bounded, redacted tool output previews (default false).",
					},
				},
				"additionalProperties": false,
			},
		},
		{
			Name:        "notes_search",
			Description: "Search local OpenCode markdown session notes through a derived FTS5 SQLite cache (default ~/.cache/harbor-insights/notes.db, env HARBOR_NOTES_DB / CLI --notes-db). Read-only toward note files and opencode.db; auto-syncs idempotently (hash-keyed upsert, removes deleted/stale rows in scanned scope; rebuild flag) and validates optional simple frontmatter (title/status/tags/updated) or first-heading fallback, skipping malformed files with diagnostics. Default scope is the caller's project slug (from MCP _meta sessionID or sessionId/--session-id) and own session tree (root: tree; subagent: own folder); other project slugs require explicit allProjects/--all-projects. Returns bounded redacted snippets/paths/metadata, never whole files by default; filters: query, project, session, topic, status, tag, limit, maxSnippetChars, allProjects, rebuild.",
			InputSchema: map[string]any{
				"type": "object",
				"properties": map[string]any{
					"query": map[string]any{
						"type":        "string",
						"description": "FTS5 query terms (space-separated, implicit AND; wrap phrase in quotes or end term with * for prefix). Empty query lists recent notes matching filters.",
					},
					"sessionId": map[string]any{
						"type":        "string",
						"description": "Caller session id used only when MCP _meta[\"ai.opencode/sessionID\"] is absent.",
					},
					"project": map[string]any{
						"type":        "string",
						"description": "Optional project slug filter (must match caller project unless allProjects is true).",
					},
					"session": map[string]any{
						"type":        "string",
						"description": "Optional session id filter inside the allowed caller scope.",
					},
					"topic": map[string]any{
						"type":        "string",
						"description": "Optional case-insensitive substring filter on topic/path.",
					},
					"status": map[string]any{
						"type":        "string",
						"description": "Optional case-insensitive exact status filter (e.g. READY_FOR_MERGE).",
					},
					"tag": map[string]any{
						"type":        "string",
						"description": "Optional exact tag filter.",
					},
					"limit": map[string]any{
						"type":        "integer",
						"minimum":     1,
						"maximum":     maxNotesSearchLimit,
						"default":     defaultNotesSearchLimit,
						"description": "Maximum results (default 20, max 100).",
					},
					"maxSnippetChars": map[string]any{
						"type":        "integer",
						"minimum":     20,
						"maximum":     maxNotesSnippet,
						"default":     defaultNotesSnippet,
						"description": "Maximum characters per returned snippet (default 240, max 2000).",
					},
					"allProjects": map[string]any{
						"type":        "boolean",
						"default":     false,
						"description": "Explicit owner opt-in to sync/search all project slugs (default false: caller project/session scope only).",
					},
					"rebuild": map[string]any{
						"type":        "boolean",
						"default":     false,
						"description": "Clear notes cache rows for the scanned scope and reinsert valid files.",
					},
				},
				"additionalProperties": false,
			},
		},
		{
			Name:        "worktree_status",
			Description: "Read-only git inspection of Harbor worktrees: path, branch, HEAD sha/subject, detached/bare/locked state, dirty file count, staged/unstaged/untracked diffstat, and the worktree list. Compact defaults cap the worktree list at 20 entries with a note when truncated. Uses read-only git commands only and never mutates git state.",
			InputSchema: map[string]any{
				"type": "object",
				"properties": map[string]any{
					"repo": map[string]any{
						"type":        "string",
						"description": "Optional repository or worktree root path. Defaults to HARBOR_REPO_ROOT, then the git worktree root detected from the current working directory.",
					},
				},
				"additionalProperties": false,
			},
		},
		{
			Name:        "pr_status",
			Description: "Read-only GitHub pull request and check status via gh api GET endpoints. Returns number, title, branch, base branch, head SHA, state, draft, mergeable/mergeStateStatus when available, updatedAt, URL, and check rollup names/status/conclusion. Filters: number, branch/head alias, includeClosed, limit.",
			InputSchema: map[string]any{
				"type": "object",
				"properties": map[string]any{
					"repo": map[string]any{
						"type":        "string",
						"description": "GitHub repo as owner/name (default refusedguy/Harbor-Harness, or HARBOR_GITHUB_REPO).",
					},
					"number": map[string]any{
						"type":        []string{"integer", "string"},
						"description": "Fetch one specific PR number instead of listing open PRs.",
					},
					"branch": map[string]any{
						"type":        "string",
						"description": "Head branch filter (exact, case-insensitive).",
					},
					"head": map[string]any{
						"type":        "string",
						"description": "Alias for branch (used when branch is omitted).",
					},
					"includeClosed": map[string]any{
						"type":        "boolean",
						"default":     false,
						"description": "Include closed and merged PRs when listing (default false: open PRs only).",
					},
					"limit": map[string]any{
						"type":        "integer",
						"minimum":     1,
						"maximum":     maxPRLimit,
						"default":     defaultPRLimit,
						"description": "Maximum PRs to return (default 10, max 50; newest updated first).",
					},
					"maxFiles": map[string]any{
						"type":        "integer",
						"minimum":     1,
						"maximum":     maxPRFiles,
						"default":     defaultPRFiles,
						"description": "Maximum changed files to fetch per PR from /pulls/{n}/files (default 20, max 200; paginated bounded). Checks are capped at 50.",
					},
					"includeDiff": map[string]any{
						"type":        "boolean",
						"default":     false,
						"description": "Include truncated per-file patch text (default false; patches are redacted and capped at 2000 characters per file).",
					},
				},
				"additionalProperties": false,
			},
		},
		{
			Name:        "sessions_stats",
			Description: "Read-only aggregate of local OpenCode sessions from opencode.db: duration, input/output/reasoning/cache tokens, cost, and message count per session. Child subagent sessions are aggregated into their root parent by default. Compact by default (root summaries with childCount only; pass detail=true for per-child breakdown). No secrets or message contents are returned.",
			InputSchema: map[string]any{
				"type": "object",
				"properties": map[string]any{
					"since": map[string]any{
						"type":        "string",
						"description": "Only include session trees active at or after this time: RFC3339, YYYY-MM-DD, a duration like 24h or 7d, or unix seconds/milliseconds. Omit for all sessions.",
					},
					"limit": map[string]any{
						"type":        "integer",
						"minimum":     1,
						"maximum":     maxSessionLimit,
						"default":     defaultSessionLimit,
						"description": "Maximum number of root sessions to return (default 20, max 200).",
					},
					"sessionId": map[string]any{
						"type":        "string",
						"description": "Only return the session tree containing this session id; a child id returns its aggregated root parent.",
					},
					"aggregateChildren": map[string]any{
						"type":        "boolean",
						"default":     true,
						"description": "Aggregate descendant subagent sessions into their root parent (default true). Set false to list each session separately.",
					},
					"detail": map[string]any{
						"type":        "boolean",
						"default":     false,
						"description": "Include per-child breakdown detail (default false: compact summaries with childCount only).",
					},
				},
				"additionalProperties": false,
			},
		},
		{
			Name:        "ci_run_status",
			Description: "Query recent GitHub Actions workflow runs and their jobs via the read-only gh API. Returns concise status, timing, failed steps, PR/branch/headSha, and run/job links. Compact defaults: limit 5, jobs capped at 15 per run with totalJobs/jobsTruncated; filters: workflow, branch, runId, limit, includeJobs.",
			InputSchema: map[string]any{
				"type": "object",
				"properties": map[string]any{
					"repo": map[string]any{
						"type":        "string",
						"description": "GitHub repo as owner/name (default refusedguy/Harbor-Harness, or HARBOR_GITHUB_REPO).",
					},
					"workflow": map[string]any{
						"type":        "string",
						"description": "Workflow name, path/file name (ci.yml, ci, docs), or numeric workflow id.",
					},
					"branch": map[string]any{
						"type":        "string",
						"description": "Head branch filter (exact, case-insensitive, e.g. dev or w16/agent-observability-mcp).",
					},
					"runId": map[string]any{
						"type":        []string{"integer", "string"},
						"description": "Fetch one specific run id instead of listing recent runs.",
					},
					"limit": map[string]any{
						"type":        "integer",
						"minimum":     1,
						"maximum":     maxCIRunLimit,
						"default":     defaultCIRunLimit,
						"description": "Maximum runs to return (default 5, max 50; newest first).",
					},
					"includeJobs": map[string]any{
						"type":        "boolean",
						"default":     true,
						"description": "Include per-run job summaries and failed step names (default true).",
					},
				},
				"additionalProperties": false,
			},
		},
		{
			Name:        "ci_failure_findings",
			Description: "Summarize failed jobs/steps for a run and return compact trimmed error excerpts from failed job logs (filters ##[error], errors, failed tests; caps lines/chars; redacts secrets) with run and job links. Compact defaults: maxJobs 3, 30 lines/2000 chars per job; raise them for more. Defaults to the latest failed run matching workflow/branch.",
			InputSchema: map[string]any{
				"type": "object",
				"properties": map[string]any{
					"repo": map[string]any{
						"type":        "string",
						"description": "GitHub repo as owner/name (default refusedguy/Harbor-Harness, or HARBOR_GITHUB_REPO).",
					},
					"runId": map[string]any{
						"type":        []string{"integer", "string"},
						"description": "Run id to inspect. Omit to select the latest failed run matching workflow/branch.",
					},
					"workflow": map[string]any{
						"type":        "string",
						"description": "Workflow filter used when selecting the latest failed run (name, ci.yml, ci, or id).",
					},
					"branch": map[string]any{
						"type":        "string",
						"description": "Branch filter used when selecting the latest failed run.",
					},
					"maxJobs": map[string]any{
						"type":        "integer",
						"minimum":     1,
						"maximum":     maxFailureJobs,
						"default":     defaultFailureJobs,
						"description": "Maximum failed jobs to inspect (default 3, max 20).",
					},
					"maxLinesPerJob": map[string]any{
						"type":        "integer",
						"minimum":     1,
						"maximum":     maxMaxLines,
						"default":     defaultMaxLines,
						"description": "Maximum error lines per job excerpt (default 30, max 300).",
					},
					"maxCharsPerJob": map[string]any{
						"type":        "integer",
						"minimum":     200,
						"maximum":     maxMaxChars,
						"default":     defaultMaxChars,
						"description": "Maximum characters per job excerpt (default 2000, max 20000).",
					},
				},
				"additionalProperties": false,
			},
		},
		{
			Name:        "project_affected",
			Description: "Return affected Harbor projects and test projects for changed files using the CI project-graph.json artifact. Uses reverse project-reference closure. Compact defaults cap each list at 50 items (limit max 500) with totals and truncated/hasMore flags. Conservative fallback: returns every project and test (capped) when input is ambiguous. Missing artifact returns download instructions.",
			InputSchema: map[string]any{
				"type": "object",
				"properties": map[string]any{
					"files": map[string]any{
						"type":        "array",
						"items":       map[string]any{"type": "string"},
						"description": "Changed file paths relative to the repository root (or absolute paths inside a project directory).",
					},
					"graph": map[string]any{
						"type":        "string",
						"description": "Optional explicit path to project-graph.json. Defaults to --graph, HARBOR_PROJECT_GRAPH, then the user cache path.",
					},
					"limit": map[string]any{
						"type":        "integer",
						"minimum":     1,
						"maximum":     maxAffectedLimit,
						"default":     defaultAffectedLimit,
						"description": "Maximum items per result list (default 50, max 500); totals and truncated/hasMore flags are preserved.",
					},
				},
				"additionalProperties": false,
			},
		},
	}
	for i := range specs {
		props, _ := specs[i].InputSchema["properties"].(map[string]any)
		if props == nil {
			props = map[string]any{}
			specs[i].InputSchema["properties"] = props
		}
		if _, exists := props["maxOutputChars"]; !exists {
			props["maxOutputChars"] = map[string]any{
				"type":        "integer",
				"minimum":     1000,
				"maximum":     maxMaxOutputChars,
				"default":     defaultMaxOutputChars,
				"description": "Server-side output cap in characters. If the encoded JSON exceeds this, the tool returns a bounded JSON envelope with truncated=true and a preview (default 32000, max 500000).",
			}
		}
	}
	return specs
}

func argString(args map[string]any, key string) string {
	if args == nil {
		return ""
	}
	v, ok := args[key]
	if !ok || v == nil {
		return ""
	}
	switch t := v.(type) {
	case string:
		return strings.TrimSpace(t)
	case json.Number:
		return t.String()
	case float64:
		return strconv.FormatFloat(t, 'f', -1, 64)
	case int:
		return strconv.Itoa(t)
	default:
		return strings.TrimSpace(fmt.Sprint(t))
	}
}

func argInt(args map[string]any, key string, def int) int {
	if args == nil {
		return def
	}
	v, ok := args[key]
	if !ok || v == nil {
		return def
	}
	switch t := v.(type) {
	case float64:
		return int(t)
	case int:
		return t
	case json.Number:
		if i, err := t.Int64(); err == nil {
			return int(i)
		}
		if f, err := t.Float64(); err == nil {
			return int(f)
		}
	case string:
		if i, err := strconv.Atoi(strings.TrimSpace(t)); err == nil {
			return i
		}
	}
	return def
}

func argInt64(args map[string]any, key string) int64 {
	if args == nil {
		return 0
	}
	v, ok := args[key]
	if !ok || v == nil {
		return 0
	}
	switch t := v.(type) {
	case float64:
		return int64(t)
	case int:
		return int64(t)
	case json.Number:
		if i, err := t.Int64(); err == nil {
			return i
		}
	case string:
		if i, err := strconv.ParseInt(strings.TrimSpace(t), 10, 64); err == nil {
			return i
		}
	}
	return 0
}

func argBool(args map[string]any, key string, def bool) bool {
	if args == nil {
		return def
	}
	v, ok := args[key]
	if !ok || v == nil {
		return def
	}
	switch t := v.(type) {
	case bool:
		return t
	case string:
		if b, err := strconv.ParseBool(strings.TrimSpace(t)); err == nil {
			return b
		}
	case float64:
		return t != 0
	}
	return def
}

func argStringSlice(args map[string]any, key string) []string {
	if args == nil {
		return nil
	}
	v, ok := args[key]
	if !ok || v == nil {
		return nil
	}
	switch t := v.(type) {
	case []any:
		out := make([]string, 0, len(t))
		for _, item := range t {
			if s, ok := item.(string); ok && strings.TrimSpace(s) != "" {
				out = append(out, strings.TrimSpace(s))
			}
		}
		return out
	case []string:
		return append([]string(nil), t...)
	case string:
		if strings.TrimSpace(t) != "" {
			return []string{strings.TrimSpace(t)}
		}
	}
	return nil
}

func handleSessionNotes(ctx context.Context, args map[string]any, env EnvConfig) (any, error) {
	action := argString(args, "action")
	if action == "" {
		action = "list"
	}
	caller := strings.TrimSpace(env.CallerSessionID)
	if caller == "" {
		caller = argString(args, "sessionId")
		if caller == "" {
			caller = argString(args, "session_id")
		}
	}
	pathArg := argString(args, "path")
	if pathArg == "" {
		pathArg = argString(args, "file")
	}
	opts := SessionNotesOptions{
		Action:          action,
		CallerSessionID: caller,
		Path:            pathArg,
		MaxBytes:        argInt(args, "maxBytes", defaultNoteMaxBytes),
		MaxLines:        argInt(args, "maxLines", defaultNoteMaxLines),
		DBPath:          env.DBPath,
	}
	if argBool(args, "full", false) {
		if _, ok := args["maxBytes"]; !ok {
			opts.MaxBytes = 32 * 1024
		}
		if _, ok := args["maxLines"]; !ok {
			opts.MaxLines = 2000
		}
	}
	cctx, cancel := context.WithTimeout(ctx, 30*time.Second)
	defer cancel()
	return sessionNotes(cctx, opts)
}

func handleSubagentActivity(ctx context.Context, args map[string]any, env EnvConfig) (any, error) {
	sinceLabel := argString(args, "since")
	sinceMs, err := parseSince(sinceLabel, time.Now().UTC())
	if err != nil {
		return nil, err
	}
	parentID := argString(args, "parentId")
	if parentID == "" {
		parentID = argString(args, "parent_id")
	}
	sessionID := argString(args, "sessionId")
	if sessionID == "" {
		sessionID = argString(args, "session_id")
	}
	opts := SubagentOptions{
		SinceMs:    sinceMs,
		SinceLabel: sinceLabel,
		Limit:      argInt(args, "limit", defaultSubagentLimit),
		ParentID:   parentID,
		SessionID:  sessionID,
		ActiveOnly: argBool(args, "activeOnly", false),
		DBPath:     env.DBPath,
	}
	cctx, cancel := context.WithTimeout(ctx, 45*time.Second)
	defer cancel()
	return subagentActivity(cctx, opts.DBPath, opts)
}

func handleSubagentTrace(ctx context.Context, args map[string]any, env EnvConfig) (any, error) {
	sessionID := argString(args, "sessionId")
	if sessionID == "" {
		sessionID = argString(args, "session_id")
	}
	parentID := argString(args, "parentId")
	if parentID == "" {
		parentID = argString(args, "parent_id")
	}
	sinceLabel := argString(args, "since")
	sinceMs, err := parseSince(sinceLabel, time.Now().UTC())
	if err != nil {
		return nil, err
	}
	opts := TraceOptions{
		SessionID:            sessionID,
		ParentID:             parentID,
		SinceMs:              sinceMs,
		SinceLabel:           sinceLabel,
		Limit:                argInt(args, "limit", defaultTraceLimit),
		MaxEvents:            argInt(args, "maxEvents", defaultTraceMaxEvents),
		MaxTextChars:         argInt(args, "maxTextChars", defaultTraceMaxTextChars),
		IncludeOutputPreview: argBool(args, "includeOutputPreview", false),
		DBPath:               env.DBPath,
	}
	cctx, cancel := context.WithTimeout(ctx, 60*time.Second)
	defer cancel()
	return subagentTrace(cctx, opts.DBPath, opts)
}

func handleNotesSearch(ctx context.Context, args map[string]any, env EnvConfig) (any, error) {
	caller := strings.TrimSpace(env.CallerSessionID)
	if caller == "" {
		caller = argString(args, "sessionId")
		if caller == "" {
			caller = argString(args, "session_id")
		}
	}
	opts := NotesSearchOptions{
		Query:           argString(args, "query"),
		CallerSessionID: caller,
		ProjectFilter:   argString(args, "project"),
		SessionFilter:   argString(args, "session"),
		TopicFilter:     argString(args, "topic"),
		StatusFilter:    argString(args, "status"),
		TagFilter:       argString(args, "tag"),
		Limit:           argInt(args, "limit", defaultNotesSearchLimit),
		MaxSnippetChars: argInt(args, "maxSnippetChars", defaultNotesSnippet),
		AllProjects:     argBool(args, "allProjects", false),
		Rebuild:         argBool(args, "rebuild", false),
		DBPath:          env.DBPath,
		NotesDBPath:     env.NotesDBPath,
		ProjectsDir:     env.NotesProjectsDir,
	}
	cctx, cancel := context.WithTimeout(ctx, 120*time.Second)
	defer cancel()
	return notesSearch(cctx, opts)
}

func handleWorktreeStatus(ctx context.Context, args map[string]any, env EnvConfig) (any, error) {
	repoArg := argString(args, "repo")
	if repoArg == "" {
		repoArg = env.RepoRoot
	}
	cctx, cancel := context.WithTimeout(ctx, 60*time.Second)
	defer cancel()
	return worktreeStatus(cctx, repoArg)
}

func handlePRStatus(ctx context.Context, args map[string]any, env EnvConfig) (any, error) {
	repo := resolveRepo(argString(args, "repo"), env.Repo)
	branch := argString(args, "branch")
	if branch == "" {
		branch = argString(args, "head")
	}
	number := argInt(args, "number", 0)
	if number == 0 {
		number = argInt(args, "pr", 0)
	}
	if number < 0 {
		return nil, fmt.Errorf("number must be positive")
	}
	filter := PRFilter{
		Number:        number,
		Branch:        branch,
		IncludeClosed: argBool(args, "includeClosed", false),
	}
	limit := argInt(args, "limit", defaultPRLimit)
	opts := PRStatusOptions{
		IncludeDiff: argBool(args, "includeDiff", false),
		MaxFiles:    argInt(args, "maxFiles", defaultPRFiles),
	}
	cctx, cancel := context.WithTimeout(ctx, 150*time.Second)
	defer cancel()
	return prStatus(cctx, repo, filter, limit, opts)
}

func handleSessionsStats(ctx context.Context, args map[string]any, env EnvConfig) (any, error) {
	sinceLabel := argString(args, "since")
	sinceMs, err := parseSince(sinceLabel, time.Now().UTC())
	if err != nil {
		return nil, err
	}
	limit := argInt(args, "limit", defaultSessionLimit)
	aggregate := argBool(args, "aggregateChildren", true)
	if _, ok := args["aggregateChildren"]; !ok {
		if _, alias := args["includeChildren"]; alias {
			aggregate = argBool(args, "includeChildren", true)
		}
	}
	opts := SessionStatsOptions{
		SinceMs:           sinceMs,
		SinceLabel:        sinceLabel,
		Limit:             limit,
		SessionID:         argString(args, "sessionId"),
		AggregateChildren: aggregate,
		Compact:           !argBool(args, "detail", false),
		DBPath:            env.DBPath,
	}
	cctx, cancel := context.WithTimeout(ctx, 45*time.Second)
	defer cancel()
	return sessionsStats(cctx, opts.DBPath, opts)
}

func handleCIRunStatus(ctx context.Context, args map[string]any, env EnvConfig) (any, error) {
	repo := resolveRepo(argString(args, "repo"), env.Repo)
	filter := RunFilter{
		Workflow: argString(args, "workflow"),
		Branch:   argString(args, "branch"),
		RunID:    argInt64(args, "runId"),
	}
	limit := argInt(args, "limit", defaultCIRunLimit)
	includeJobs := argBool(args, "includeJobs", true)
	cctx, cancel := context.WithTimeout(ctx, 150*time.Second)
	defer cancel()
	return ciRunStatus(cctx, repo, filter, limit, includeJobs)
}

func handleCIFailureFindings(ctx context.Context, args map[string]any, env EnvConfig) (any, error) {
	repo := resolveRepo(argString(args, "repo"), env.Repo)
	filter := RunFilter{
		Workflow: argString(args, "workflow"),
		Branch:   argString(args, "branch"),
		RunID:    argInt64(args, "runId"),
	}
	maxJobs := argInt(args, "maxJobs", defaultFailureJobs)
	maxLines := argInt(args, "maxLinesPerJob", defaultMaxLines)
	maxChars := argInt(args, "maxCharsPerJob", defaultMaxChars)
	cctx, cancel := context.WithTimeout(ctx, 240*time.Second)
	defer cancel()
	return failureFindings(cctx, repo, filter, maxJobs, maxLines, maxChars)
}

func handleProjectAffected(args map[string]any, env EnvConfig) (any, error) {
	files := argStringSlice(args, "files")
	if len(files) == 0 {
		if f := argString(args, "file"); f != "" {
			files = []string{f}
		}
	}
	graphPath := resolveGraphPath(argString(args, "graph"), env.GraphPath)
	g, err := loadProjectGraph(graphPath)
	if err != nil {
		return nil, err
	}
	return capAffectedResult(computeAffected(g, graphPath, files), argInt(args, "limit", defaultAffectedLimit)), nil
}

func callTool(ctx context.Context, name string, args map[string]any, env EnvConfig) (any, error) {
	switch name {
	case "session_notes":
		return handleSessionNotes(ctx, args, env)
	case "notes_search":
		return handleNotesSearch(ctx, args, env)
	case "subagent_activity":
		return handleSubagentActivity(ctx, args, env)
	case "subagent_trace":
		return handleSubagentTrace(ctx, args, env)
	case "worktree_status":
		return handleWorktreeStatus(ctx, args, env)
	case "pr_status":
		return handlePRStatus(ctx, args, env)
	case "sessions_stats":
		return handleSessionsStats(ctx, args, env)
	case "ci_run_status":
		return handleCIRunStatus(ctx, args, env)
	case "ci_failure_findings":
		return handleCIFailureFindings(ctx, args, env)
	case "project_affected":
		return handleProjectAffected(args, env)
	default:
		return nil, fmt.Errorf("unknown tool %q", name)
	}
}

func boundedToolResultText(v any, maxChars int) (ToolCallResult, error) {
	if maxChars <= 0 {
		maxChars = defaultMaxOutputChars
	}
	if maxChars > maxMaxOutputChars {
		maxChars = maxMaxOutputChars
	}
	data, err := json.Marshal(v)
	if err != nil {
		return ToolCallResult{}, err
	}
	if len(data) <= maxChars {
		return ToolCallResult{Content: []ToolContent{{Type: "text", Text: string(data)}}}, nil
	}
	previewLimit := maxChars - 250
	if previewLimit < 200 {
		previewLimit = maxChars / 2
	}
	raw := string(data)
	if len(raw) > previewLimit*4 {
		raw = raw[:previewLimit*4]
	}
	preview := redactSecrets(truncateRunes(raw, previewLimit))
	envelope := map[string]any{
		"truncated":      true,
		"reason":         "tool output exceeded maxOutputChars",
		"originalChars":  len(data),
		"maxOutputChars": maxChars,
		"preview":        preview,
	}
	enc, err := json.Marshal(envelope)
	if err != nil {
		return ToolCallResult{}, err
	}
	return ToolCallResult{Content: []ToolContent{{Type: "text", Text: string(enc)}}}, nil
}

func toolResultText(v any) (ToolCallResult, error) {
	data, err := json.Marshal(v)
	if err != nil {
		return ToolCallResult{}, err
	}
	return ToolCallResult{Content: []ToolContent{{Type: "text", Text: string(data)}}}, nil
}

func toolErrorResult(err error) ToolCallResult {
	return ToolCallResult{
		Content: []ToolContent{{Type: "text", Text: redactSecrets(err.Error())}},
		IsError: true,
	}
}
