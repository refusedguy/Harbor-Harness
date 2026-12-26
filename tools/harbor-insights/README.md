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
harbor-insights notes-search --session-id <session-id> --query "phase breakdown"
harbor-insights subagents --since 2h --limit 10 --active-only
harbor-insights trace --session-id <session-id>
harbor-insights trace --parent-id <session-id> --since 2h --limit 5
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

`notes_search` builds a separate derived FTS5 SQLite cache at
`~/.cache/harbor-insights/notes.db` (override with `HARBOR_NOTES_DB`,
`--notes-db`, or the MCP server flag). Markdown files stay the source of truth:
the cache auto-syncs idempotently by path/content hash before each search,
removes deleted or malformed rows in the scanned scope, and supports
`--rebuild`. Default scope is the caller project slug and allowed session tree
(root: whole tree; subagent: own folder); add `--all-projects` /
`allProjects: true` for an explicit cross-project search.

Notes format: optional simple frontmatter (`title`, `status`, `tags` as
`[a, b]` or comma-separated, `updated` as `YYYY-MM-DD` or RFC3339) between
`---` lines, with first `# ` heading or filename as the title fallback.
Malformed files are skipped with a diagnostic, never crash.

`subagent_trace` analyzes one session trace (explicit session id, or newest
matching child with `--parent-id`/`--since`): phases, milestones, tool and
output stats, shell categories, edit-vs-shell edit counts, CI red/rebase/push
counts, PR/merge/cleanup/self-merge indicators, repeated reads/commands,
bounded timeline, top outputs/slow tools, and improvement flags. No message
prose, reasoning, full script bodies, or secrets.

All tools and CLI commands use compact bounded defaults to protect the calling
agent context and enforce a server-side `maxOutputChars` cap (default 32000,
max 500000; CLI override `HARBOR_MAX_OUTPUT_CHARS`). Requests over the cap
return a valid JSON envelope with `truncated`, `originalChars`,
`maxOutputChars`, and a redacted `preview`. Use explicit higher limits or
detail flags (`sessions_stats` `detail`, `session_notes` `full`/`maxBytes`,
`subagent_trace` `maxEvents`/`includeOutputPreview`, `notes_search` `limit`)
only when needed.

`notes_search` builds a separate derived FTS5 SQLite cache at
`~/.cache/harbor-insights/notes.db` (override with `HARBOR_NOTES_DB`,
`--notes-db`, or the MCP server flag). Markdown files stay the source of truth:
the cache auto-syncs idempotently by path/content hash before each search,
removes deleted or malformed rows in the scanned scope, and supports
`--rebuild`. Default scope is the caller project slug and allowed session tree
(root: whole tree; subagent: own folder); add `--all-projects` /
`allProjects: true` for an explicit cross-project search.

Notes format: optional simple frontmatter (`title`, `status`, `tags` as
`[a, b]` or comma-separated, `updated` as `YYYY-MM-DD` or RFC3339) between
`---` lines, with first `# ` heading or filename as the title fallback.
Malformed files are skipped with a diagnostic, never crash.

`subagent_trace` analyzes one session trace (explicit session id, or newest
matching child with `--parent-id`/`--since`): phases, milestones, tool and
output stats, shell categories, edit-vs-shell edit counts, CI red/rebase/push
counts, PR/merge/cleanup/self-merge indicators, repeated reads/commands,
bounded timeline, top outputs/slow tools, and improvement flags. No message
prose, reasoning, full script bodies, or secrets.

All tools and CLI commands use compact bounded defaults to protect the calling
agent context and enforce a server-side `maxOutputChars` cap (default 32000,
max 500000; CLI override `HARBOR_MAX_OUTPUT_CHARS`). Requests over the cap
return a valid JSON envelope with `truncated`, `originalChars`,
`maxOutputChars`, and a redacted `preview`. Use explicit higher limits or
detail flags (`sessions_stats` `detail`, `session_notes` `full`/`maxBytes`,
`subagent_trace` `maxEvents`/`includeOutputPreview`, `notes_search` `limit`)
only when needed.

Environment variables:

| Variable | Default | Purpose |
|---|---|---|
| `HARBOR_OPENCODE_DB` | `~/.local/share/opencode/opencode.db` | OpenCode SQLite database |
| `HARBOR_GITHUB_REPO` | `refusedguy/Harbor-Harness` | GitHub repo for CI and PR tools |
| `HARBOR_REPO_ROOT` | git worktree root from cwd | Repository/worktree root for `worktree_status` |
| `HARBOR_PROJECT_GRAPH` | user cache `harbor-insights/project-graph.json` | Project graph artifact path |
| `HARBOR_NOTES_DB` | `~/.cache/harbor-insights/notes.db` | Derived markdown notes FTS5 cache |
| `HARBOR_OPENCODE_PROJECTS_DIR` | `~/.local/share/opencode/projects` | OpenCode projects notes directory |
| `HARBOR_MAX_OUTPUT_CHARS` | `32000` | CLI server-side output cap in characters |
| `HARBOR_NOTES_DB` | `~/.cache/harbor-insights/notes.db` | Derived markdown notes FTS5 cache |
| `HARBOR_OPENCODE_PROJECTS_DIR` | `~/.local/share/opencode/projects` | OpenCode projects notes directory |
| `HARBOR_MAX_OUTPUT_CHARS` | `32000` | CLI server-side output cap in characters |

The tool never runs `dotnet` and never writes to the OpenCode database,
GitHub, git, the project graph artifact, or markdown notes. The OpenCode
database opens with `-readonly`, GitHub reads use `gh api` GET endpoints, and
git runs only read-only inspection commands with optional locks disabled. The
only writable file is the derived `notes.db` FTS5 cache created by
`notes_search`.
