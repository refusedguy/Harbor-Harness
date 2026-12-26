package main

import (
	"context"
	"encoding/json"
	"flag"
	"fmt"
	"io"
	"os"
	"strconv"
	"strings"
	"time"
)

type stringList []string

func (s *stringList) String() string { return strings.Join(*s, ",") }
func (s *stringList) Set(v string) error {
	*s = append(*s, v)
	return nil
}

func main() {
	os.Exit(run(os.Args[1:], os.Stdin, os.Stdout, os.Stderr))
}

func run(args []string, stdin io.Reader, stdout, stderr io.Writer) int {
	cmd := "mcp"
	rest := args
	if len(args) > 0 && !strings.HasPrefix(args[0], "-") {
		cmd = args[0]
		rest = args[1:]
	} else if len(args) > 0 {
		switch args[0] {
		case "-h", "--help":
			printUsage(stdout)
			return 0
		case "-v", "--version":
			fmt.Fprintln(stdout, "harbor-insights "+serverVersion)
			return 0
		case "--list-tools":
			return cmdListTools(rest[1:], stdout)
		}
	}
	switch cmd {
	case "mcp":
		return cmdMCP(rest, stdin, stdout, stderr)
	case "list-tools":
		return cmdListTools(rest, stdout)
	case "sessions", "sessions-stats":
		return cmdSessions(rest, stdout, stderr)
	case "notes", "session-notes":
		return cmdSessionNotes(rest, stdout, stderr)
	case "notes-search", "notes_search":
		return cmdNotesSearch(rest, stdout, stderr)
	case "subagents", "subagent-activity":
		return cmdSubagents(rest, stdout, stderr)
	case "trace", "session-trace":
		return cmdTrace(rest, stdout, stderr)
	case "worktrees", "worktree-status":
		return cmdWorktrees(rest, stdout, stderr)
	case "prs", "pr-status":
		return cmdPRs(rest, stdout, stderr)
	case "ci-runs", "ci-run-status":
		return cmdCIRuns(rest, stdout, stderr)
	case "ci-failures", "ci-failure-findings":
		return cmdCIFailures(rest, stdout, stderr)
	case "affected", "project-affected":
		return cmdAffected(rest, stdout, stderr)
	case "version":
		fmt.Fprintln(stdout, "harbor-insights "+serverVersion)
		return 0
	case "help", "--help", "-h":
		printUsage(stdout)
		return 0
	default:
		fmt.Fprintf(stderr, "unknown command %q\n\n", cmd)
		printUsage(stderr)
		return 2
	}
}

func printUsage(w io.Writer) {
	fmt.Fprint(w, `harbor-insights is a read-only local MCP server and CLI for agent observability.

MCP server (default, newline-delimited JSON-RPC over stdio):
  harbor-insights [mcp] [--graph <project-graph.json>] [--db <opencode.db>] [--repo <owner/name>] [--repo-root <path>]
                  [--notes-db <notes.db>] [--projects-dir <opencode-projects>]

CLI commands (print JSON):
  harbor-insights list-tools
  harbor-insights sessions [--db <path>] [--since <time>] [--limit N] [--session-id ID] [--no-aggregate] [--detail]
  harbor-insights notes [list|read] --session-id ID [--path PATH] [--max-bytes N] [--max-lines N] [--full] [--db <path>]
  harbor-insights notes-search [--session-id ID] [--query Q] [--project P] [--session S] [--topic T]
                               [--status S] [--tag T] [--limit N] [--max-snippet-chars N]
                               [--all-projects] [--rebuild] [--db <path>] [--notes-db <path>] [--projects-dir <path>]
  harbor-insights subagents [--db <path>] [--since <time>] [--limit N] [--parent-id ID] [--session-id ID] [--active-only]
  harbor-insights trace [--db <path>] [--session-id ID] [--parent-id ID] [--since <time>] [--limit N]
                        [--max-events N] [--max-text-chars N] [--include-output-preview]
  harbor-insights worktrees [--repo <path>] [--repo-root <path>]
  harbor-insights prs [--repo owner/name] [--number N] [--branch BR | --head BR] [--include-closed] [--limit N]
                       [--max-files N] [--include-diff]
  harbor-insights ci-runs [--repo owner/name] [--workflow WF] [--branch BR] [--run-id N] [--limit N] [--no-jobs]
  harbor-insights ci-failures [--repo owner/name] [--run-id N] [--workflow WF] [--branch BR]
                               [--max-jobs N] [--max-lines N] [--max-chars N]
  harbor-insights affected --file <path> [--file <path> ...] [--graph <project-graph.json>] [--limit N]
  harbor-insights version | help

Environment:
  HARBOR_OPENCODE_DB    OpenCode SQLite path (default ~/.local/share/opencode/opencode.db)
  HARBOR_GITHUB_REPO    GitHub repo for CI/PR tools (default refusedguy/Harbor-Harness)
  HARBOR_REPO_ROOT      Repository/worktree root for worktree_status (default git root from cwd)
  HARBOR_PROJECT_GRAPH  project-graph.json path (default user cache/harbor-insights/project-graph.json)
  HARBOR_NOTES_DB       derived notes FTS cache path (default ~/.cache/harbor-insights/notes.db)
  HARBOR_OPENCODE_PROJECTS_DIR  OpenCode projects notes directory (default ~/.local/share/opencode/projects)

The server is read-only: SQLite is opened with -readonly, GitHub reads go through
gh api GET, git runs read-only inspection commands with optional locks disabled,
and the project graph is read from a local file. It returns JSON tool output with
no message contents and no secrets.
`)
}

func envFromFlags(repo, repoRoot, graph, db, notesDB, projectsDir string) EnvConfig {
	return EnvConfig{Repo: repo, RepoRoot: repoRoot, GraphPath: graph, DBPath: db, NotesDBPath: notesDB, NotesProjectsDir: projectsDir}
}

func cmdMCP(args []string, stdin io.Reader, stdout, stderr io.Writer) int {
	fs := flag.NewFlagSet("mcp", flag.ContinueOnError)
	fs.SetOutput(stderr)
	repo := fs.String("repo", "", "GitHub repo owner/name")
	repoRoot := fs.String("repo-root", "", "repository or worktree root path for worktree_status")
	graph := fs.String("graph", "", "project-graph.json path")
	db := fs.String("db", "", "OpenCode SQLite path")
	notesDB := fs.String("notes-db", "", "derived notes FTS cache path")
	projectsDir := fs.String("projects-dir", "", "OpenCode projects notes directory")
	if err := fs.Parse(args); err != nil {
		return 2
	}
	if fs.NArg() > 0 {
		fmt.Fprintf(stderr, "mcp: unexpected arguments: %s\n", strings.Join(fs.Args(), " "))
		return 2
	}
	env := envFromFlags(*repo, *repoRoot, *graph, *db, *notesDB, *projectsDir)
	if err := serveMCP(context.Background(), stdin, stdout, env); err != nil {
		fmt.Fprintf(stderr, "mcp: %v\n", err)
		return 1
	}
	return 0
}

func cmdListTools(args []string, stdout io.Writer) int {
	if len(args) > 0 {
		return 2
	}
	for _, spec := range allToolSpecs() {
		fmt.Fprintf(stdout, "%s\t%s\n", spec.Name, spec.Description)
	}
	return 0
}

func writeJSON(stdout io.Writer, stderr io.Writer, value any) int {
	maxChars := defaultMaxOutputChars
	if raw := strings.TrimSpace(os.Getenv("HARBOR_MAX_OUTPUT_CHARS")); raw != "" {
		if n, err := strconv.Atoi(raw); err == nil && n > 0 {
			maxChars = n
			if maxChars > maxMaxOutputChars {
				maxChars = maxMaxOutputChars
			}
		}
	}
	enc := json.NewEncoder(stdout)
	enc.SetIndent("", "  ")
	enc.SetEscapeHTML(false)
	var buf strings.Builder
	enc = json.NewEncoder(&buf)
	enc.SetIndent("", "  ")
	enc.SetEscapeHTML(false)
	if err := enc.Encode(value); err != nil {
		fmt.Fprintf(stderr, "encode JSON: %v\n", err)
		return 1
	}
	data := buf.String()
	if len(data) > maxChars {
		previewLimit := maxChars - 250
		if previewLimit < 200 {
			previewLimit = maxChars / 2
		}
		raw := data
		if len(raw) > previewLimit*4 {
			raw = raw[:previewLimit*4]
		}
		envelope := map[string]any{
			"truncated":      true,
			"reason":         "CLI output exceeded max output chars",
			"originalChars":  len(data),
			"maxOutputChars": maxChars,
			"preview":        redactSecrets(truncateRunes(raw, previewLimit)),
		}
		enc2 := json.NewEncoder(stdout)
		enc2.SetIndent("", "  ")
		enc2.SetEscapeHTML(false)
		if err := enc2.Encode(envelope); err != nil {
			fmt.Fprintf(stderr, "encode JSON: %v\n", err)
			return 1
		}
		return 0
	}
	if _, err := io.WriteString(stdout, data); err != nil {
		fmt.Fprintf(stderr, "encode JSON: %v\n", err)
		return 1
	}
	return 0
}

func cmdSessions(args []string, stdout, stderr io.Writer) int {
	fs := flag.NewFlagSet("sessions", flag.ContinueOnError)
	fs.SetOutput(stderr)
	db := fs.String("db", "", "OpenCode SQLite path")
	since := fs.String("since", "", "time window start")
	limit := fs.Int("limit", defaultSessionLimit, "maximum root sessions")
	sessionID := fs.String("session-id", "", "session id")
	noAggregate := fs.Bool("no-aggregate", false, "do not aggregate child sessions")
	detail := fs.Bool("detail", false, "include child breakdown detail")
	if err := fs.Parse(args); err != nil {
		return 2
	}
	if fs.NArg() > 0 {
		fmt.Fprintf(stderr, "sessions: unexpected arguments: %s\n", strings.Join(fs.Args(), " "))
		return 2
	}
	sinceMs, err := parseSince(*since, time.Now().UTC())
	if err != nil {
		fmt.Fprintf(stderr, "sessions: %v\n", err)
		return 2
	}
	ctx, cancel := context.WithTimeout(context.Background(), 45*time.Second)
	defer cancel()
	path := *db
	if path == "" {
		path = defaultOpenCodeDB()
	}
	result, err := sessionsStats(ctx, path, SessionStatsOptions{
		SinceMs:           sinceMs,
		SinceLabel:        *since,
		Limit:             *limit,
		SessionID:         *sessionID,
		AggregateChildren: !*noAggregate,
		Compact:           !*detail,
		DBPath:            path,
	})
	if err != nil {
		fmt.Fprintf(stderr, "sessions: %v\n", err)
		return 2
	}
	return writeJSON(stdout, stderr, result)
}

func cmdSessionNotes(args []string, stdout, stderr io.Writer) int {
	actionDefault := ""
	if len(args) > 0 && (args[0] == "list" || args[0] == "read") {
		actionDefault = args[0]
		args = args[1:]
	}
	fs := flag.NewFlagSet("notes", flag.ContinueOnError)
	fs.SetOutput(stderr)
	action := fs.String("action", actionDefault, "list or read")
	sessionID := fs.String("session-id", "", "caller session id")
	pathArg := fs.String("path", "", "relative note path")
	fileArg := fs.String("file", "", "relative note path (alias for --path)")
	maxBytes := fs.Int("max-bytes", defaultNoteMaxBytes, "maximum bytes read")
	maxLines := fs.Int("max-lines", defaultNoteMaxLines, "maximum lines read")
	full := fs.Bool("full", false, "request larger default read window (32KiB/2000 lines unless max flags set)")
	db := fs.String("db", "", "OpenCode SQLite path")
	if err := fs.Parse(args); err != nil {
		return 2
	}
	if fs.NArg() > 0 {
		fmt.Fprintf(stderr, "notes: unexpected arguments: %s\n", strings.Join(fs.Args(), " "))
		return 2
	}
	if *action == "" {
		*action = "list"
	}
	relPath := *pathArg
	if relPath == "" {
		relPath = *fileArg
	}
	explicit := map[string]bool{}
	fs.Visit(func(f *flag.Flag) { explicit[f.Name] = true })
	if *full {
		if !explicit["max-bytes"] {
			*maxBytes = 32 * 1024
		}
		if !explicit["max-lines"] {
			*maxLines = 2000
		}
	}
	ctx, cancel := context.WithTimeout(context.Background(), 30*time.Second)
	defer cancel()
	result, err := sessionNotes(ctx, SessionNotesOptions{
		Action:          *action,
		CallerSessionID: *sessionID,
		Path:            relPath,
		MaxBytes:        *maxBytes,
		MaxLines:        *maxLines,
		DBPath:          *db,
	})
	if err != nil {
		fmt.Fprintf(stderr, "notes: %v\n", err)
		return 2
	}
	return writeJSON(stdout, stderr, result)
}

func cmdSubagents(args []string, stdout, stderr io.Writer) int {
	fs := flag.NewFlagSet("subagents", flag.ContinueOnError)
	fs.SetOutput(stderr)
	db := fs.String("db", "", "OpenCode SQLite path")
	since := fs.String("since", "", "time window start")
	limit := fs.Int("limit", defaultSubagentLimit, "maximum child sessions")
	parentID := fs.String("parent-id", "", "parent session id")
	sessionID := fs.String("session-id", "", "child session id")
	activeOnly := fs.Bool("active-only", false, "only non-archived sessions updated within 5 minutes")
	if err := fs.Parse(args); err != nil {
		return 2
	}
	if fs.NArg() > 0 {
		fmt.Fprintf(stderr, "subagents: unexpected arguments: %s\n", strings.Join(fs.Args(), " "))
		return 2
	}
	sinceMs, err := parseSince(*since, time.Now().UTC())
	if err != nil {
		fmt.Fprintf(stderr, "subagents: %v\n", err)
		return 2
	}
	ctx, cancel := context.WithTimeout(context.Background(), 45*time.Second)
	defer cancel()
	path := *db
	if path == "" {
		path = defaultOpenCodeDB()
	}
	result, err := subagentActivity(ctx, path, SubagentOptions{
		SinceMs:    sinceMs,
		SinceLabel: *since,
		Limit:      *limit,
		ParentID:   *parentID,
		SessionID:  *sessionID,
		ActiveOnly: *activeOnly,
		DBPath:     path,
	})
	if err != nil {
		fmt.Fprintf(stderr, "subagents: %v\n", err)
		return 2
	}
	return writeJSON(stdout, stderr, result)
}

func cmdNotesSearch(args []string, stdout, stderr io.Writer) int {
	fs := flag.NewFlagSet("notes-search", flag.ContinueOnError)
	fs.SetOutput(stderr)
	query := fs.String("query", "", "FTS5 search query (space-separated terms; trailing * for prefix)")
	sessionID := fs.String("session-id", "", "caller session id for scoped search")
	project := fs.String("project", "", "project slug filter")
	session := fs.String("session", "", "session id filter within allowed scope")
	topic := fs.String("topic", "", "topic/path substring filter")
	status := fs.String("status", "", "status filter (case-insensitive exact)")
	tag := fs.String("tag", "", "tag filter")
	limit := fs.Int("limit", defaultNotesSearchLimit, "maximum results")
	maxSnippet := fs.Int("max-snippet-chars", defaultNotesSnippet, "maximum snippet characters")
	allProjects := fs.Bool("all-projects", false, "explicit cross-project search (owner opt-in)")
	rebuild := fs.Bool("rebuild", false, "rebuild notes cache rows for the scanned scope")
	db := fs.String("db", "", "OpenCode SQLite path for caller resolution")
	notesDB := fs.String("notes-db", "", "derived notes FTS cache path")
	projectsDir := fs.String("projects-dir", "", "OpenCode projects notes directory")
	if err := fs.Parse(args); err != nil {
		return 2
	}
	q := *query
	if strings.TrimSpace(q) == "" && fs.NArg() > 0 {
		q = strings.Join(fs.Args(), " ")
	} else if fs.NArg() > 0 {
		fmt.Fprintf(stderr, "notes-search: unexpected arguments: %s\n", strings.Join(fs.Args(), " "))
		return 2
	}
	ctx, cancel := context.WithTimeout(context.Background(), 120*time.Second)
	defer cancel()
	result, err := notesSearch(ctx, NotesSearchOptions{
		Query:           q,
		CallerSessionID: *sessionID,
		ProjectFilter:   *project,
		SessionFilter:   *session,
		TopicFilter:     *topic,
		StatusFilter:    *status,
		TagFilter:       *tag,
		Limit:           *limit,
		MaxSnippetChars: *maxSnippet,
		AllProjects:     *allProjects,
		Rebuild:         *rebuild,
		DBPath:          *db,
		NotesDBPath:     *notesDB,
		ProjectsDir:     *projectsDir,
	})
	if err != nil {
		fmt.Fprintf(stderr, "notes-search: %v\n", err)
		return 2
	}
	return writeJSON(stdout, stderr, result)
}

func cmdTrace(args []string, stdout, stderr io.Writer) int {
	fs := flag.NewFlagSet("trace", flag.ContinueOnError)
	fs.SetOutput(stderr)
	db := fs.String("db", "", "OpenCode SQLite path")
	sessionID := fs.String("session-id", "", "session id to trace (default: newest matching child session)")
	parentID := fs.String("parent-id", "", "parent session id filter when choosing a default child")
	since := fs.String("since", "", "time window start when choosing a default child")
	limit := fs.Int("limit", defaultTraceLimit, "maximum candidate child sessions")
	maxEvents := fs.Int("max-events", defaultTraceMaxEvents, "maximum timeline events")
	maxTextChars := fs.Int("max-text-chars", defaultTraceMaxTextChars, "maximum characters per summary/snippet")
	includePreview := fs.Bool("include-output-preview", false, "include bounded redacted tool output previews")
	if err := fs.Parse(args); err != nil {
		return 2
	}
	if fs.NArg() > 0 {
		fmt.Fprintf(stderr, "trace: unexpected arguments: %s\n", strings.Join(fs.Args(), " "))
		return 2
	}
	sinceMs, err := parseSince(*since, time.Now().UTC())
	if err != nil {
		fmt.Fprintf(stderr, "trace: %v\n", err)
		return 2
	}
	ctx, cancel := context.WithTimeout(context.Background(), 60*time.Second)
	defer cancel()
	path := *db
	if path == "" {
		path = defaultOpenCodeDB()
	}
	result, err := subagentTrace(ctx, path, TraceOptions{
		SessionID:            *sessionID,
		ParentID:             *parentID,
		SinceMs:              sinceMs,
		SinceLabel:           *since,
		Limit:                *limit,
		MaxEvents:            *maxEvents,
		MaxTextChars:         *maxTextChars,
		IncludeOutputPreview: *includePreview,
		DBPath:               path,
	})
	if err != nil {
		fmt.Fprintf(stderr, "trace: %v\n", err)
		return 2
	}
	return writeJSON(stdout, stderr, result)
}

func cmdWorktrees(args []string, stdout, stderr io.Writer) int {
	fs := flag.NewFlagSet("worktrees", flag.ContinueOnError)
	fs.SetOutput(stderr)
	repo := fs.String("repo", "", "repository or worktree root path")
	repoRoot := fs.String("repo-root", "", "repository or worktree root path (alias for --repo)")
	if err := fs.Parse(args); err != nil {
		return 2
	}
	if fs.NArg() > 0 {
		fmt.Fprintf(stderr, "worktrees: unexpected arguments: %s\n", strings.Join(fs.Args(), " "))
		return 2
	}
	root := *repo
	if root == "" {
		root = *repoRoot
	}
	ctx, cancel := context.WithTimeout(context.Background(), 60*time.Second)
	defer cancel()
	result, err := worktreeStatus(ctx, root)
	if err != nil {
		fmt.Fprintf(stderr, "worktrees: %v\n", err)
		return 2
	}
	return writeJSON(stdout, stderr, result)
}

func cmdPRs(args []string, stdout, stderr io.Writer) int {
	fs := flag.NewFlagSet("prs", flag.ContinueOnError)
	fs.SetOutput(stderr)
	repo := fs.String("repo", "", "GitHub repo owner/name")
	number := fs.Int("number", 0, "specific PR number")
	branch := fs.String("branch", "", "head branch filter")
	head := fs.String("head", "", "head branch filter (alias for --branch)")
	includeClosed := fs.Bool("include-closed", false, "include closed and merged PRs")
	limit := fs.Int("limit", defaultPRLimit, "maximum PRs")
	maxFiles := fs.Int("max-files", defaultPRFiles, "maximum changed files per PR")
	includeDiff := fs.Bool("include-diff", false, "include truncated redacted per-file patch text")
	if err := fs.Parse(args); err != nil {
		return 2
	}
	if fs.NArg() > 0 {
		fmt.Fprintf(stderr, "prs: unexpected arguments: %s\n", strings.Join(fs.Args(), " "))
		return 2
	}
	if *number < 0 {
		fmt.Fprintln(stderr, "prs: number must be positive")
		return 2
	}
	headBranch := *branch
	if headBranch == "" {
		headBranch = *head
	}
	ctx, cancel := context.WithTimeout(context.Background(), 150*time.Second)
	defer cancel()
	result, err := prStatus(ctx, resolveRepo(*repo, ""), PRFilter{
		Number:        *number,
		Branch:        headBranch,
		IncludeClosed: *includeClosed,
	}, *limit, PRStatusOptions{IncludeDiff: *includeDiff, MaxFiles: *maxFiles})
	if err != nil {
		fmt.Fprintf(stderr, "prs: %v\n", err)
		return 2
	}
	return writeJSON(stdout, stderr, result)
}

func cmdCIRuns(args []string, stdout, stderr io.Writer) int {
	fs := flag.NewFlagSet("ci-runs", flag.ContinueOnError)
	fs.SetOutput(stderr)
	repo := fs.String("repo", "", "GitHub repo owner/name")
	workflow := fs.String("workflow", "", "workflow name/path/id")
	branch := fs.String("branch", "", "branch filter")
	runID := fs.Int64("run-id", 0, "specific run id")
	limit := fs.Int("limit", defaultCIRunLimit, "maximum runs")
	noJobs := fs.Bool("no-jobs", false, "omit jobs")
	if err := fs.Parse(args); err != nil {
		return 2
	}
	if fs.NArg() > 0 {
		fmt.Fprintf(stderr, "ci-runs: unexpected arguments: %s\n", strings.Join(fs.Args(), " "))
		return 2
	}
	ctx, cancel := context.WithTimeout(context.Background(), 150*time.Second)
	defer cancel()
	result, err := ciRunStatus(ctx, resolveRepo(*repo, ""), RunFilter{Workflow: *workflow, Branch: *branch, RunID: *runID}, *limit, !*noJobs)
	if err != nil {
		fmt.Fprintf(stderr, "ci-runs: %v\n", err)
		return 2
	}
	return writeJSON(stdout, stderr, result)
}

func cmdCIFailures(args []string, stdout, stderr io.Writer) int {
	fs := flag.NewFlagSet("ci-failures", flag.ContinueOnError)
	fs.SetOutput(stderr)
	repo := fs.String("repo", "", "GitHub repo owner/name")
	workflow := fs.String("workflow", "", "workflow name/path/id")
	branch := fs.String("branch", "", "branch filter")
	runID := fs.Int64("run-id", 0, "specific run id")
	maxJobs := fs.Int("max-jobs", defaultFailureJobs, "maximum failed jobs")
	maxLines := fs.Int("max-lines", defaultMaxLines, "maximum lines per job excerpt")
	maxChars := fs.Int("max-chars", defaultMaxChars, "maximum chars per job excerpt")
	if err := fs.Parse(args); err != nil {
		return 2
	}
	if fs.NArg() > 0 {
		fmt.Fprintf(stderr, "ci-failures: unexpected arguments: %s\n", strings.Join(fs.Args(), " "))
		return 2
	}
	ctx, cancel := context.WithTimeout(context.Background(), 240*time.Second)
	defer cancel()
	result, err := failureFindings(ctx, resolveRepo(*repo, ""), RunFilter{Workflow: *workflow, Branch: *branch, RunID: *runID}, *maxJobs, *maxLines, *maxChars)
	if err != nil {
		fmt.Fprintf(stderr, "ci-failures: %v\n", err)
		return 2
	}
	return writeJSON(stdout, stderr, result)
}

func cmdAffected(args []string, stdout, stderr io.Writer) int {
	fs := flag.NewFlagSet("affected", flag.ContinueOnError)
	fs.SetOutput(stderr)
	graph := fs.String("graph", "", "project-graph.json path")
	limit := fs.Int("limit", defaultAffectedLimit, "maximum items per affected list")
	var files stringList
	fs.Var(&files, "file", "changed file path (repeatable)")
	if err := fs.Parse(args); err != nil {
		return 2
	}
	files = append(files, fs.Args()...)
	graphPath := resolveGraphPath("", *graph)
	g, err := loadProjectGraph(graphPath)
	if err != nil {
		fmt.Fprintf(stderr, "affected: %v\n", err)
		return 2
	}
	result := capAffectedResult(computeAffected(g, graphPath, files), *limit)
	return writeJSON(stdout, stderr, result)
}
