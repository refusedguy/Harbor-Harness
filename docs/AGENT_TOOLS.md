# Agent tools

Index of the Harbor tools and helpers agents should reach for before writing
ad-hoc `gh`, `git`, or `rg` loops. Every command and tool name here is checked
against the tree. Full flags, limits, and security guarantees live in the linked
documents.

The repository forbids local `dotnet build`, `restore`, `test`, `run`, and
`publish`; CI is the verification for product changes. Tree and docs gates,
Go tooling under `tools/`, and Python helpers need no .NET SDK and can run
locally. Put scratch files, logs, and worktrees under
`/home/nbook/Projects/tmp/` (global agent rule), not `/tmp`.

## Route by task

| Need | Start with | Reference |
|---|---|---|
| Find the owner and affected tests for changed files | `harbor-insights` MCP `project_affected` when MCP/Code Mode is available; CLI fallback `harbor-insights affected` or `agent-map affected` in shell-only contexts | [Agent map](./AGENT_MAP.md) |
| Check PR state, mergeability, and checks | MCP `pr_status`, or `harbor_prs.py` | [Agent observability](./AGENT_OBSERVABILITY.md) |
| Diagnose a failed CI job | MCP `ci_failure_findings`, or `harbor_ci_failures.py` | [Agent observability](./AGENT_OBSERVABILITY.md) |
| Measure CI wall, queue, build, and cache time | `harbor_ci_cycle.py` | [Benchmarks](./BENCHMARKS.md) |
| Read or write session notes, search past notes | MCP `session_notes` and `notes_search` | [Agent observability](./AGENT_OBSERVABILITY.md) |
| Inspect subagent progress, cost, and traces | MCP `subagent_activity`, `sessions_stats`, `subagent_trace` | [Agent observability](./AGENT_OBSERVABILITY.md) |
| Inspect worktrees and dirty state | MCP `worktree_status` | [Agent observability](./AGENT_OBSERVABILITY.md) |
| Create, clean, or sweep agent worktrees | `tools/worktree-ops.sh` (`new`, `clean`, `sweep`) | [Worktree lifecycle](#worktree-lifecycle) |
| Install a CI release binary locally or verify a dry run | `tools/install-harbor-ci.sh` | [Release binary install](#release-binary-install) |
| Render UI screens and capture real-terminal artifacts | `harbor ui-debug --all --out DIR`, `tools/ui-artifacts/capture.sh` | [UI debug](./UI_DEBUG.md), [UI artifacts](./UI_ARTIFACTS.md) |
| Compare two UI debug galleries | `tools/ui-artifacts/gallery_diff.py --baseline DIR --candidate DIR` | [UI debug](./UI_DEBUG.md) |
| Run tree, docs, and repo gates | `tools/bin/harbor-gates-linux-x64 all` | [CI and gates](./CI_AND_GATES.md), [CI gates](./CI_GATES.md) |
| Inspect a build log or cache | `tools/binlog-analyzer`, `build/verify-nuget-cache.py` | [binlog-analyzer](../tools/binlog-analyzer/README.md) |
| Measure startup, memory, TUI idle CPU/RSS, TTFF, or load | `tools/startup-budget.sh`, `tools/ui-perf/ui_perf.py`, `tools/measure-tui-ttff.sh`, `tools/acceptance/`, `tools/load/` | [Development](./DEVELOPMENT.md), [Benchmarks](./BENCHMARKS.md) |
| Run evals or regenerate demo GIFs | `tools/Harbor.Evals`, `tools/regen-demo.sh` | [Evals](./EVALS.md), [Demo GIFs](./DEMO_GIFS.md) |

## harbor-insights (MCP server and CLI)

`harbor-insights` is a read-only local MCP server over stdio and a CLI that
prints JSON. The local OpenCode config registers it as the `harbor-insights`
MCP server (`~/.config/opencode/opencode.jsonc`). The installed binary is
`~/.local/bin/harbor-insights`; `harbor-insights --list-tools` prints the MCP
tool list. See [tools/harbor-insights/README.md](../tools/harbor-insights/README.md)
and [Agent observability](./AGENT_OBSERVABILITY.md) for parameters, security
guarantees, and artifact download steps.

| MCP tool | CLI command | Use when | Compact defaults and limits |
|---|---|---|---|
| `project_affected` | `affected` | Map changed files to owning projects and affected test projects through `project-graph.json`. | `limit` 50 (max 500); returns `fallback: true` when a file is unknown or the graph is unresolved. |
| `sessions_stats` | `sessions` | See session trees, duration, tokens, cost, and message counts. | `limit` 20 (max 200); root summaries only until `detail: true`. |
| `session_notes` | `notes list` / `notes read` | List or read your OpenCode session notes tree. Root sessions read their own tree; subagents read only their own folder. | List capped at 100 files; read defaults 4096 bytes / 120 lines; `full` raises to 32 KiB / 2000 lines; `maxBytes` max 262144, `maxLines` max 2000. |
| `notes_search` | `notes-search` | Search session notes through the derived FTS5 cache at `~/.cache/harbor-insights/notes.db`. Default scope is your project and session tree. | `limit` 20 (max 100), snippet 240 chars (max 2000); pass `allProjects: true` only for cross-project search. |
| `subagent_activity` | `subagents` | See recent child sessions, tokens/cost, and the last tool with a redacted target summary. | `limit` 10 (max 200); `activeOnly` means updated in the last 5 minutes. |
| `subagent_trace` | `trace` | Analyze one child or root session: phases, milestones, tool durations, CI/PR signals, repeated reads, timeline, and flags. | `maxEvents` 40 (max 1000), `maxTextChars` 200 (max 2000), `includeOutputPreview` false; defaults to the newest matching child when `sessionId` is omitted. |
| `worktree_status` | `worktrees` | List worktrees, branches, HEAD, dirty/staged/unstaged/untracked counts, and diffstat with read-only git. | Worktree list capped at 20 with a note. |
| `pr_status` | `prs` | Read PR state, mergeability, checks, and changed files. | `limit` 10 (max 50), `maxFiles` 20 (max 200), checks capped at 50; patches only with `includeDiff: true`. |
| `ci_run_status` | `ci-runs` | Read recent workflow runs, jobs, timings, and failed step names. | `limit` 5 (max 50), jobs capped at 15 per run. |
| `ci_failure_findings` | `ci-failures` | Get trimmed error excerpts and job links for a failed run. Defaults to the latest failed run matching filters. | `maxJobs` 3 (max 20), 30 lines and 2000 chars per job; falls back to a marked log tail. |

Output budget: every MCP tool accepts `maxOutputChars` (default 32000, max
500000). CLI commands enforce the same cap and read `HARBOR_MAX_OUTPUT_CHARS`.
An oversized result returns a valid JSON envelope with `truncated: true`,
`originalChars`, `maxOutputChars`, and a redacted `preview`. Use explicit
higher limits or detail flags only when the compact output is insufficient.

Notes live under `~/.local/share/opencode/projects/<cwd-slug>/<root-session-id>/`.
Optional frontmatter accepts `title`, `status`, `tags`, and `updated`; the
first `# ` heading or filename is the title fallback. `session_notes` and
`subagent_trace` never return secrets, prompts, or reasoning content, and
output previews are opt-in.

```bash
harbor-insights sessions --since 24h --limit 10 --detail
harbor-insights notes list --session-id <session-id>
harbor-insights notes-search --session-id <session-id> --query "panels trace"
harbor-insights subagents --since 2h --limit 10 --active-only
harbor-insights trace --session-id <session-id>
harbor-insights worktrees --repo /mnt/projects/Harbor-Harness
harbor-insights prs --branch w16/example --limit 5
harbor-insights ci-runs --workflow ci --branch dev --limit 5
harbor-insights ci-failures --workflow ci --branch dev
harbor-insights affected --file src/Harbor.Application/Foo.cs
```

## Project map

`tools/agent-map` is a standard-library Go parser over `Harbor.slnx`,
`*.csproj`, and `Directory.Build.*`. It never runs `dotnet`. The `agent-map`
workflow publishes `project-graph.json` and `test-projects.json` from `dev`.
The schema, fallback rules, and workflow details are in
[docs/AGENT_MAP.md](./AGENT_MAP.md) and
[tools/agent-map/README.md](../tools/agent-map/README.md).

Prefer the `harbor-insights` MCP tool `project_affected` when MCP or Code Mode
is available. In shell-only contexts, use the CLI fallback
`harbor-insights affected --file ...` or `go -C tools/agent-map run . affected`.
`agent-map fetch` downloads into a staging directory and replaces
`project-graph.json` and `test-projects.json` only after a successful download,
so it works with `gh` versions that do not support `--clobber` and leaves an
existing cache untouched on failure.

```bash
# Download the latest dev graph into the harbor-insights cache path
go -C tools/agent-map run . fetch --out ~/.cache/harbor-insights

# Default agent-map cache is ~/.cache/harbor-agent-map
go -C tools/agent-map run . fetch

# Generate a graph from the current checkout without CI
go -C tools/agent-map run . generate --repo ../.. --out /home/nbook/Projects/tmp/harbor-agent-map

# Inspect counts, top fan-in/fan-out, and test mappings
go -C tools/agent-map run . stats --graph ~/.cache/harbor-insights/project-graph.json --top 10

# Affected projects and tests for one or more changed files
go -C tools/agent-map run . affected --graph ~/.cache/harbor-insights/project-graph.json \
  --file src/Harbor.Abstractions/ZLinqDropInAssemblyAttribute.cs \
  --file tests/Harbor.Abstractions.Tests/Harbor.Abstractions.Tests.csproj
```

`affected` exits 0 for a conservative fallback result, including unknown files,
empty input, unresolved references, or an unsupported graph version. Check
`fallback` and `fallbackReason` in the JSON. Exit 2 means usage or I/O error.
`harbor-insights` reads `~/.cache/harbor-insights/project-graph.json` by
default; set `HARBOR_PROJECT_GRAPH` or pass `graph` / `--graph` to override.
Refresh the cache when `Harbor.slnx`, project files, or `Directory.Build.*`
change. Run `stats` for the current project and test counts.

## PR and CI helpers

Prefer the bounded `harbor-insights` tools above for PR and CI status. The
owner-host scripts in `/home/nbook/Projects/harbor-w11/scripts/` watch all open
PRs and print compact state transitions:

```bash
# One-shot table for all open PRs, or specific PR numbers
/home/nbook/Projects/harbor-w11/scripts/harbor_prs.py
/home/nbook/Projects/harbor-w11/scripts/harbor_prs.py 4384 4385

# Continuous tracking; exits when all checks settle
/home/nbook/Projects/harbor-w11/scripts/harbor_prs.py --watch

# Filtered failed CI logs for open PRs or named PRs
/home/nbook/Projects/harbor-w11/scripts/harbor_ci_failures.py 4384
/home/nbook/Projects/harbor-w11/scripts/harbor_ci_failures.py --lines 40

# CI wall, queue, build job, and cache-step timing
/home/nbook/Projects/harbor-w11/scripts/harbor_ci_cycle.py --limit 15 --workflow ci --branch dev
```

The repo also carries [tools/pr-ops.sh](../tools/pr-ops.sh) for `gh` one-liners:
`pr-sweep`, `pr-fails <run-id> <job-id>`, `pr-build-errors <run-id> <job-id>`,
`pr-mergeable [PR...]`, `log`, `job-log`, and `pr-merge-if-green`. It is
read-only except `pr-merge-if-green`, and agents must not merge their own PRs.
Pull failed logs through bounded summaries or the `harbor-insights` CI tools,
not raw `gh run view --log-failed` dumps.

## Worktree lifecycle

[tools/worktree-ops.sh](../tools/worktree-ops.sh) creates and removes agent
worktrees under `${HARBOR_WORKTREE_ROOT:-/home/nbook/Projects/tmp}`. `new`
fetches `origin dev`, creates `<root>/harbor-<slug>` on branch `work/<slug>`
(override with `--branch B`), and refuses an existing path or branch. `clean`
refuses the main worktree, detached HEAD, dirty/untracked trees (unless
`--force`), and branches not merged into `origin/dev` (or whose `--pr N` is
`MERGED`); it removes the worktree, deletes the local branch, prunes metadata,
and deletes the remote branch only with `--delete-remote`. `sweep` reports all
worktrees under the root and removes only eligible ones with `--apply`. Both
`clean --dry-run` and `sweep` report only unless `--apply` is passed; the
current worktree is never removed.

```bash
tools/worktree-ops.sh new my-task
tools/worktree-ops.sh clean my-task --dry-run
tools/worktree-ops.sh clean my-task --delete-remote
tools/worktree-ops.sh sweep --apply
```

## Release binary install

[tools/install-harbor-ci.sh](../tools/install-harbor-ci.sh) installs the Linux
x64 binary from the latest successful `release.yml` run on `dev` (or `--run N`
or a pre-downloaded `--artifact-dir`). It downloads to scratch under
`/home/nbook/Projects/tmp`, verifies `Harbor.App.Cli --version` and `--help`
before touching the prefix, backs up an existing install to
`/home/nbook/Projects/tmp/harbor-install-backup-<timestamp>`, and swaps
`<prefix>/lib/harbor` plus the `<prefix>/bin/harbor` shim atomically. The
default prefix is `~/.local`; `--dry-run` verifies and prints the plan without
mutating the install or service; `--restart` opts into restarting the user
`harbor.service`, and `--no-service` forbids systemctl calls.

```bash
tools/install-harbor-ci.sh --dry-run
tools/install-harbor-ci.sh --no-service
tools/install-harbor-ci.sh --run 52001005155 --restart
tools/install-harbor-ci.sh --artifact-dir /home/nbook/Projects/tmp/harbor-artifact --prefix /home/nbook/Projects/tmp/fake-prefix --no-service
```

## UI inspection and visual QA

For every UI change, render the deterministic headless gallery matrix before
touching the interactive TUI by hand. `harbor ui-debug --all --out <dir>`
(aliases `harbor ui` and `harbor ui debug`) renders every welcome, workspace,
settings category, palette, registered builtin panel, overlay, layout, theme,
size and interaction scenario without an LLM or display, then writes
`manifest.json`, `index.html`, JSONL/text/ANSI frame dumps, per-frame PNG
screenshots and grouped contact sheets. Use `--list` to discover scenarios,
`--scenario ID|GLOB` or `--group NAME` for a subset, and `--validate` to fail
on matrix gaps or render failures without writing artifacts. JSON scenario
files still work (`harbor ui-debug <scenario.json> [--output FILE] [--present]
[--hold MS] [--linger MS]`). See [docs/UI_DEBUG.md](./UI_DEBUG.md) for the
full matrix, scenario fields and adding scenarios/tests, and
[docs/UI_ARTIFACTS.md](./UI_ARTIFACTS.md) for real-terminal capture through the
CI `ui-artifacts` job.

```bash
# Headless full matrix (screenshots, contact sheets, index.html, manifest.json)
harbor ui-debug --all --out /home/nbook/Projects/tmp/harbor-ui-debug
harbor ui-debug --list
harbor ui-debug --validate

# One group or scenario (JSON scenario file compatibility preserved)
harbor ui-debug --group panels --out /home/nbook/Projects/tmp/ui-panels
harbor ui-debug <scenario.json> --output /home/nbook/Projects/tmp/ui-frames.jsonl

# Real-terminal capture with a built binary or DLL (Ghostty under Xvfb and tmux)
tools/ui-artifacts/capture.sh --cli /path/to/Harbor.App.Cli --out /home/nbook/Projects/tmp/harbor-ui-artifacts

# Compare two headless gallery directories (exit 0 equal, 1 different, 2 invalid)
python3 tools/ui-artifacts/gallery_diff.py \
  --baseline /home/nbook/Projects/tmp/ui-before \
  --candidate /home/nbook/Projects/tmp/ui-after

# Report and gallery logic without a display
python3 tools/ui-artifacts/ui_artifacts.py --self-test
python3 tools/ui-artifacts/gallery_diff.py --self-test
```

A UI-changing PR must carry the line `UI artifacts: <url> (present | missing:
reason)` in its final answer and PR record. The workflow's sticky comment
supplies it. See [tools/ui-artifacts/README.md](../tools/ui-artifacts/README.md)
for the scripts and [docs/UI_AND_DESIGN.md](./UI_AND_DESIGN.md) for renderer
and design rules.

## Gates and repo checks

The compiled gate binary is `tools/bin/harbor-gates-linux-x64` (and
`-arm64`). `harbor-gates --list` prints every subcommand, `harbor-gates <gate>
--help` prints its flags, and `harbor-gates all` runs every tree gate in one
parallel table. `tools/check-local.sh` runs the compiled tree gates plus the
remaining Python gates. `tools/build-gates.sh` rebuilds the binary; use
`--check` or `--verify` before touching gate sources. The source layout and
contract are in [tools/gates/README.md](../tools/gates/README.md); gate tables
and floors are in [docs/CI_GATES.md](./CI_GATES.md) and the lane design in
[docs/CI_AND_GATES.md](./CI_AND_GATES.md).

```bash
# Docs checks for markdown-only changes
tools/bin/harbor-gates-linux-x64 check-md-links
tools/bin/harbor-gates-linux-x64 md-lint

# Every tree gate, and the list of pending Python gates
tools/bin/harbor-gates-linux-x64 all
tools/bin/harbor-gates-linux-x64 all --pending
tools/check-local.sh
```

Build, log, and cache helpers:

| Tool | Use when | Command |
|---|---|---|
| [tools/binlog-analyzer](../tools/binlog-analyzer/README.md) | Read an MSBuild `.binlog` for incremental-build evidence, skipped targets, compile times, and analyzer use without the SDK. | `go -C tools/binlog-analyzer run . <file.binlog>` or `-json` / `-format json`; CI also publishes `binlog-analyzer-linux-x64`. |
| [build/verify-nuget-cache.py](../build/verify-nuget-cache.py) | Check that a restored NuGet global-packages folder holds every package referenced by `project.assets.json`. | `python3 build/verify-nuget-cache.py --nuget <packages-dir> [project.assets.json ...]` |
| [tools/ci-cache-hygiene.py](../tools/ci-cache-hygiene.py) | See or prune stale GitHub Actions caches outside `dev`, `master`, and open PRs. Dry-run by default. | `python3 tools/ci-cache-hygiene.py` then `--apply` with `GITHUB_TOKEN`. |
| [build/ci-cache-breakdown.py](../build/ci-cache-breakdown.py) | Report the build-output cache payload by path class after a compile or restore. | `python3 build/ci-cache-breakdown.py --repo .` |
| `harbor-gates` measurement and inspection subcommands | Measure compile cost, project-graph shape, PR cost, test census, tests, skipped tests, guard triage, or contract domains. | `tools/bin/harbor-gates-linux-x64 measure-compile-cost --help`, `measure-project-graph`, `pr-cost`, `test-census`, `test-measurements`, `test-skips`, `guard-triage`, `contract-domains`. |

`tools/code-inspect.sh`, `tools/post-change-check.sh`,
`tools/ci-ui-tests.sh`, and `tools/ui-hygiene.sh` target the quarantined
`contrib/desktop-avalonia` tree and call `dotnet`/`dotnet test`. Do not use
them for product changes.

## Performance, memory, and profiling

These harnesses are report-only unless noted. Quote numbers with the run id,
commit, machine, sample count, and the measurement section in
[docs/BENCHMARKS.md](./BENCHMARKS.md).

| Tool | What it measures | Command |
|---|---|---|
| [tools/startup-budget.sh](../tools/startup-budget.sh) | Startup time and peak RSS for `--version`, `providers`, and `serve` against stable bounds. Report-only under host load. | `tools/startup-budget.sh [--binary PATH] [--enforce]` |
| [tools/measure-tui-ttff.sh](../tools/measure-tui-ttff.sh) | Real-PTY time to first frame for a binary or DLL, fresh isolated home per run. | `tools/measure-tui-ttff.sh <binary-or-dll> <label> [runs]` |
| [tools/ui-perf/ui_perf.py](../tools/ui-perf/ui_perf.py) | Report-only real-PTY idle welcome resources: CPU %, RSS/HWM, PTY bytes, frame markers, Kitty APC/deletes, optional unfocused window and self-test. | `tools/ui-perf/ui_perf.py --binary <artifact> --duration 8 --format table`; `--self-test` needs no Harbor binary. |
| [tools/measure-jit-workload.sh](../tools/measure-jit-workload.sh) / [measure-aot-workload.sh](../tools/measure-aot-workload.sh) | Offline `--version` / `--help` / `providers` spawn-to-exit medians for JIT and NativeAOT. | `tools/measure-jit-workload.sh [N]` / `tools/measure-aot-workload.sh [N]` |
| [tools/acceptance/measure-memory.sh](../tools/acceptance/measure-memory.sh) | Memory (MiB) of `serve` plus attach over a fixture set. | `tools/acceptance/measure-memory.sh <binary> <fixtures-dir> <out-dir> [KEY=VALUE ...]` |
| [tools/acceptance/dump-heap.sh](../tools/acceptance/dump-heap.sh) | CoreCLR full heap dump and `dumpheap -stat` for a session fixture. | `tools/acceptance/dump-heap.sh <binary> <session.jsonl> <session-id> <out-dir> [dotnet-dump]` |
| [tools/acceptance/live-ui-xvfb.sh](../tools/acceptance/live-ui-xvfb.sh) | Manual Ghostty/Xvfb UI captures and brand/mascot gallery. | `tools/acceptance/live-ui-xvfb.sh <binary> <workspace-dir> <out-dir> [--mode static|live|all|brand]` |
| [tools/load/harbor-load.mjs](../tools/load/harbor-load.mjs) | Offline end-to-end load profiles against real CLI/daemon processes with a loopback mock provider. | `node tools/load/harbor-load.mjs --binary <path> --profile smoke --out <dir>`; analyze with `node tools/load/analyze.mjs --out <dir>`. |

In-process interactive metrics live in `tests/Harbor.Tui.PerfTests`
(`InteractiveMetricsTests`): input latency, frame budget distribution, damage
ratio, allocations/GC, and parser throughput. CI runs it in the `perf-gate`
job; recorded runs and the real-PTY TTFF job are in
[docs/BENCHMARKS.md](./BENCHMARKS.md) §4.6. For behavioral PTY scenarios, the
in-repo test PTY layer is `tests/Harbor.E2E.Framework/Pty/PtySession.cs`
(`posix_openpt`/`posix_spawnp`, raw I/O, resize, output waits) driven by
`tests/Harbor.Tui.CellForge.PtyTests` with `AnsiTerminalBuffer` and
`MockLlmServer`; `tests/Harbor.E2E.Framework/TuiDriver.cs` embeds its own
Python PTY wrapper for E2E screen tests. `tools/ui-perf/ui_perf.py` is the
standalone streaming resource sampler (no built test host, no local dotnet);
the relationship and limits are documented in
[tools/ui-perf/README.md](../tools/ui-perf/README.md).

Profiling builds are opt-in with `-p:HarborDevDiagnostics=true`. The CoreCLR
JIT publish keeps PDBs and enables `dotnet-counters`, `dotnet-trace`,
`dotnet-dump`, `dotnet-gcdump`, and `dotnet-dump analyze`. The NativeAOT dev
publish enables EventPipe and symbols for `dotnet-trace`, `dotnet-counters`,
`dotnet-monitor`, `perf`, and `gdb`, but not managed heap dump analysis. Recipe
and caveats are in [docs/DEVELOPMENT.md](./DEVELOPMENT.md) §Dev diagnostics and
profiling; startup and memory findings are in [docs/BENCHMARKS.md](./BENCHMARKS.md)
§12.

## Source documents

- [AGENTS.md](../AGENTS.md): operational rules, layers, build and test rules.
- [CLAUDE.md](../CLAUDE.md): code conventions.
- [docs/AGENT_MAP.md](./AGENT_MAP.md) and [tools/agent-map/README.md](../tools/agent-map/README.md): project graph.
- [docs/AGENT_OBSERVABILITY.md](./AGENT_OBSERVABILITY.md) and [tools/harbor-insights/README.md](../tools/harbor-insights/README.md): observability MCP and CLI.
- [docs/UI_DEBUG.md](./UI_DEBUG.md): headless `harbor ui-debug --all` screen/state matrix, screenshots, contact sheets and manifest.
- [docs/UI_ARTIFACTS.md](./UI_ARTIFACTS.md) and [tools/ui-artifacts/README.md](../tools/ui-artifacts/README.md): real-terminal UI capture and the CI `ui-artifacts` job.
- [docs/CI_AND_GATES.md](./CI_AND_GATES.md), [docs/CI_GATES.md](./CI_GATES.md), and [tools/gates/README.md](../tools/gates/README.md): gates.
- [docs/DEVELOPMENT.md](./DEVELOPMENT.md), [docs/TESTING.md](./TESTING.md), and [docs/BENCHMARKS.md](./BENCHMARKS.md): development, tests, and measurements.
- [tools/README.md](../tools/README.md): helper script map.
