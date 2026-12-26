package main

import (
	"context"
	"encoding/json"
	"fmt"
	"strconv"
	"strings"
	"time"
)

type EnvConfig struct {
	Repo            string
	RepoRoot        string
	GraphPath       string
	DBPath          string
	CallerSessionID string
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
	return []ToolSpec{
		{
			Name:        "session_notes",
			Description: "Read-only access to OpenCode session notes under ~/.local/share/opencode/projects/<cwd-slug>/<root-session-id>/. Caller is identified by MCP CallToolRequest _meta[\"ai.opencode/sessionID\"] when present, else the sessionId argument. A root/parent session may list/read its own session tree (own folder plus descendant subagent folders); a subagent may list/read only its own folder. Other project slug folders, path traversal, and symlink escapes are rejected. Actions: list files or read one bounded file with maxBytes/maxLines; secrets are redacted; no writes.",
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
						"description": "Maximum bytes read from a note file (default 32768, max 262144).",
					},
					"maxLines": map[string]any{
						"type":        "integer",
						"minimum":     1,
						"maximum":     maxNoteMaxLines,
						"default":     defaultNoteMaxLines,
						"description": "Maximum lines returned from a note file (default 400, max 2000).",
					},
				},
				"additionalProperties": false,
			},
		},
		{
			Name:        "subagent_activity",
			Description: "Read-only recent child/subagent sessions from opencode.db with parent id, title, directory/worktree, agent, model, duration, message count, tokens/cost, last assistant time, and the latest tool name plus a redacted short command/target summary from tool parts. No message contents, prompts, or secrets are returned. Filters: since, limit, parentId, sessionId, activeOnly.",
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
						"description": "Maximum child sessions to return (default 20, max 200; newest updated first).",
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
			Name:        "worktree_status",
			Description: "Read-only git inspection of Harbor worktrees: path, branch, HEAD sha/subject, detached/bare/locked state, dirty file count, staged/unstaged/untracked diffstat, and the worktree list. Uses read-only git commands only and never mutates git state.",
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
						"description": "Maximum changed files to fetch per PR from /pulls/{n}/files (default 50, max 200; paginated bounded).",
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
			Description: "Read-only aggregate of local OpenCode sessions from opencode.db: duration, input/output/reasoning/cache tokens, cost, and message count per session. Child subagent sessions are aggregated into their root parent by default. No secrets or message contents are returned.",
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
				},
				"additionalProperties": false,
			},
		},
		{
			Name:        "ci_run_status",
			Description: "Query recent GitHub Actions workflow runs and their jobs via the read-only gh API. Returns concise status, timing, failed steps, PR/branch/headSha, and run/job links. Filters: workflow, branch, runId, limit.",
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
						"description": "Maximum runs to return (default 10, max 50; newest first).",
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
			Description: "Summarize failed jobs/steps for a run and return compact trimmed error excerpts from failed job logs (filters ##[error], errors, failed tests; caps lines/chars; redacts secrets) with run and job links. Defaults to the latest failed run matching workflow/branch.",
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
						"description": "Maximum failed jobs to inspect (default 5, max 20).",
					},
					"maxLinesPerJob": map[string]any{
						"type":        "integer",
						"minimum":     1,
						"maximum":     maxMaxLines,
						"default":     defaultMaxLines,
						"description": "Maximum error lines per job excerpt (default 60, max 300).",
					},
					"maxCharsPerJob": map[string]any{
						"type":        "integer",
						"minimum":     200,
						"maximum":     maxMaxChars,
						"default":     defaultMaxChars,
						"description": "Maximum characters per job excerpt (default 6000, max 20000).",
					},
				},
				"additionalProperties": false,
			},
		},
		{
			Name:        "project_affected",
			Description: "Return affected Harbor projects and test projects for changed files using the CI project-graph.json artifact. Uses reverse project-reference closure. Conservative fallback: returns every project and test when input is ambiguous (unknown file, no files, unresolved graph). Missing artifact returns download instructions.",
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
				},
				"additionalProperties": false,
			},
		},
	}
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
	return computeAffected(g, graphPath, files), nil
}

func callTool(ctx context.Context, name string, args map[string]any, env EnvConfig) (any, error) {
	switch name {
	case "session_notes":
		return handleSessionNotes(ctx, args, env)
	case "subagent_activity":
		return handleSubagentActivity(ctx, args, env)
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
