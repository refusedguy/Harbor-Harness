# Evals

Harbor evals measure whether the agent solves tasks with a real model. They
are an external runner under `tools/Harbor.Evals`, separate from the product
build and from merge gates. The full contract reference is
[evals/README.md](../evals/README.md); testing conventions live in
[TESTING.md](./TESTING.md).

## Manual workflow

The live evals workflow (`.github/workflows/evals.yml`) is `workflow_dispatch`
only. There is no schedule, no pull-request trigger and no required live-eval
check. A dispatch can run one profile or a paired baseline,treatment pair as
one batch, with a suite manifest, saved seed, explicit budget guards, timeout
lane and bounded infrastructure retry policy.

| Input | Purpose |
|---|---|
| `profile` | One profile path or comma-separated baseline,treatment pair under `evals/profiles/`. |
| `suite`, `tasks` | Optional suite manifest id and `--only` intersection. |
| `attempts`, `seed` | Attempts per task and saved paired schedule seed. |
| `max_estimated_cost_usd`, `max_attempts`, `max_duration` | Soft budget guards passed to the runner. |
| `timeout_lane` | `smoke` (cap 240 s), `standard` (cap 600 s) or `extended` (task-defined). |
| `batch` | Optional batch id; rerunning it resumes by skipping complete attempts. |

Live runs need a provider secret (`KILO_API_KEY`, `OPENROUTER_API_KEY` or
`DEEPSEEK_API_KEY`). Without the secret the workflow exits green with a
notice in the step summary. Secrets are never written to profiles or
artifacts.

## Artifacts

Each batch directory under `evals/results/<batch>/` contains batch summaries,
`report.json`, `REPORT.md` and per-attempt artifacts (`attempt.json`,
`verdict.json`, `usage.json`, `trace-stats.json`, `environment.json`, logs,
traces and verifier output). The manual workflow splits uploads into two
30-day artifacts:

- `evals-summary-<sha>`: `summary.json`, `SUMMARY.md`, `comparison.json`,
  `COMPARISON.md`, `pricing-snapshot.json`, `evaluation-plan.json`,
  `batch-metadata.json`, `run-status.json`, `report.json`, `REPORT.md`, and
  per-attempt `usage.json` / `trace-stats.json`.
- `evals-results-<sha>`: the complete diagnostic tree under `evals/results/`.

The compact report is a deterministic, model-free projection of those files.
It includes correctness, cost, token, efficiency and systems metrics,
warnings, comparison coverage and reliability/statistics summary, budget and
run-policy status, and links/paths to the full artifacts. `REPORT.md` is also
appended to the GitHub job summary.

The workflow scans both archives for configured `*_API_KEY` values and common
credential shapes before upload. Findings fail the workflow and print only
the path, line and finding kind.

## Reasoning capture

OpenAI-compatible providers receive OpenRouter's unified reasoning request
(`reasoning: { "effort": "low|medium|high|max" }`) only when the provider
config declares `capabilities.reasoning` (`providers/openrouter.json` declares
`auto`) and the request carries a reasoning effort. Set
`HARBOR_REASONING_EFFORT=low|medium|high|max` to apply it to the built-in
`code` agent; unset keeps the legacy request unchanged. The OpenRouter eval
profiles set `HARBOR_REASONING_EFFORT=medium`.

Streaming captures `delta.reasoning`, `delta.reasoning_content`, and the
text/summary items of `delta.reasoning_details` as thinking deltas while
ignoring encrypted details and duplicate aliases in the same chunk. Usage
`completion_tokens_details.reasoning_tokens` becomes `Usage.ReasoningTokens`,
which reaches trace `tokens_reasoning`, `usage.json` `tokens.reasoning`, and
plain-renderer output in `stdout.raw.log`.

Reasoning tokens count against the request's output-token cap (`max_tokens` or
`max_completion_tokens`). High or max effort can consume that cap and return
`finish_reason: "length"` with little or no visible answer; lower the effort
or raise the model's output cap.

## Deterministic contracts

The runner stays model-free for validation, summarization, comparison and
reporting:

- `--validate` checks tasks, suites and profiles without API keys or network.
- `--summarize` recomputes a batch from saved artifacts and its saved pricing
  snapshot.
- `--compare <baseline> <treatment>` produces `comparison.json` and
  `COMPARISON.md` with coverage, pair categories, regressions and deterministic
  paired task-cluster bootstrap statistics; it never calls a model.
- `--report <batch>` writes the compact `report.json` / `REPORT.md`.
- `--export-summary` stages the compact artifact set without raw traces or
  workspace trees.
- `--scan-secrets` checks an archive for secrets without printing values.

Budget flags are soft limits recorded in `run-status.json`: a started model
request can overshoot the remaining allowance, and incomplete or unknown usage
stops further attempts when a cost limit is set instead of continuing on a
fictitious zero. Attempts and infrastructure retries are distinct: planned
attempts stay in solved share and cost, failures are not automatically
retried into extra attempts, and interrupted attempt directories are archived
rather than deleted before a resumed run.

Deterministic runner, parser and reporting tests live in
`tests/Harbor.Evals.Tests` and run in ordinary CI without keys or paid
provider calls. Live results are diagnostic samples, never merge gates.
