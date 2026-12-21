# E2E load harness

Offline, deterministic load tests for real Harbor CLI and daemon processes. The
harness starts a local fake OpenAI-compatible provider, prepares throwaway
`HARBOR_HOME` directories and workspaces, runs scripted multi-turn sessions, and
keeps the raw metrics, logs, traces, sessions, spill files and provider request
stats for inspection. It never contacts a real provider and never needs an API
key.

## What this adds beside the existing suites

- [`tests/Harbor.LoadTests/`](../../tests/Harbor.LoadTests/README.md) is an
  in-process multi-session matrix over the real agent stack and
  [`MockLlmServer`](../../tests/Harbor.E2E.Framework/MockLlmServer.cs). It
  gates concurrent sessions, EventBus ordering, token-bucket admission and
  store backends without spawning the CLI.
- [`tools/acceptance/`](../acceptance/README.md) covers memory fixtures,
  heap dumps and PTY CellForge screenshots.
- This directory drives the shipped CLI entry points (`ask`, `serve`,
  `ipc-smoke`) end to end as separate processes. Its fake provider scripts
  tool batches, background subagents, large tool results, mixed sequential
  tools, long histories and many skills, and its analyzer reads Harbor's own
  logs, flight-recorder traces and session JSONL instead of trusting process
  exit codes alone.

## Requirements

- Node.js 18 or newer.
- Linux `/proc` for CPU/RSS/thread sampling. Other systems still run, with the
  `/proc` fields reported as zero.
- A Harbor CLI binary. Pass `--binary PATH` or set `HARBOR_LOAD_BINARY`.
- Optional: a `dotnet-trace` DLL or executable for `--dotnet-trace`, wrapped
  around each `ask` client with `--profile dotnet-sampled-thread-time` and
  Speedscope output.

## Quick start

```bash
node tools/load/harbor-load.mjs --list-profiles

# Fast self-check (a few hundred ms)
node tools/load/harbor-load.mjs \
  --binary ~/.local/bin/harbor \
  --profile smoke \
  --out ~/Projects/harbor-load/smoke

# Full stress matrix
node tools/load/harbor-load.mjs \
  --binary ~/.local/bin/harbor \
  --profile heavy \
  --out ~/Projects/harbor-load/heavy
```

The driver prints one line per scenario and then runs the analyzer with
`--check`. Artifacts stay under `--out`; the default output root is
`~/Projects/harbor-load/<run-id>`.

## Profiles and overrides

Profiles live in [`profiles.json`](./profiles.json). `--list-profiles` prints
their descriptions.

| Profile | Shape |
|---|---|
| `smoke` | One session, two turns, two parallel tools per turn. Harness self-check. |
| `light` | One session, 12 turns, one small tool per turn. |
| `batch` | One session, 50 turns, eight parallel read/search tools per turn. |
| `large-tools` | One session, 12 turns, four ~100 KB read/grep results per turn. |
| `mixed` | One session, 20 turns, eight read/bash/write/search calls per turn. |
| `soak` | Three sequential rounds of the light scenario to compare per-round growth. |
| `long-context` | One session, 300 turns, one small tool per turn. |
| `skills` | One session, 12 turns, 100 workspace skills. |
| `parallel` | Four concurrent sessions sharing one `HARBOR_HOME`. |
| `parallel-isolated` | Four concurrent sessions with isolated homes. |
| `subagents` | One parent session spawning four background explore subagents. |
| `subagents-fg` | Four concurrent sessions each spawning one foreground subagent. |
| `daemon` | Idle `serve` CPU/RSS plus an `ipc-smoke registered-provider` round-trip. |
| `heavy` | All stress scenarios except `light` and the isolated parallel variant. |

Override flags apply to every matching ask scenario: `--clients N`,
`--turns N`, `--batch N`, `--tools basic|large|mixed`, `--subagents N`,
`--rounds N`, `--timeout-seconds N`, `--chunk-delay-ms N`. Each client has a
hard timeout; on expiry the driver kills its process group and marks the run
failed. `--cleanup` removes generated fixture workspaces after each attempt;
homes with logs/traces/sessions are kept.

## Artifacts

Each run writes:

```
<out>/
  manifest.json                         profile, binary version, effective scenario definitions
  results.json                          pass/fail summary per scenario
  scenarios/<name>[/round-N]/
    scenario-result.json                client metrics, paths, expected counts
    client-N.{out,err,metrics.json}     raw output and wall/CPU/RSS/HWM/threads (plus .nettrace/.speedscope.json with --dotnet-trace)
    server/{server.log,server-stats.json}
    homes/shared/.harbor/...            logs/, traces/, sessions/, spill/
    work/                               fixture workspace (removed with --cleanup)
```

`analyze.mjs` prints a table plus report-only notes and invariant checks:

```bash
node tools/load/analyze.mjs --out ~/Projects/harbor-load/heavy
```

### Fail criteria (`--check`)

These are machine-independent invariants. A failure returns exit code 1:

- scenario error, nonzero client exit, timeout, or missing result files;
- provider request count or conversation key count differs from the scripted count;
- session or flight-recorder trace count differs from the expected count;
- subagent session count differs from expected, or a subagent ends in
  `Error`/`Aborted`;
- malformed JSONL in a session or trace file;
- any `[ERRO]`/`[FATAL]` line in Harbor's per-run log files;
- daemon scenario did not report listening, or `ipc-smoke` did not pass.

### Report-only

Wall time, CPU, RSS/HWM, threads, request bytes, log/trace/session/spill sizes,
turn/tool/LLM duration averages and p95, warnings, retries, permission or tool
non-ok outcomes, concurrency interleaving ratio and daemon idle CPU/RSS are
reported without thresholds. CI runners and developer machines differ enough
that absolute timings are not a sound pass/fail gate. Compare runs with the same
profile, binary and machine.

## Safety and cleanup

- The provider binds `127.0.0.1:0` only and implements the OpenAI chat
  completions SSE shape from canned scripts.
- The driver strips inherited `HARBOR_*` variables and anything that looks like
  a provider key/token/secret from child environments, writes a throwaway
  provider config pointing at localhost, and prints no environment values.
- Every child is spawned in its own process group; timeouts and interrupts kill
  the group. The provider receives `SIGTERM` and writes its final request stats
  before the driver moves on.
- A run does not touch the user's real `~/.harbor`: `HOME` and `HARBOR_HOME`
  point under the artifact directory.

## Typical resource use

Expect roughly 40-60 MB RSS per AOT CLI process, 70-140 MB for CoreCLR
diagnostics builds, 12-22 threads per process, and a few seconds for `heavy` on
a developer machine. The long-context profile is CPU-bound in session JSONL
logging and request serialization; parallel profiles also pay the shared
provider process and the machine's available cores. These numbers are
observations, not thresholds.
