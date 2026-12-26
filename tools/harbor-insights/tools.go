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
	Repo      string
	GraphPath string
	DBPath    string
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
