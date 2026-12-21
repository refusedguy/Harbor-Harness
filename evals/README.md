# evals v0 — external task-solving baseline (no runtime changes)

External runner: fixture → Harbor CLI (`ask`, plain events) → timeout →
independent verifier → artifacts + verdict. See `docs/EVALS.md`.
Related: #40, spec 17 §2.

```bash
# from repo root (build the CLI first):
dotnet build apps/Harbor.App.Cli -c Release
export KILO_API_KEY=klo_...
dotnet run --project tools/Harbor.Evals -c Release -- --tasks evals/tasks --profile evals/profiles/local.json --attempts 1
```

Results land in `evals/results/<batch>/` (gitignored). Batch summary:
`summary.json` + `SUMMARY.md` (aggregates + per-task table: verdict,
constraints, verify, exec, failure class, duration, cost).

## Seed set → spec 17 §2 scenarios

| Task | Spec §2 scenario |
|---|---|
| `py-fix-failing-test` | 1. small logic bug |
| `py-total-guard`, `guard-divide`, `py-cli-guard` | 2. null/empty edge |
| `fix-empty-input`, `json-edit-port` | 3. small API-adjacent change (localized edit) |
| `multi-file-todo` | 4. multi-file change by pattern |
| `shell-sorted-list` | 4/8. constrained generation (untouched inputs, exact output) |
| `keep-public-api` | 8. forbidden public-API change (signatures verified, not trusted) |
| `readonly-diagnosis` | 7. read-only diagnosis (no-change + artifact) |

Scenarios 5 (behavior-preserving refactor), 6 (broken build), 9 (work over
user changes), 10 (contradictory spec) and the separate runtime-resilience
set (cancellation, reconnect, crash, retries) are v1/follow-up scope.

## Add a task

Copy `tasks/guard-divide/`, keep `task.json` schema v1, write `prompt.md`,
`verifier/verify.sh` (args: workspace, verificationOutput; exit 0 always on
a completed verification, checks JSON with pass/fail/inconclusive), and
`constraints.json`. Verifier must never depend on agent claims — only files.

## Hashline diagnostic fixtures and A/B profiles

Six targeted fixtures cover line-hash anchor pressure points:

| Task | Focus |
|---|---|
| `anchor-duplicate-line` | edit only the second repeated line |
| `anchor-indentation-nested` | tab-indented nested line, indentation-sensitive lookup |
| `anchor-large-window` | edit line 2145 of a 2500-line file via offset/limit |
| `anchor-block-replace` | replace a five-line block with two lines |
| `anchor-crlf-insert-delete` | delete and insert while preserving CRLF and no trailing newline |
| `anchor-stale-drift` | stale anchor after an external script changes the file |

The comparison profiles use the existing `deepseek` provider config
(`providers/deepseek.json`) with its default model `deepseek-chat`, written
qualified as `deepseek/deepseek-chat` in the profile `model` field and
`HARBOR_MODEL`. The two profiles differ only by `HARBOR_HASHLINE=1` in
`harbor.env`; both point at the same `cliDll` and otherwise carry identical
env.

Required API key: `DEEPSEEK_API_KEY`.

```bash
# from repo root, build the CLI once for the commit under test:
dotnet build apps/Harbor.App.Cli -c Release
export DEEPSEEK_API_KEY=sk-...

# Baseline arm (no HARBOR_HASHLINE):
dotnet run --project tools/Harbor.Evals -c Release -- \
  --tasks evals/tasks --profile evals/profiles/deepseek-baseline.json \
  --batch hashline-baseline --attempts 3

# Treatment arm (HARBOR_HASHLINE=1):
dotnet run --project tools/Harbor.Evals -c Release -- \
  --tasks evals/tasks --profile evals/profiles/deepseek-hashline.json \
  --batch hashline-treatment --attempts 3
```

Run both arms on the same commit and keep attempts matched. The v0 runner
runs tasks sequentially, so interleave arms per task or reverse task order on
alternating attempts if running subsets. Three attempts are diagnostic, not a
statistical proof. Count timeouts in the denominator and report `cost` as
unknown until `usage.json` is wired.

The same A/B pair is also shipped for OpenRouter, with model
`openrouter/deepseek/deepseek-v4.1-flash-1214` in both the `model` field and
`HARBOR_MODEL` env. The provider is `openrouter`
(`providers/openrouter.json`). The runner passes any `*_API_KEY` variable from
its own environment into the child process without writing the value into an
artifact, so one exported key is enough:

```bash
export OPENROUTER_API_KEY=sk-...
dotnet run --project tools/Harbor.Evals -c Release -- \
  --tasks evals/tasks --profile evals/profiles/openrouter-baseline.json \
  --batch hashline-openrouter-baseline --attempts 3
dotnet run --project tools/Harbor.Evals -c Release -- \
  --tasks evals/tasks --profile evals/profiles/openrouter-hashline.json \
  --batch hashline-openrouter-treatment --attempts 3
```

The two OpenRouter profiles differ only by `HARBOR_HASHLINE=1` in the
treatment profile `harbor.env`. The model is deliberately not the OpenRouter
provider default (`anthropic/claude-3.5-sonnet` in `providers/openrouter.json`);
`DefaultModelDocClaimTests` records that divergence for both fields of both
profiles so a one-sided edit cannot pass quietly. All eval profiles set
`PYTHONDONTWRITEBYTECODE=1` so Python test runs do not create `__pycache__`,
which the fixtures forbid.

### CI dispatch

The `evals` workflow accepts a `profile` input (one path, or a comma-separated
list for paired arms), plus `attempts`, `tasks`, and an optional `batch` prefix.
It derives the required secret name from each profile's provider `authEnvVar`
in `providers/<provider>.json` and checks that secret in the runner
environment. The known secrets are `KILO_API_KEY`, `DEEPSEEK_API_KEY`, and
`OPENROUTER_API_KEY`; none are written to profiles or artifacts.

```bash
gh workflow run evals.yml --ref <branch> \
  -f profile=evals/profiles/openrouter-baseline.json,evals/profiles/openrouter-hashline.json \
  -f attempts=3 \
  -f batch=hashline-openrouter
```

The run uploads `evals-results-<sha>`. With the command above, the two arms use
batches `hashline-openrouter-openrouter-baseline` and
`hashline-openrouter-openrouter-hashline`. A single-profile dispatch uses the
`batch` value unchanged; separate dispatches with distinct `batch` values run
in parallel.

### Live A/B result (2026-12-20)

Runs `50640343408` (baseline) and `50640350533` (hashline) executed the two
OpenRouter profiles at commit `f84bf380` on 16 tasks with 3 attempts per arm.
Both runs are green; the artifacts are `evals-results-f84bf380...` for each
run. Cost is computed from session token usage and the OpenRouter catalog rates
in the archived attempt HOME (`prompt` 0.000000034, `completion` 0.0000006,
`input_cache_read` 0.0000000165 USD per token).

| Metric | Baseline | HARBOR_HASHLINE=1 |
|---|---:|---:|
| Solved | 48/48 (100%) | 48/48 (100%) |
| Cost (USD, 48 attempts) | 0.076724 | 0.077810 |
| Input tokens | 746,274 | 714,204 |
| Output tokens | 27,586 | 26,979 |
| Cache read tokens | 2,109,056 | 2,262,998 |
| Cache hit rate | 73.86% | 76.01% |
| Mean duration (s) | 6.39 | 8.52 |
| Median duration (s) | 5.39 | 6.84 |

Cache hit rate is `cache_read / (input + cache_read)`. Both arms solved every
attempt, so this sample gives no pass-rate evidence for promotion. The
hashline arm used 1.4% more cost and 33% more mean wall time while reading
fewer uncached input tokens; the 3-attempt sample is small and both runs ran
concurrently. Decision: keep `HARBOR_HASHLINE=1` opt-in; do not change the
default.

### Live A/B result (2026-12-21, after prompt tuning)

Runs `50836691885` (baseline) and `50836700605` (hashline) repeated the same
two OpenRouter profiles at commit `1bda5fa1` on 16 tasks with 3 attempts per
arm. Commit `8be325c7` only removed three blank source lines outside prompt
literals so the cited `SystemPromptBuilder.cs:180` line stays valid. Cost uses
the same catalog rates as above.

| Metric | Baseline | HARBOR_HASHLINE=1 |
|---|---:|---:|
| Solved | 48/48 (100%) | 48/48 (100%) |
| Cost (USD, 48 attempts) | 0.066159 | 0.067787 |
| Input tokens | 613,446 | 654,285 |
| Output tokens | 22,617 | 22,523 |
| Cache read tokens | 1,923,146 | 1,941,081 |
| Cache hit rate | 75.82% | 74.79% |
| Mean duration (s) | 6.64 | 6.48 |
| Median duration (s) | 5.93 | 5.95 |
| Tool calls | 245 | 247 |
| Tool errors | 24 | 16 |
| Permission denies | 16 | 14 |

Both arms again solved every attempt. The hashline arm used 2.46% more cost
and 6.65% more uncached input tokens, with one point lower cache hit rate and
effectively the same median wall time (5.95 s vs 5.93 s). Combined with the
2026-12-20 run, this gives no pass-rate evidence and no cost or latency win
for making hashline the default. Decision: keep `HARBOR_HASHLINE=1` opt-in;
do not change the default.

## Manual agent-claim annotation (v0)

`agentClaim` (`success | failure | unknown`) is set by a human, never parsed
from the transcript. After a batch finishes:

1. Read `results/<batch>/<task>/attempt-N/stdout.raw.log`.
2. Edit that attempt's `verdict.json`: set `agentClaim`, and `falseSuccess`
   (`true` only on explicit success claim + proven check failure).
3. Recompute the batch summary (no re-run):
   `dotnet run --project tools/Harbor.Evals -c Release --no-build -- --tasks evals/tasks --profile evals/profiles/local.json --summarize <batch>`.

## Live-run disclaimer

Live evals on a rotating endpoint measure Harbor together with the
provider's current routing policy. Results are diagnostic/descriptive;
single runs and small samples prove neither improvement nor non-regression.
Scripted runs check runtime on a controlled stream but do not replace
measuring the model's task-solving. Interleaved A/B (alternating versions
close in time, randomized order, no cherry-picking, model id recorded,
timeouts counted) only for behavioral changes; no automatic live
non-regression gate.

## Open (v1 / follow-ups, not v0)

- `usage.json` cost wiring (full cost to success stays `unknown` until then).
- Windows verifiers (`task.json → verifier.windows` is empty; Unix only).
- Short-lane timeouts (per-task 240 s, suite deadline 12 min) for live CI.
