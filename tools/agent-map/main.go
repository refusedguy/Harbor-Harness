package main

import (
	"flag"
	"fmt"
	"io"
	"os"
	"strings"
)

func main() {
	os.Exit(run(os.Args[1:], os.Stdout, os.Stderr))
}

func run(args []string, stdout, stderr io.Writer) int {
	if len(args) == 0 {
		printUsage(stderr)
		return 2
	}
	switch args[0] {
	case "generate":
		return cmdGenerate(args[1:], stdout, stderr)
	case "affected":
		return cmdAffected(args[1:], stdout, stderr)
	case "stats", "show":
		return cmdStats(args[1:], stdout, stderr)
	case "fetch":
		return cmdFetch(args[1:], stdout, stderr)
	case "help", "--help", "-h":
		printUsage(stdout)
		return 0
	default:
		fmt.Fprintf(stderr, "unknown command %q\n\n", args[0])
		printUsage(stderr)
		return 2
	}
}

func printUsage(w io.Writer) {
	fmt.Fprint(w, `agent-map reads Harbor's static project graph and answers affected-project questions without dotnet.

Usage:
  agent-map generate --repo <dir> --out <dir>
  agent-map affected --graph <project-graph.json> --file <path> [--file <path> ...] [--repo <dir>]
  agent-map stats --graph <project-graph.json> [--top N]
  agent-map show --graph <project-graph.json> [--top N]
  agent-map fetch [--repo owner/name] [--branch dev] [--out <dir>]

Commands:
  generate  Parse Harbor.slnx, *.csproj, Directory.Build.props/targets and write
            project-graph.json and test-projects.json.
  affected  Map changed files to owning projects, then return the reverse
            transitive closure and affected tests. Unknown files, empty input
            and unresolved graphs return every project with a fallback reason.
  stats     Print counts, top fan-in/fan-out and the test mapping. show is an alias.
  fetch     Download the latest project-graph artifact from a successful
            agent-map workflow run on the branch via gh.

Exit codes: 0 success (including a conservative fallback result), 2 usage or I/O error.
`)
}

func cmdGenerate(args []string, stdout, stderr io.Writer) int {
	fs := flag.NewFlagSet("generate", flag.ContinueOnError)
	fs.SetOutput(stderr)
	repo := fs.String("repo", ".", "repository root")
	out := fs.String("out", "", "output directory")
	if err := fs.Parse(args); err != nil {
		return 2
	}
	if fs.NArg() > 0 {
		fmt.Fprintf(stderr, "generate: unexpected arguments: %s\n", strings.Join(fs.Args(), " "))
		return 2
	}
	if *out == "" {
		fmt.Fprintln(stderr, "generate: --out is required")
		return 2
	}
	g, err := Generate(*repo)
	if err != nil {
		fmt.Fprintf(stderr, "generate: %v\n", err)
		return 2
	}
	if err := WriteOutputs(g, *out); err != nil {
		fmt.Fprintf(stderr, "generate: %v\n", err)
		return 2
	}
	fmt.Fprintf(stdout, "wrote %s/project-graph.json and test-projects.json: %d projects (solution rows: %d), %d tests, %d unresolved, %d conditional, from %s\n",
		*out, len(g.Projects), g.Stats.SolutionProjects, len(g.Tests), len(g.Unresolved), len(g.Conditional), displaySHA(g.GeneratedFrom))
	return 0
}

type stringList []string

func (s *stringList) String() string { return strings.Join(*s, ",") }

func (s *stringList) Set(v string) error {
	*s = append(*s, v)
	return nil
}

func cmdAffected(args []string, stdout, stderr io.Writer) int {
	fs := flag.NewFlagSet("affected", flag.ContinueOnError)
	fs.SetOutput(stderr)
	graph := fs.String("graph", "", "project-graph.json path")
	repo := fs.String("repo", ".", "repository root used when the graph cannot be parsed")
	var files stringList
	fs.Var(&files, "file", "changed file path (repeatable)")
	if err := fs.Parse(args); err != nil {
		return 2
	}
	files = append(files, fs.Args()...)
	if *graph == "" {
		fmt.Fprintln(stderr, "affected: --graph is required")
		return 2
	}
	result, err := RunAffected(*graph, *repo, files)
	if err != nil {
		fmt.Fprintf(stderr, "affected: %v\n", err)
		return 2
	}
	data, err := marshalJSON(result)
	if err != nil {
		fmt.Fprintf(stderr, "affected: %v\n", err)
		return 2
	}
	if _, err := stdout.Write(data); err != nil {
		fmt.Fprintf(stderr, "affected: %v\n", err)
		return 2
	}
	return 0
}

func cmdStats(args []string, stdout, stderr io.Writer) int {
	fs := flag.NewFlagSet("stats", flag.ContinueOnError)
	fs.SetOutput(stderr)
	graph := fs.String("graph", "", "project-graph.json path")
	top := fs.Int("top", 10, "number of top fan-in and fan-out projects")
	if err := fs.Parse(args); err != nil {
		return 2
	}
	if *graph == "" {
		fmt.Fprintln(stderr, "stats: --graph is required")
		return 2
	}
	g, err := LoadGraph(*graph)
	if err != nil {
		fmt.Fprintf(stderr, "stats: %v\n", err)
		return 2
	}
	WriteStats(stdout, g, *top)
	return 0
}

func cmdFetch(args []string, stdout, stderr io.Writer) int {
	fs := flag.NewFlagSet("fetch", flag.ContinueOnError)
	fs.SetOutput(stderr)
	repo := fs.String("repo", "refusedguy/Harbor-Harness", "GitHub repository")
	branch := fs.String("branch", "dev", "branch to read the latest successful run from")
	workflow := fs.String("workflow", "agent-map.yml", "workflow file name")
	artifact := fs.String("artifact", "project-graph", "artifact name")
	out := fs.String("out", "", "cache directory (default: user cache dir/harbor-agent-map)")
	if err := fs.Parse(args); err != nil {
		return 2
	}
	if fs.NArg() > 0 {
		fmt.Fprintf(stderr, "fetch: unexpected arguments: %s\n", strings.Join(fs.Args(), " "))
		return 2
	}
	if err := RunFetch(*repo, *branch, *workflow, *artifact, *out); err != nil {
		fmt.Fprintf(stderr, "fetch: %v\n", err)
		return 2
	}
	return 0
}
