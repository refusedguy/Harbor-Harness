# Agent observability (harbor-insights)

Lightweight, read-only observability for Harbor agents, exposed as a local Go
MCP server over stdio. It replaces a full OTel stack for the agent loop: local
OpenCode session usage, session-tree notes, recent subagent activity, action
traces for subagent and root sessions, local FTS5 note search, git worktree
status, GitHub pull request and check status, GitHub Actions run timing and
failure excerpts, and affected-project lookup from the CI project graph.

The tool lives in [`tools/harbor-insights/`](../tools/harbor-insights/README.md).
It uses only the Go standard library, the `sqlite3` CLI, the `gh` CLI, `git`,
and local files. It never runs `dotnet` and never writes to its data sources.

## Metrics collected

`sessions_stats` reads the local OpenCode SQLite database
(`~/.local/share/opencode/opencode.db`, overridden by `HARBOR_OPENCODE_DB`):

- per session: id, parent id, title, agent, model, created/updated time,
  duration, input/output/reasoning/cache-read/cache-write tokens, cost in USD,
  message count;
- child subagent sessions are aggregated into their root parent by default:
  tokens, cost, message count, and child count are summed or counted over the
  root tree; `durationMs` is the wall-clock span from the earliest
  `time_created` to the latest `time_updated` in the tree;
- a compact breakdown of the highest-cost children is included, capped at 20
  entries with `childCount` giving the full descendant count;
- message count is user plus assistant entries in `session_message`, or all
  rows in the legacy `message` table. Idle, synthetic, system, and compaction
  entries are excluded.

`session_notes` reads the OpenCode session-notes store under
`~/.local/share/opencode/projects/<cwd-slug>/<root-session-id>/`:

- the project slug comes from the caller session `session_v2.directory` (or
  the legacy `session` table) and falls back to the current repo root; the slug
  is the absolute path without the leading slash with `/` replaced by `__`;
- the caller comes from MCP `CallToolRequest.params._meta["ai.opencode/sessionID"]`
  when present, otherwise from the explicit `sessionId` argument or CLI
  `--session-id`;
- `list` returns files recursively with relative paths, sizes, and modified
  times, capped at 500 entries; `read` returns one regular file, capped by
  `maxBytes` (default 32768, max 262144) and `maxLines` (default 400, max 2000);
- the root/parent session may list and read its own tree (own folder plus
  descendant subagent folders); a subagent may list and read only its own
  folder; other project slug folders, other session trees, `..` traversal,
  absolute paths, backslashes, and symlink escapes are rejected; symlink
  entries are skipped in listings;
- token-like strings, `key=value` secrets, CLI/URL secrets, and private key
  blocks are redacted from returned note content.

`subagent_activity` reads child sessions (`parent_id` set) from the same local
OpenCode SQLite database:

- per child session: id, parent id, title, directory, worktree path if present,
  agent, model, started/updated time, duration, message count, tokens/cost,
  last activity time, and last assistant timestamp;
- current tool signal from `session_part` tool parts (or legacy `part`): last
  tool name, status, time, and a short target summary from whitelisted input
  fields such as `command`, `path`, `url`, `pattern`, `query`, `id`, or
  `agent`/`sessionID`; arbitrary `execute` code and prompts are omitted;
- tool summaries are whitespace-normalized, redact token-like values, CLI
  secrets, and URL secret query parameters, and truncate to 120 characters;
- message and part schemas are detected at runtime; `session_message` and
  `session_part` are preferred, with `message` and legacy `part` fallbacks;
- `active` means the session row is not archived and `time_updated` is within
  the last 5 minutes; `activeOnly` filters on that rule.

`subagent_trace` reads one session trace from the same local OpenCode SQLite
database (child or root session):

- summary: title/id/parentId/directory/worktree/agent/model, started/ended
  wall time, cost, token breakdown and cache-read ratio, cost per minute and
  per tool call, message and tool counts, tool counts and total durations,
  shell command categories (python edits, git, gh, gates, dotnet, watch/sleep,
  rg/sed reads), edit/write vs shell/python-edit counts, read/search output
  volume, total tool output chars and approximate tokens, output size buckets,
  wait/watch wall time from async shell completions, phase breakdown
  (research/edit/test/ci/review/wait), time-to-first-edit/test/commit/PR/merge
  milestones, commit count and dirty phase, CI red cycles/reruns/rebase/
  force-push/conflict counts, raw gh log vs trimmed/MCP CI calls, PR/merge
  events, cleanup-before-merge heuristic, and self-merge indicator;
- timeline: chronological tool events with elapsed minutes, duration, tool,
  phase, status, exit code when present, bounded/redacted input summary
  (multi-line commands and heredoc/script bodies are omitted), output size,
  conservative suspected-failure reason and redacted short summary; capped at
  `maxEvents` (default 40, max 1000) with `timelineTruncated` and
  `timelineTotal`;
- top outputs and top slow tools (5 each), repeated commands and repeated file
  reads, and `flags` such as `zero-edit-write`, `huge-outputs`, `raw-gh-logs`,
  `no-mcp-use`, `stale-base`, `premature-cleanup`, `self-merge`, `long-wait`,
  and `many-shell-calls`;
- failure detection is conservative: nonzero exit/status/error metadata, and
  strong CI/test output markers only for CI/test commands; read/grep/source
  outputs containing words like error or failed are not treated as failures;
- no message prose, reasoning content, full script bodies, or secrets are
  returned; output previews are opt-in (`includeOutputPreview`, default false)
  and bounded/redacted.

`notes_search` searches markdown session notes through a separate derived FTS5
SQLite cache (`~/.cache/harbor-insights/notes.db`, overridden by
`HARBOR_NOTES_DB`, `--notes-db`, or `--notes-db` on the MCP server):

- markdown files remain the source of truth; sync is idempotent by
  path/content hash, upserts changed rows, removes deleted/malformed rows in
  the scanned scope, and `rebuild` clears and reinserts the scanned scope;
- indexed metadata: project (cwd slug), root session, session, topic/path,
  title, status, tags, updated time, content hash, and content; FTS5 indexes
  title/topic/tags/content;
- documented note format: optional simple frontmatter delimited by `---` lines
  with `title`, `status`, `tags` (`[a, b]` or comma-separated), and `updated`
  (`YYYY-MM-DD` or RFC3339); fallback title is the first `# ` heading, then
  filename. Malformed frontmatter or invalid tags/updated are rejected with a
  diagnostic, and other note files still index;
- access scope defaults to the caller project slug and allowed session tree
  (root: whole tree, subagent: own folder) resolved from MCP `_meta` or
  `sessionId`; other project slugs or session trees are rejected unless
  `allProjects` / `--all-projects` is explicitly passed by the owner;
- filters: FTS query (space-separated terms, trailing `*` prefix), project,
  session, topic substring, status, tag, limit (default 20, max 100), and
  maxSnippetChars (default 240, max 2000); snippets and metadata are bounded
  and redacted, never whole files by default; returns totals, `hasMore`,
  `truncated`, sync summary, and malformed-file diagnostics;
- requires `sqlite3` with FTS5; availability is checked with a clear error.

`subagent_trace` reads one session trace from the same local OpenCode SQLite
database (child or root session):

- summary: title/id/parentId/directory/worktree/agent/model, started/ended
  wall time, cost, token breakdown and cache-read ratio, cost per minute and
  per tool call, message and tool counts, tool counts and total durations,
  shell command categories (python edits, git, gh, gates, dotnet, watch/sleep,
  rg/sed reads), edit/write vs shell/python-edit counts, read/search output
  volume, total tool output chars and approximate tokens, output size buckets,
  wait/watch wall time from async shell completions, phase breakdown
  (research/edit/test/ci/review/wait), time-to-first-edit/test/commit/PR/merge
  milestones, commit count and dirty phase, CI red cycles/reruns/rebase/
  force-push/conflict counts, raw gh log vs trimmed/MCP CI calls, PR/merge
  events, cleanup-before-merge heuristic, and self-merge indicator;
- timeline: chronological tool events with elapsed minutes, duration, tool,
  phase, status, exit code when present, bounded/redacted input summary
  (multi-line commands and heredoc/script bodies are omitted), output size,
  conservative suspected-failure reason and redacted short summary; capped at
  `maxEvents` (default 40, max 1000) with `timelineTruncated` and
  `timelineTotal`;
- top outputs and top slow tools (5 each), repeated commands and repeated file
  reads, and `flags` such as `zero-edit-write`, `huge-outputs`, `raw-gh-logs`,
  `no-mcp-use`, `stale-base`, `premature-cleanup`, `self-merge`, `long-wait`,
  and `many-shell-calls`;
- failure detection is conservative: nonzero exit/status/error metadata, and
  strong CI/test output markers only for CI/test commands; read/grep/source
  outputs containing words like error or failed are not treated as failures;
- no message prose, reasoning content, full script bodies, or secrets are
  returned; output previews are opt-in (`includeOutputPreview`, default false)
  and bounded/redacted.

`notes_search` searches markdown session notes through a separate derived FTS5
SQLite cache (`~/.cache/harbor-insights/notes.db`, overridden by
`HARBOR_NOTES_DB`, `--notes-db`, or the MCP server flag):

- markdown files remain the source of truth; sync is idempotent by
  path/content hash, upserts changed rows, removes deleted/malformed rows in
  the scanned scope, and `rebuild` clears and reinserts the scanned scope;
- indexed metadata: project (cwd slug), root session, session, topic/path,
  title, status, tags, updated time, content hash, and content; FTS5 indexes
  title/topic/tags/content;
- documented note format: optional simple frontmatter delimited by `---` lines
  with `title`, `status`, `tags` (`[a, b]` or comma-separated), and `updated`
  (`YYYY-MM-DD` or RFC3339); fallback title is the first `# ` heading, then
  filename. Malformed frontmatter or invalid tags/updated are rejected with a
  diagnostic, and other note files still index;
- access scope defaults to the caller project slug and allowed session tree
  (root: whole tree, subagent: own folder) resolved from MCP `_meta` or
  `sessionId`; other project slugs or session trees are rejected unless
  `allProjects` / `--all-projects` is explicitly passed by the owner;
- filters: FTS query (space-separated terms, trailing `*` prefix), project,
  session, topic substring, status, tag, limit (default 20, max 100), and
  maxSnippetChars (default 240, max 2000); snippets and metadata are bounded
  and redacted, never whole files by default; returns totals, `hasMore`,
  `truncated`, sync summary, and malformed-file diagnostics;
- requires `sqlite3` with FTS5; availability is checked with a clear error.

`worktree_status` runs read-only `git` commands against the resolved repository
root (argument `repo`, `HARBOR_REPO_ROOT`, or the git worktree root from cwd):

- `git worktree list --porcelain` supplies the worktree list, branch, HEAD SHA,
  detached/bare/locked/prunable flags;
- per worktree: `git status --porcelain=v1 -z` counts dirty, staged, unstaged,
  and untracked files; `git diff --numstat` and `git diff --cached --numstat`
  provide a short staged/unstaged diffstat; `git log -1 --format=%s` gives the
  HEAD subject;
- every command runs with `--no-optional-locks`, `GIT_OPTIONAL_LOCKS=0`, and
  `GIT_TERMINAL_PROMPT=0`.

`pr_status` reads GitHub pull requests and check rollups through `gh api` GET
endpoints for `refusedguy/Harbor-Harness` (overridden by `HARBOR_GITHUB_REPO`
or the `repo` parameter):

- PR fields: number, title, URL, head branch, base branch, head SHA, state,
  draft, mergeable, mergeStateStatus, created/updated times, additions,
  deletions, changed file count;
- `mergeable` and `mergeStateStatus` come from REST `mergeable` and
  `mergeable_state` (mapped to uppercase), with a single-PR detail GET when a
  list row omits merge state;
- check rollup combines commit check runs and commit statuses with name, kind,
  status, and conclusion; check fetch errors are reported per PR without
  failing the whole response;
- changed files come from paginated `GET /repos/{owner}/{repo}/pulls/{n}/files`
  up to `maxFiles` (default 50, max 200) with path, previous path, status,
  additions, deletions, and changes; full patch text is omitted by default and
  `includeDiff` returns redacted patches capped at 2000 characters per file;
  file fetch errors are reported per PR without failing the response;
- filters: open PRs by default, or one PR by number, branch/head filter, and
  optional closed/merged PRs.

`ci_run_status` and `ci_failure_findings` read GitHub Actions through `gh api`
(`GET` only) for `refusedguy/Harbor-Harness` (overridden by `HARBOR_GITHUB_REPO`
or the `repo` parameter):

- runs: workflow name/path, title, event, status, conclusion, branch, head SHA,
  PR number/link, run link, created/started/updated times, duration and queue
  seconds, attempt;
- jobs: name, status, conclusion, duration, failed step names, job link;
- failures: compact error excerpts from failed job logs, filtered for
  `##[error]`, compiler/test errors, failed tests, exceptions, and exit codes;
  capped by lines and characters per job, with duplicate and noise lines
  removed.

`project_affected` reads the `project-graph.json` artifact generated by the
`agent-map` workflow on `dev`. It maps changed files to owning projects
(longest directory match), then walks the reverse project-reference closure to
list affected projects and test projects.

## MCP tools and parameters

Successful calls return JSON text in a single `content[0].text` block. Input
errors and missing data return `isError: true` with a plain text message.
Every tool accepts `maxOutputChars` (default 32000, max 500000); if the encoded
JSON exceeds the cap, the result is a valid JSON envelope with `truncated:
true`, `originalChars`, `maxOutputChars`, and a bounded redacted `preview`.
CLI commands enforce the same cap and accept `HARBOR_MAX_OUTPUT_CHARS`.
Every tool accepts `maxOutputChars` (default 32000, max 500000); if the encoded
JSON exceeds the cap, the result is a valid JSON envelope with `truncated:
true`, `originalChars`, `maxOutputChars`, and a bounded redacted `preview`.
CLI commands enforce the same cap and accept `HARBOR_MAX_OUTPUT_CHARS`.

| Tool | Parameters | Behavior |
|---|---|---|
| `sessions_stats` | `since` (RFC3339, `YYYY-MM-DD`, `24h`, `7d`, or unix seconds/ms), `limit` (1-200, default 20), `sessionId`, `aggregateChildren` (default true), `detail` (default false) | Returns matching root session trees, per-session duration/tokens/cost/messages, and aggregate totals. Compact by default: root summaries with `childCount` only; `detail=true` includes per-child breakdown. A child `sessionId` returns its root tree. `since` includes a tree when any member was updated at or after the time. |
| `session_notes` | `action` (`list` default or `read`), `sessionId` (caller fallback when MCP `_meta` is absent), `path` (relative file or list subdirectory), `maxBytes` (1-262144, default 4096), `maxLines` (1-2000, default 120), `full` (default false; 32KiB/2000 lines when max flags are unset) | Root/parent lists or reads its own session tree (file list capped at 100 metadata entries); subagent lists or reads only its own folder. Reads return a bounded redacted head by default; raise `maxBytes`/`maxLines` or pass `full` for more. Rejects traversal and symlink escapes; redacts secrets; read-only. |
| `subagent_activity` | `since`, `limit` (1-200, default 10), `parentId`, `sessionId`, `activeOnly` (default false) | Returns recent child sessions with metadata, tokens/cost, message counts, last assistant time, active flag, and last tool name plus a redacted short command/target summary. No message prose or secrets. |
| `notes_search` | `query`, `sessionId` (caller fallback), `project`, `session`, `topic`, `status`, `tag`, `limit` (1-100, default 20), `maxSnippetChars` (20-2000, default 240), `allProjects` (default false), `rebuild` (default false) | Auto-syncs and searches the derived FTS5 notes cache within caller project/session scope; bounded redacted snippets/metadata and diagnostics; explicit `allProjects` for cross-project search. |
| `subagent_trace` | `sessionId` (optional: newest matching child when omitted), `parentId`, `since`, `limit` (1-200, default 20 candidates), `maxEvents` (1-1000, default 40), `maxTextChars` (1-2000, default 200), `includeOutputPreview` (default false) | Summary of phases/milestones/tools/CI/PR/cleanup/flags plus bounded chronological timeline, top 5 outputs/slow tools, repeated commands/reads. Conservative suspected failures; no prose/script bodies/secrets. |
| `worktree_status` | `repo` (optional path; defaults to `HARBOR_REPO_ROOT`, then git root from cwd) | Returns the resolved repo root, current worktree, and worktree list (capped at 20 entries with a note) with branch, HEAD SHA/subject, detached/bare/locked state, dirty file count, and staged/unstaged/untracked diffstat. Read-only git only. |
| `pr_status` | `repo`, `number`, `branch` or `head` alias, `includeClosed` (default false), `limit` (1-50, default 10), `maxFiles` (1-200, default 20), `includeDiff` (default false) | Returns open PRs or one PR by number with branch/head SHA/state/draft/mergeable/mergeStateStatus/updatedAt, additions/deletions/changedFiles, check rollup names/status/conclusion (capped at 50 with `checksTruncated`), and bounded changed-file list with per-file additions/deletions/changes. Patches are omitted unless `includeDiff` is true. `gh api` GET only. |
| `ci_run_status` | `repo`, `workflow` (name, `ci.yml`, `ci`, or numeric id), `branch`, `runId`, `limit` (1-50, default 5), `includeJobs` (default true) | Returns recent runs newest first with job summaries and failed step names; jobs capped at 15 per run with `totalJobs`/`jobsTruncated`. |
| `ci_failure_findings` | `repo`, `runId` (defaults to latest failed run matching filters), `workflow`, `branch`, `maxJobs` (1-20, default 3), `maxLinesPerJob` (1-300, default 30), `maxCharsPerJob` (200-20000, default 2000) | Returns run/job links, failed job/step summaries, and trimmed log excerpts. If no error lines match, returns a short tail marked `excerptSource: "tail"`. |
| `project_affected` | `files` (array of changed paths), `graph` (optional path to `project-graph.json`), `limit` (1-500, default 50) | Returns capped `affectedProjects`, `affectedTests`, and file mappings with totals and `truncated`/`hasMore`, counts, and `fallback`. Unknown files, empty input, unresolved/unknown references, or unsupported graph versions return every project and test (capped) with `fallback: true` and a reason. |

`project_affected` resolves the graph in this order: tool `graph` argument,
CLI `--graph`, `HARBOR_PROJECT_GRAPH`, then
`$XDG_CACHE_HOME/harbor-insights/project-graph.json` (or
`~/.cache/harbor-insights/project-graph.json`). If the file is missing, the
tool error explains how to download the `project-graph` artifact from the
latest successful `agent-map.yml` run on `dev`.

Expected graph schema:

```json
{
  "version": 1,
  "generatedFrom": "<sha>",
  "projects": [
    {
      "name": "Harbor.Application",
      "path": "src/Harbor.Application/Harbor.Application.csproj",
      "dir": "src/Harbor.Application",
      "references": ["Harbor.Abstractions"],
      "isTest": false,
      "fanIn": 3,
      "fanOut": 2
    }
  ],
  "tests": [
    {
      "name": "Harbor.Application.Tests",
      "path": "tests/Harbor.Application.Tests/Harbor.Application.Tests.csproj",
      "references": ["Harbor.Application"]
    }
  ]
}
```

`conservative`, `unresolved`, `conditional`, and `stats` fields are tolerated;
a conservative graph or one with unresolved references triggers the full
fallback. References may be project names or project/test paths.

## Local OpenCode MCP configuration

OpenCode 2.x uses the `mcp.servers` shape:

```json
{
  "mcp": {
    "servers": {
      "harbor-insights": {
        "type": "local",
        "command": ["/home/you/.local/bin/harbor-insights", "mcp"],
        "environment": {
          "HARBOR_PROJECT_GRAPH": "/home/you/.cache/harbor-insights/project-graph.json"
        },
        "enabled": true
      }
    }
  }
}
```

For OpenCode 1.x, put the same `harbor-insights` object directly under `mcp`.
The server speaks newline-delimited JSON-RPC 2.0 over stdio and implements
`initialize`, `notifications/initialized`, `ping`, `tools/list`, and
`tools/call`. The binary also has CLI subcommands for quick checks:

```bash
harbor-insights --list-tools
harbor-insights sessions --since 24h --limit 10 --detail
harbor-insights notes list --session-id <session-id>
harbor-insights notes read --session-id <session-id> --path notes.md
harbor-insights notes-search --session-id <session-id> --query "panels trace"
harbor-insights notes-search --session-id <session-id> --all-projects --query "READY_FOR_MERGE"
harbor-insights subagents --since 2h --limit 10 --active-only
harbor-insights trace --session-id <session-id>
harbor-insights trace --session-id <session-id> --max-events 80 --include-output-preview
harbor-insights worktrees --repo /mnt/projects/Harbor-Harness
harbor-insights prs --branch w16/example --limit 5
harbor-insights prs --number 4370 --max-files 20
harbor-insights prs --number 4370 --include-diff
harbor-insights ci-runs --workflow ci --branch dev --limit 5
harbor-insights ci-failures --workflow ci --branch dev
harbor-insights affected --file src/Harbor.Application/Foo.cs --file docs/DEVELOPMENT.md
```

`harbor-insights` with no arguments starts the MCP server.

## Security and read-only guarantees

- The OpenCode database is read through `sqlite3 -readonly`; no SQL writes,
  schema changes, or WAL truncation are issued. The database path is never
  taken from tool arguments, only from `HARBOR_OPENCODE_DB` or the CLI `--db`.
- `subagent_activity` returns session metadata, counters, timestamps, tool
  names, and redacted 120-character tool target summaries only. It does not
  return user/assistant message contents, message `data`, text or reasoning
  parts, prompts, tool outputs, or `execute` code.
- `subagent_trace` returns summary metrics, bounded/redacted input summaries,
  failure markers/short summaries, and optional bounded/redacted output
  previews only. It does not return user/assistant message prose, reasoning
  parts, full script/heredoc bodies, or secrets. Tool output previews are off
  by default.
- `notes_search` reads markdown note files and writes only its derived
  `notes.db` cache. It enforces the caller project/session scope by default;
  cross-project traversal requires explicit `allProjects`/`--all-projects`.
  Returned snippets are bounded and redacted, and whole file content is not
  returned. Malformed frontmatter is skipped with a diagnostic.
- `subagent_trace` returns summary metrics, bounded/redacted input summaries,
  failure markers/short summaries, and optional bounded/redacted output
  previews only. It does not return user/assistant message prose, reasoning
  parts, full script/heredoc bodies, or secrets. Tool output previews are off
  by default.
- `notes_search` reads markdown note files and writes only its derived
  `notes.db` cache. It enforces the caller project/session scope by default;
  cross-project traversal requires explicit `allProjects`/`--all-projects`.
  Returned snippets are bounded and redacted, and whole file content is not
  returned. Malformed frontmatter is skipped with a diagnostic.
- `session_notes` is read-only: it uses directory listings, stat, and bounded
  file reads; it never creates, writes, renames, or deletes files. It resolves
  the caller from MCP `_meta["ai.opencode/sessionID"]` (which overrides an
  explicit `sessionId`), walks the session parent chain for the root id, and
  rejects other project slug folders, other session trees, traversal, absolute
  paths, backslashes, symlinked path components, and symlink targets outside
  the allowed session root. Returned content is redacted for token-like
  strings, key/value secrets, CLI/URL secrets, and private key blocks.
- GitHub access uses `gh api` GET endpoints only, including the paginated
  `/pulls/{n}/files` changed-file reads. No workflow trigger, rerun, cancel,
  comment, merge, or push is performed.
- `worktree_status` runs read-only git inspection commands only
  (`worktree list`, `status`, `diff --numstat`, `diff --cached --numstat`,
  `log`, `rev-parse`) with `--no-optional-locks` and `GIT_OPTIONAL_LOCKS=0`.
  It does not checkout, reset, add, commit, prune, or fetch.
- The project graph is read from a local JSON file.
- Tool output contains metadata, token/cost counters, run/job status, git
  state, check status, and trimmed error excerpts. It does not return message
  contents, prompts, environment variables, or credentials. Log excerpts and
  tool summaries redact token-like strings and `key=value` secrets before
  returning.
- `gh`, `git`, and `sqlite3` stderr is capped in error messages and does not
  include environment dumps. Invalid repo paths and repo names are rejected
  before running commands.

## Artifact and binary download

The `harbor-insights` workflow runs on pull requests and pushes touching this
tool, its docs, or the workflow. It runs `go test ./...`, `go vet ./...`, and
`go build ./...`, smoke-checks the tool list, and uploads the Linux x64 binary
as artifact `harbor-insights-linux-x64` with 14-day retention.

Download and install the binary:

```bash
gh run list --repo refusedguy/Harbor-Harness --workflow harbor-insights.yml --branch dev --status success --limit 1 --json databaseId
gh run download <run-id> --repo refusedguy/Harbor-Harness --name harbor-insights-linux-x64 --dir /tmp/opencode/harbor-insights-bin
install -m 0755 /tmp/opencode/harbor-insights-bin/harbor-insights-linux-x64 ~/.local/bin/harbor-insights
```

Download the latest project graph artifact from `dev`:

```bash
gh run list --repo refusedguy/Harbor-Harness --workflow agent-map.yml --branch dev --status success --limit 1 --json databaseId
gh run download <run-id> --repo refusedguy/Harbor-Harness --name project-graph --dir ~/.cache/harbor-insights
export HARBOR_PROJECT_GRAPH=$HOME/.cache/harbor-insights/project-graph.json
```

## Limitations

- The project graph artifact depends on workstream #3 (`agent-map` workflow),
  which is not merged yet at the time this tool was added. Until it lands on
  `dev`, the tool returns download instructions rather than guessing a graph.
- `sessions_stats` reads the whole session table and aggregates in Go. It is
  fast for the local OpenCode database; very large databases would benefit
  from SQL-side aggregation.
- `since` filters session trees by last update, but token/cost/message totals
  are the database's all-time per-session counters and are not sliced by time.
- `ci_run_status` inspects up to the most recent 100 runs before applying
  `workflow`/`branch` filters. Older runs need a specific `runId`.
- GitHub log endpoints can expire or be unavailable for older runs; findings
  keep the job/step summary and record the log fetch error.
- Failure excerpts are filters over real logs, not a full parser. When no
  error-pattern line matches, a short tail of the log is returned and marked.
- `subagent_activity` defines active as a non-archived session row updated in
  the last 5 minutes. Last tool fields come from tool parts and are omitted when
  those tables or columns are absent; legacy part scans are capped at 5000 rows.
- `subagent_trace` is a heuristic analyzer over tool parts and synthetic shell
  completion messages. Phase classification, cleanup-before-merge, stale-base,
  CI red-cycle, and self-merge signals are heuristics from bounded commands and
  metadata, not a full semantic log parser. Tool output failure markers are only
  scanned for CI/test commands. Part scans are capped at 5000 rows; timeline
  defaults to 40 events (max 1000), top lists 5, and previews are opt-in.
- `notes_search` requires `sqlite3` with FTS5 support and a writable cache
  directory. The format parser accepts only simple key: value frontmatter with
  title/status/tags/updated; unsupported or malformed frontmatter is skipped
  with a diagnostic. Markdown files larger than 1MiB or binary files are
  skipped. The default caller scope cannot read sibling sessions or other
  project slugs; the cache may hold rows from earlier `allProjects` syncs but
  search SQL always applies the caller scope or explicit filters.
- `subagent_trace` is a heuristic analyzer over tool parts and synthetic shell
  completion messages. Phase classification, cleanup-before-merge, stale-base,
  CI red-cycle, and self-merge signals are heuristics from bounded commands and
  metadata, not a full semantic log parser. Tool output failure markers are only
  scanned for CI/test commands. Part scans are capped at 5000 rows; timeline
  defaults to 40 events (max 1000), top lists 5, and previews are opt-in.
- `notes_search` requires `sqlite3` with FTS5 support and a writable cache
  directory. The format parser accepts only simple key: value frontmatter with
  title/status/tags/updated; unsupported or malformed frontmatter is skipped
  with a diagnostic. Markdown files larger than 1MiB or binary files are
  skipped. The default caller scope cannot read sibling sessions or other
  project slugs; the cache may hold rows from earlier `allProjects` syncs but
  search SQL always applies the caller scope or explicit filters.
- `worktree_status` inspects each worktree with `status` and `diff`, so very
  large dirty trees take longer. Untracked entries report file counts without
  line counts; bare and prunable worktrees skip status and diffstat. The
  worktree list is capped at 20 entries with a note when more exist. The
  worktree list is capped at 20 entries with a note when more exist.
- `session_notes` allows a root session to read its own tree and its descendant
  subagent folders. A subagent can list and read only its own folder; it cannot
  read ancestor or sibling folders. If the OpenCode database is missing or the
  caller session is not found, the tool treats the caller as a standalone root
  with only its own folder and records a note; slug computation then uses the
  current repo root. Listings are capped at 100 files. Reads default to
  4KiB/120 lines and lower than the old defaults; raise `maxBytes`/`maxLines`
  or pass `full` when a larger file is needed.
- `pr_status` uses REST fields; `mergeStateStatus` is REST `mergeable_state`
  uppercased (the tool avoids GraphQL POST). `mergeable` can be null while
  GitHub computes it. The PR list inspects at most the 100 most recently
  updated PRs, the check rollup is capped at 50 entries per PR with
  `checksTruncated`, and changed files are fetched page by page up to `maxFiles`
  (default 20) with full patches omitted unless `includeDiff` is true (then
  redacted and capped at 2000 characters per file).
- `sqlite3`, `gh`, and `git` must be installed for the tools that use them.
  CI/PR tools require `gh auth login` or `GH_TOKEN` with read access.

## Running tests

From `tools/harbor-insights/`:

```bash
go test ./...
go vet ./...
go build ./...
```

The tests cover session child aggregation and filters, `since` parsing,
SQLite schema tolerance and legacy fallback (skipped if `sqlite3` is not on
`PATH`), session-notes list/read, root and subagent access denial, traversal
and symlink escape rejection, redaction/limits, MCP `_meta` caller identity,
subagent activity filters, tool summary redaction/truncation, legacy
message/part fallback, git worktree status/diffstat (skipped if `git` is not on
`PATH`), PR filtering, changed-file pagination, check rollup via a fake `gh`,
CI run filtering and timing, log filtering/caps/redaction, graph
closure/fallback, MCP protocol handling, CLI exits, subagent trace fixture
timeline/durations/wait gaps/redaction/false-positive guards/metrics/flags,
notes frontmatter validation, FTS5 ingestion idempotency/update/delete/ranking,
notes access scoping and rebuild, malformed note diagnostics, output budget
caps/envelopes, and compact defaults for notes/trace/affected.
