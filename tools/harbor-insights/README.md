# harbor-insights

Read-only local MCP server and CLI for Harbor agent observability. See
[`docs/AGENT_OBSERVABILITY.md`](../../docs/AGENT_OBSERVABILITY.md) for metrics,
tool parameters, OpenCode configuration, security guarantees, artifact
download steps, and limitations.

## Build and test

```bash
cd tools/harbor-insights
go test ./...
go vet ./...
go build ./...
```

Build the Linux x64 binary used by the workflow:

```bash
CGO_ENABLED=0 GOOS=linux GOARCH=amd64 go build -trimpath -o dist/harbor-insights-linux-x64 .
./dist/harbor-insights-linux-x64 --list-tools
```

## Quick start

```bash
# MCP server over stdio (default when no subcommand is given)
harbor-insights

# CLI checks
harbor-insights sessions --since 24h --limit 5
harbor-insights ci-runs --workflow ci --branch dev --limit 3
harbor-insights ci-failures --workflow ci --branch dev
harbor-insights affected --graph ~/.cache/harbor-insights/project-graph.json \
  --file src/Harbor.Application/Foo.cs
```

Environment variables:

| Variable | Default | Purpose |
|---|---|---|
| `HARBOR_OPENCODE_DB` | `~/.local/share/opencode/opencode.db` | OpenCode SQLite database |
| `HARBOR_GITHUB_REPO` | `refusedguy/Harbor-Harness` | GitHub repo for CI tools |
| `HARBOR_PROJECT_GRAPH` | user cache `harbor-insights/project-graph.json` | Project graph artifact path |

The tool never runs `dotnet` and never writes to the database, GitHub, or the
project graph artifact.
