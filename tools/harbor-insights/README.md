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
harbor-insights notes list --session-id <session-id>
harbor-insights notes read --session-id <session-id> --path notes.md
harbor-insights subagents --since 2h --limit 10 --active-only
harbor-insights worktrees --repo /mnt/projects/Harbor-Harness
harbor-insights prs --branch w16/example --limit 5
harbor-insights prs --number 4370 --max-files 20
harbor-insights ci-runs --workflow ci --branch dev --limit 3
harbor-insights ci-failures --workflow ci --branch dev
harbor-insights affected --graph ~/.cache/harbor-insights/project-graph.json \
  --file src/Harbor.Application/Foo.cs
```

Session notes live under the canonical OpenCode store
`~/.local/share/opencode/projects/<cwd-slug>/<root-session-id>/`. The root
session may list and read its own tree (own folder plus descendant subagent
folders); a subagent may list and read only its own folder. Over MCP the caller
comes from `CallToolRequest.params._meta["ai.opencode/sessionID"]`; CLI and
clients without that metadata pass `sessionId` / `--session-id`.

Environment variables:

| Variable | Default | Purpose |
|---|---|---|
| `HARBOR_OPENCODE_DB` | `~/.local/share/opencode/opencode.db` | OpenCode SQLite database |
| `HARBOR_GITHUB_REPO` | `refusedguy/Harbor-Harness` | GitHub repo for CI and PR tools |
| `HARBOR_REPO_ROOT` | git worktree root from cwd | Repository/worktree root for `worktree_status` |
| `HARBOR_PROJECT_GRAPH` | user cache `harbor-insights/project-graph.json` | Project graph artifact path |

The tool never runs `dotnet` and never writes to the database, GitHub, git, or
the project graph artifact. SQLite opens with `-readonly`, GitHub reads use
`gh api` GET endpoints, and git runs only read-only inspection commands with
optional locks disabled.
