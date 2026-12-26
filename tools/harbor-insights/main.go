package main

import (
	"context"
	"encoding/json"
	"flag"
	"fmt"
	"io"
	"os"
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
  harbor-insights [mcp] [--graph <project-graph.json>] [--db <opencode.db>] [--repo <owner/name>]

CLI commands (print JSON):
  harbor-insights list-tools
  harbor-insights sessions [--db <path>] [--since <time>] [--limit N] [--session-id ID] [--no-aggregate]
  harbor-insights ci-runs [--repo owner/name] [--workflow WF] [--branch BR] [--run-id N] [--limit N] [--no-jobs]
  harbor-insights ci-failures [--repo owner/name] [--run-id N] [--workflow WF] [--branch BR]
                               [--max-jobs N] [--max-lines N] [--max-chars N]
  harbor-insights affected --file <path> [--file <path> ...] [--graph <project-graph.json>]
  harbor-insights version | help

Environment:
  HARBOR_OPENCODE_DB    OpenCode SQLite path (default ~/.local/share/opencode/opencode.db)
  HARBOR_GITHUB_REPO    GitHub repo for CI tools (default refusedguy/Harbor-Harness)
  HARBOR_PROJECT_GRAPH  project-graph.json path (default user cache/harbor-insights/project-graph.json)

The server is read-only: SQLite is opened with -readonly, GitHub reads go through
gh api GET, and the project graph is read from a local file. It returns JSON
tool output with no message contents and no secrets.
`)
}

func envFromFlags(repo, graph, db string) EnvConfig {
	return EnvConfig{Repo: repo, GraphPath: graph, DBPath: db}
}

func cmdMCP(args []string, stdin io.Reader, stdout, stderr io.Writer) int {
	fs := flag.NewFlagSet("mcp", flag.ContinueOnError)
	fs.SetOutput(stderr)
	repo := fs.String("repo", "", "GitHub repo owner/name")
	graph := fs.String("graph", "", "project-graph.json path")
	db := fs.String("db", "", "OpenCode SQLite path")
	if err := fs.Parse(args); err != nil {
		return 2
	}
	if fs.NArg() > 0 {
		fmt.Fprintf(stderr, "mcp: unexpected arguments: %s\n", strings.Join(fs.Args(), " "))
		return 2
	}
	env := envFromFlags(*repo, *graph, *db)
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
	enc := json.NewEncoder(stdout)
	enc.SetIndent("", "  ")
	enc.SetEscapeHTML(false)
	if err := enc.Encode(value); err != nil {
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
		DBPath:            path,
	})
	if err != nil {
		fmt.Fprintf(stderr, "sessions: %v\n", err)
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
	result := computeAffected(g, graphPath, files)
	return writeJSON(stdout, stderr, result)
}
