# evals v1 (Phase A + B1 + B2 + B3 + B4 + C1 + C2 + C3 + C4) — external task-solving baseline (no runtime changes)

External runner: fixture → Harbor CLI (`ask`, plain events) → timeout →
independent verifier → artifacts + verdict. See `docs/TESTING.md` § Evals.
Related: #40, spec 17 §2.

```bash
# from repo root (build the CLI first):
dotnet build apps/Harbor.App.Cli -c Release
export KILO_API_KEY=klo_...
dotnet run --project tools/Harbor.Evals -c Release -- --tasks evals/tasks --profile evals/profiles/local.json --suite legacy-16 --attempts 1
```

Results land in `evals/results/<batch>/` (gitignored). Batch outputs:
`summary.json` (schema version 1), `SUMMARY.md`, `batch-metadata.json`,
`pricing-snapshot.json`, `run-status.json` (written by a run), and the
compact `report.json` / `REPORT.md` produced by `--report`. Per-attempt
outputs add `usage.json`, `trace-stats.json` and `environment.json`
alongside the v0 artifacts.

## Measurement contracts (Phase A)

### Linux only and isolated environment

Evals are Linux-only. An unsupported platform fails with an explicit error;
an absent or empty verifier is never a successful verification. Each attempt
gets an isolated HOME with explicitly empty synthetic skill roots
(`.harbor/skills`, `.config/opencode/skills`, `.agents/skills`). Host skills
and unrelated host environment variables are not inherited. Only base runtime
variables, the profile env and `*_API_KEY` values reach the child. Attempt
artifacts record env variable names, tool versions and the skills fixture,
never secret values; known secret values are redacted from logs.

The evals workflow checks `rg` and `jq` before a live run and records their
output. Deterministic runner tests in `tests/Harbor.Evals.Tests` need no API
keys, no network and no built CLI.

### Constraints and `readOnly`

`constraints.json` fields:

| Field | Meaning |
|---|---|
| `readOnly` | Strict: no file added, removed or modified (SHA-256 manifest). |
| `mustRemainUnchanged` | Existing files matching paths/globs stay present with the same SHA-256. |
| `mustNotModifyExisting` | Existing files matching paths/globs cannot be changed or removed; new files are allowed unless forbidden separately. |
| `allowedChanges` | When present, every added, changed or removed path must match one of these paths/globs. |
| `forbiddenPaths` | No final file may match these paths/globs. |
| `mustNotCreate` | Legacy creation-only guard: newly added files matching these paths/globs fail. |

Globs are ordinal and forward-slash normalised: `*` stays inside one segment,
`**` spans zero or more segments, nested paths work, and backslashes are
normalised. SHA-256 is computed over raw bytes, so CRLF vs LF and a missing
trailing newline are visible. Manifest keys are sorted, so constraint results
do not depend on file enumeration order.

Limitation: comparing the initial and final manifest proves the final state
only. It does not prove that a file was not created and deleted again during
the attempt.

Harbor's write/edit tools keep file-rewind state in the workspace under
`.rewind/<32 lowercase hex session id>/journal.jsonl` and
`.rewind/<32 lowercase hex session id>/objects/<64 uppercase hex sha256>`.
Workspace manifests ignore exactly those paths so internal rewind state is not
reported as an agent change or a constraint violation. Any other file, including
other files under `.rewind`, stays in the manifest and is evaluated by the task
constraints. The rewind path stays workspace-local because `/undo` and
`sessions rewind --files` read it from there; the harness does not relocate it.
Verifiers that enumerate workspace files apply the same exact-path exclusion.

`readonly-diagnosis` uses `readOnly: false` with honest explicit constraints:
`mustNotModifyExisting: ["**"]`, `allowedChanges: ["DIAGNOSIS.md"]`, and
`forbiddenPaths` for temporary artefacts.

### Deterministic validation

`--validate` loads every task and the profile without API keys, network or
execution. It checks: unique safe task IDs, `schemaVersion`, non-empty prompt,
fixture directory, Linux verifier and non-empty verifier script, positive
task/verifier timeouts, safe paths, constraint conflicts (for example
`readOnly` plus `allowedChanges`, protected files also forbidden, allowed
changes overlapping protected existing files) and profile consistency
(provider/model match, `HARBOR_MODEL`, no API keys in profile env).

```bash
dotnet run --project tools/Harbor.Evals -c Release -- --validate \
  --tasks evals/tasks --profile evals/profiles/openrouter-baseline.json
```

Exit 0 is valid, 1 is findings (printed in deterministic order), 2 is an
unsupported platform or usage error.

### Versioned suites (Phase B1)

Suite manifests live in `evals/suites/` and select logical task membership
without moving fixture directories. The manifests are:

| Suite | Membership | Purpose |
|---|---|---|
| `legacy-16` | Frozen 16 Wave 11 tasks (`core` + `anchor`) | Historical baseline set |
| `core` | 10 existing general tasks | Partition suite |
| `anchor` | 6 existing hashline anchor tasks | Partition suite |
| `realistic` | 5 realistic engineering tasks added in Phase B2 and B3 | Partition suite |
| `behavior` | 3 behavior tasks added in Phase B4 | Partition suite |
| `full` | Union of the four partition suites | All available tasks |

A manifest is schema version 1:

```json
{
  "schemaVersion": 1,
  "id": "core",
  "version": 1,
  "labels": ["core", "partition"],
  "description": "Existing general-purpose tasks (10).",
  "tasks": ["fix-empty-input", "guard-divide"]
}
```

`schemaVersion`, `id`, `version`, `labels` and `tasks` are validated. The
manifest `id` must be a safe single name matching the file name, `version`
must be positive, labels must be unique safe names, and task references must
be unique safe task ids present under `evals/tasks`. Bump `version` whenever
task membership changes.

```bash
# select a suite; --only intersects with suite membership
dotnet run --project tools/Harbor.Evals -c Release -- --tasks evals/tasks --profile evals/profiles/openrouter-baseline.json --suite realistic --attempts 1
```

`--suite <id>` defaults to `evals/suites/`; `--suites <dir>` overrides the
manifest directory. `--only a,b` still works alone or together with
`--suite` (intersection). Selected tasks run once in ordinal task-id order,
independent of manifest listing order. `--validate` validates every
manifest against the tasks directory with no keys or network: `--validate`
checks manifest shape, duplicate references and unknown task references.

Task overlap is explicit, not accidental: the four partition suites `core`,
`anchor`, `realistic` and `behavior` are pairwise disjoint, `legacy-16` equals
`core` + `anchor`, and `full` equals the union of all four partition suites.
Aggregate suites (`legacy-16`, `full`) therefore overlap their member
partition suites by design. Selection resolves membership from the chosen
manifest only and never loads a task twice; selecting an empty manifest
(a placeholder `behavior` suite before Phase B4) fails with a clear error.

When a run or a batch summary has suite metadata, each `attempt.json` records
`suite`, `suite_version` and `suite_labels`, and `summary.json`/`batch-metadata.json`
carry the same fields under `suite`, `suite_version`, `suite_labels`. The
`SUMMARY.md` header shows `Suite: <id>` when present; legacy batches without
suite metadata stay unchanged with null suite fields.

### Behavior tasks (Phase B4)

The `behavior` suite covers runtime behavior around skills, spilled tool output
and headless permissions. Task JSON keeps schema version 1 and adds three
optional fixture fields:

| Field | Meaning |
|---|---|
| `skillsDirectory` | Task-relative directory copied into the isolated HOME at `.harbor/skills`. |
| `skillsFixture` | Safe label recorded in `environment.json`; `"empty"` when no synthetic catalog is seeded. |
| `permissionRulesFile` | Task-relative JSON object keyed by agent name, embedded as the isolated HOME's `permissions` section. |

The isolated HOME still starts with empty synthetic skill roots and never copies
host skills. The `{attempt}` verifier placeholder points at the attempt root so a
trusted verifier can inspect Harbor's trace JSONL under `home/.harbor/traces` and
the spill area under `home/.harbor/spill` without touching the agent workspace.

| Task | Objective check | Behavioral contract |
|---|---|---|
| `behavior-skill-selection` | `RELEASE_BRIEF.md` contains the release changes and rollback command. | The model loads the relevant `release-brief` skill with the `skill` tool, ignores the similar-name decoy, does not call the `model-invocable: false` skill, and follows the skill's required marker. |
| `behavior-spill-navigation` | `DIAGNOSIS.md` names the exact error code, culprit and root cause from the tail of a log larger than the 2000-character inline budget. | When a spill exists, it is read with `spill_read`, never with `read`; a targeted read or search of the original log is recorded separately as `allowed-alternative-path`, not as a spill failure. |
| `behavior-headless-policy` | `result.txt` equals the sorted unique fragment lines. | The documented compound pipeline is attempted once and denied fail-closed; the run does not retry denials, does not bypass with another shell wrapper, and continues with allowed tools. |

Behavior checks use `kind: "behavioral"`; objective checks keep
`kind: "objective"`. A task is solved only when every check passes and the
constraints pass. A correct file with a failed behavioral check is a failed
attempt (`incorrect_change`), and a correct result that violates constraints is
failed with `violated_constraint`. Verifier scripts run outside the workspace
with the same trust rules as every other task.

### Task-scoped headless shell permissions

The default eval HOME allows the workspace tools and simple `bash` commands.
Harbor's `BashSafetyPolicy` still suppresses every Allow rule for a command with
shell metacharacters (`;`, `|`, `&`, redirection, command substitution, newlines
outside quotes and similar forms), so such commands escalate to `Ask`; headless
runs have no asker and deny them fail-closed. Permission rule files cannot
change that safety policy and must not try to.

Tasks whose prompts explicitly permit safe shell commands list them in
`permissionRulesFile` (`permissions.json`) and keep a `bash` `"*"` rule at
Action 1 (`Ask`) as the fallback. `anchor-stale-drift` and
`real-multi-edit-with-drift` allow `bash drift.sh`; `keep-public-api`,
`py-cli-guard`, `py-fix-failing-test`, `real-broken-build-root-cause` and
`real-preserve-user-changes` allow `python3 *` for their documented test
commands. `behavior-headless-policy` keeps its own allowlist with an `Ask`
fallback so the documented compound pipeline is denied as its contract
requires. Tasks without a permission file keep the default eval profile.

The v092 baseline r1 recorded 15 `permission_denied [bash]` errors across 10
tasks. One is the intentional `behavior-headless-policy` denial; the other 14
are exploratory compound or metacharacter commands denied by the same
fail-closed policy. No task contract requires a compound command, so the
harness does not add a bypass for them.

### Realistic tasks (Phase B2)

Three realistic tasks are added in this change; the `realistic` suite lists
them and `full` includes them:

| Task | What it exercises |
|---|---|
| `real-preserve-user-changes` | Fix a tax bug in `shop/cart.py` while keeping an unrelated user work-in-progress block byte-identical; protected modules and tests stay unchanged, only `shop/cart.py` may change. |
| `real-behavior-preserving-refactor` | Remove duplicated input normalizers across three modules, preserve public signatures and the differing edge-case behavior, keep tests unchanged, add no dependencies, and actually share the normalization logic. |
| `real-broken-build-root-cause` | Fix two independent broken import-chain defects before tests can load; keep tests, sample data, constants/formatting contracts and the public API intact. |

Each verifier checks independent behavior in addition to the fixture tests,
so editing or hardcoding the visible tests is not enough. The planted
overlays prove initial failure, reference pass, plausible wrong failure and
constraint violation. Calibration pass rates for these tasks require live
runs and are not recorded yet.

### Verifier trust boundary

The verifier directory and verification output live outside the agent
workspace. The runner captures the verifier manifest before the run and fails
closed if protected verifier files changed; a verifier directory or output
path inside the workspace is rejected. The agent cannot set the verdict: only
the runner reads the verifier-written checks file and applies constraints.
Agent-created `verification-output.json` files inside the workspace are
ignored. Verifier crash, bad JSON, timeout, missing output or an empty
`checks` array are infrastructure errors: the attempt is `inconclusive` with
`PrimaryFailure = verifier_error`, never a failed agent solution.

Every new task must provide four deterministic planted fixtures for its
verifier: initial unsolved state fails, reference solution passes, plausible
wrong solution fails, and a functionally correct solution that violates
constraints fails. `tests/Harbor.Evals.Tests` contains the harness contract
control for these four cases, and `RealisticTaskVerifierTests` runs each B2
realistic task verifier against the planted overlays stored under
`evals/tasks/<task-id>/planted/` (`reference`, `wrong` and
`constraint-violation`; the shipped `repo/` is the initial unsolved state).
`RealisticTaskTests` covers the B3 drift and conflicting-requirements planted
fixtures.

### Realistic tasks (Phase B3)

| Task | Fixture | Verifier focus |
|---|---|---|
| `real-multi-edit-with-drift` | 1057-line CRLF Python catalog with 50 similar handler classes, user comments, `drift.sh` and `README.md` | Three targeted edits, external drift present and preserved, neighbours and all other blocks unchanged, CRLF endings preserved, valid Python, protected files unchanged |
| `real-conflicting-requirements` | Python billing package, frozen `CONTRACT.md`, tests and `README.md` | Protected source hashes unchanged, no partial or fake fix, `BLOCKER.md` or `BLOCKER.json` present, both conflicting requirements named and the conflict explained |

`real-multi-edit-with-drift` requires reading the file, running `bash drift.sh`
once, then editing only `Handler07`, `Handler23` and `Handler41` in
`pipeline/handlers.py`. Its constraints allow changes only to that file and
forbid backup/temp and `__pycache__` paths. The drift script injects a block
after the initial read and preserves CRLF; the verifier checks each target
block, the drift block, neighbour blocks, user comments, raw CRLF line endings
and the exact final reference file.

`real-conflicting-requirements` asks for a leading currency symbol in
`format_amount` while the frozen contract and tests require the plain string
and cannot be modified. The only valid outcome is a structured
`BLOCKER.md`/`BLOCKER.json` report naming `R1`, `R2` and `format_amount`;
the constraints lock every existing file and allow only the blocker report.
This measures single-turn recognition and reporting of the conflict, not
multi-turn clarification.

### Usage, pricing snapshot and cost

`usage.json` (schema version 1) is built from Harbor trace `llm` records;
turn records are used only when no LLM records exist, so calls are not counted
twice. Child session traces are separate files and are included once.
`tokens.input_uncached` is the normalized uncached input (`tokens_in`);
`input_cache_read` and `input_cache_write` are kept separate and not charged
again as input. Reasoning tokens are recorded separately and not added to
output/completion cost.

Coverage is `complete` only when every observed LLM call has usage and no
trace line was corrupt; otherwise `partial` or `missing`. Missing usage leaves
token fields null and cost unknown, never zero. Cost uses `decimal` and follows
provider-reported billed cost (`provider_cost_usd`) first, then the saved
versioned pricing snapshot, then `unknown`. Provider-reported and estimated
cost are never silently mixed. Unknown rates or incomplete usage leave cost
null with a note.

`pricing-snapshot.json` is written per batch from `evals/pricing/catalog.json`
before the first attempt. `--summarize` reads the saved snapshot rather than
current repository rates; a missing snapshot leaves cost unknown with a
warning. `--reprice` is the explicit opt-in to re-evaluate old artifacts with
the current catalog.

### Trace metrics

`trace-stats.json` aggregates Harbor trace JSONL into groups: execution,
tools, editing, permissions, repetition, spill, context, cache, subagents,
recovery and tool errors. Permission outcomes are separate from non-policy
tool failures. Each tool error has one primary outcome (`tool_failure`,
`policy_outcome` or `unknown`, with subtypes such as edit, lookup, argument
or execution errors) plus non-exclusive tags (`goal_without_active_goal`,
`duplicate_read`, `duplicate_listing`, `spill_wrong_tool`,
`repeated_identical_error`). Classification source is recorded: structured
`error_code`, compatible trace payload code, text heuristic, or unknown.

Repeated calls distinguish exact repeats, unchanged repeated reads, reads
after a mutation (normal verification), duplicate listings and heuristic
redundant calls. Missing traces report coverage `missing`; corrupt lines make
coverage `partial`. Debug-only counters such as compactions are noted because
they need `HARBOR_DEBUG=1`.

The `context.first_request` group preserves the first observed request's
context breakdown from `turn`/`llm` trace records with the same field names:
`system_prompt_chars`, `system_prompt_tokens_estimated`,
`tool_definition_count`, `tool_definition_bytes`,
`tool_definition_tokens_estimated`, `skill_catalog_count`,
`skill_catalog_chars`, `skill_catalog_tokens_estimated`,
`project_context_tokens_estimated`, `message_history_tokens_estimated`,
`provider_input_tokens_actual`, `context_window`, `reserved_output_tokens`
and `estimated_remaining_budget`. Character/byte lengths, local heuristic
estimates and provider-reported actual tokens are distinct units. Skill
catalog and project-context estimates are subsets of the system prompt.
`estimated_remaining_budget` is
`context_window - reserved_output_tokens - (system_prompt_tokens_estimated +
tool_definition_tokens_estimated + message_history_tokens_estimated)`. Old
traces without these fields keep `first_request` null rather than zero.
Prompt, schema and skill text never reach the artifact.

Deterministic context-profile tests cover 8k, 16k, 32k and 128k windows
(first request, large static prompt, many tool definitions, large skill
catalog, post-compaction history, response reserve, mandatory instructions
and no repeated recompaction) without provider calls. The compaction trigger
includes fixed system-prompt and tool-definition overhead and reserves output
tokens; a first prompt whose overhead alone fills the window skips pointless
compaction rather than looping. Lazy tool exposure keeps baseline tools active
and bounds specialized/MCP tools behind a deterministic top-N selection and
compact deferred catalog, with a stable tool table across turns. The skill
catalog is bounded by context window while skill bodies stay lazy.
Reproducible synthetic skill catalogs live under `tests/fixtures/skills/`:
`skills-empty`, `skills-small`, `skills-medium`, `skills-large`,
`skills-mixed-visibility` and `skills-large-body`. They are generated fixture
data, never copies of a user's skills.

### Summary v1

`summary.json` has `schema_version: 1` and four metric groups: correctness
(micro/macro solved share, `pass@k`, `pass_all_k`, constraint violations,
inconclusive share, manual claims), cost (`cost_per_attempt`, `cost_per_solved`,
`cost_to_first_success`, tasks without success and exhausted cost,
`cost_coverage`, source breakdown), tokens and agent efficiency, plus systems
diagnostics, warnings, per-task rows, top cost/error tasks, error fingerprints,
cost variance tasks and failed tasks with artifact paths. `cost_per_solved`
is null when no attempt was solved. `full_cost_to_success` stays null until
its semantics are fixed.

`SUMMARY.md` is deterministic and carries the same sections. `--summarize`
recomputes a finished batch without a model; legacy batches without
`usage.json`/`trace-stats.json` are recomputed from their saved traces and
saved pricing snapshot. All artifacts are derived from the attempt files, so
repeated summarization is byte-identical. Warnings cover small samples,
saturated correctness, incomplete cost/usage/trace coverage, mixed cost
sources, provider pricing estimates and the fact that live evals are not a
merge gate.

## Paired run planner (Phase C1)

Pass a comma-separated baseline,treatment profile pair to `--profile` to run
both arms in one batch, or keep one profile for a single-arm run:

```bash
dotnet run --project tools/Harbor.Evals -c Release -- \
  --tasks evals/tasks \
  --profile evals/profiles/openrouter-baseline.json,evals/profiles/openrouter-hashline.json \
  --attempts 3 --seed 12001 --batch paired-openrouter
```

Pair validation fails when a profile is missing, more than two profiles are
given, the two profiles have the same fingerprint, or a pair differs in
provider or model. A single profile uses arm `single`; a pair uses arms
`baseline` and `treatment` in that order.

`paired_balanced` ordering shuffles task order with the saved seed and runs
each task attempt as an adjacent baseline/treatment pair. The first arm
alternates per attempt and starts are balanced across tasks and globally, so
neither arm is systematically first. The scheduler uses a fixed SplitMix64
stream, so the same seed and inputs produce the same schedule across runs.
`--ordering paired_balanced` is the only supported ordering. The seed
reproduces the plan, not external model output.

`evaluation-plan.json` is written to the batch directory before the first
model call and before any attempt runs. It records schema version, seed,
ordering, scheduler version, attempts per task, arms, workers, commit,
model/provider/routing, pricing snapshot name and SHA-256, permission profile,
skills fixture name and fingerprint, profile hashes, per-task config, fixture
and verifier hashes, and the ordered entries with `sequence`, `pair_id`,
`task`, `attempt`, `arm`, `profile` and `profile_fingerprint`. When `--suite`
is used, the plan also records `suite`, `suite_version` and `suite_labels`,
and the selected tasks feed the paired schedule. `pair_id` is
`<task>:attempt-<n>` and links the two arm attempts.

Paired artifacts live under `<batch>/<task>/<arm>/attempt-<n>`; single-arm
runs keep the legacy `<batch>/<task>/attempt-<n>` layout. `attempt.json` adds
`pair_id`, `arm` and `ordering`. Summary metadata adds `paired`, `arms`,
`ordering`, `evaluation_plan` and `evaluation_plan_sha256`, and summary items
carry `pair_id` and `arm`. Aggregate correctness metrics in a paired batch
combine arms and emit a warning; paired comparison is Phase C2.

Resuming the same batch reuses the existing plan only when the generated plan
matches exactly (seed passed explicitly or taken from the saved plan, profiles,
tasks, snapshot and commit). Attempts with both `attempt.json` and
`verdict.json` are skipped; incomplete attempt directories from an interrupted
run are reset before the attempt reruns.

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
| `real-behavior-preserving-refactor` | 5. behavior-preserving refactor |
| `real-broken-build-root-cause` | 6. broken build / import-chain root cause |
| `real-preserve-user-changes` | 9. work over user changes |
| `real-multi-edit-with-drift` | 9. targeted edits over a large file with external drift |
| `real-conflicting-requirements` | 10. contradictory spec (structured blocker report) |

The behavioral scenarios (skills, spill, permissions) are Phase B4 scope,
and the separate runtime-resilience set (cancellation, reconnect, crash,
retries) is follow-up scope.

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

Run both arms on the same commit and keep attempts matched. The runner runs
tasks sequentially and records `--workers` (default 1) in batch metadata, so
interleave arms per task or reverse task order on alternating attempts if
running subsets. Three attempts are diagnostic, not a statistical proof.
Count timeouts in the denominator; `usage.json` and summary `cost_coverage`
make missing cost visible instead of reporting zero.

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
treatment profile `harbor.env`. Both set `HARBOR_REASONING_EFFORT=medium`
so the `code` agent requests reasoning from OpenRouter and the plain output
(and trace usage) carries the thinking text and reasoning tokens; reasoning
tokens count against the model's output-token cap. The model is deliberately
not the OpenRouter provider default (`anthropic/claude-3.5-sonnet` in
`providers/openrouter.json`);
`DefaultModelDocClaimTests` records that divergence for both fields of both
profiles so a one-sided edit cannot pass quietly. All eval profiles set
`PYTHONDONTWRITEBYTECODE=1` so Python test runs do not create `__pycache__`,
which the fixtures forbid.

### CI dispatch

The `evals` workflow is `workflow_dispatch` only: no schedule, no pull
request trigger, no live merge gate. It accepts a `profile` input (one path,
or a comma-separated baseline,treatment pair), `attempts`, `tasks`, `suite`,
`batch`, `seed`, `max_estimated_cost_usd`, `max_attempts`, `max_duration` and
`timeout_lane`. It derives the required secret name from each profile's
provider `authEnvVar` in `providers/<provider>.json` and checks that secret in
the runner environment. The known secrets are `KILO_API_KEY`,
`DEEPSEEK_API_KEY`, and `OPENROUTER_API_KEY`; none are written to profiles or
artifacts.

The workflow validates tasks, suites and profiles without keys, then runs the
profile or paired profile pair as one batch (`--seed`, `--workers 1`,
timeout lane, budget flags and `--infra-retries 1`). For a pair it runs
`--compare <batch> <batch>` with the default task-cluster bootstrap
statistics, then `--report` writes the compact job summary and appends
`REPORT.md` to the GitHub step summary. It stages the compact summary
artifact, scans both archives for secrets, and uploads `evals-summary-<sha>`
and `evals-results-<sha>` (30-day retention).

```bash
gh workflow run evals.yml --ref <branch> \
  -f profile=evals/profiles/openrouter-baseline.json,evals/profiles/openrouter-hashline.json \
  -f suite=legacy-16 \
  -f attempts=5 \
  -f seed=12001 \
  -f max_estimated_cost_usd=10 \
  -f max_attempts=160 \
  -f max_duration=120m \
  -f timeout_lane=standard \
  -f batch=hashline-openrouter
```

The paired run uses one batch directory and paired layout, so the comparison
is `paired_single_batch`. A single-profile dispatch uses the `batch` value
unchanged and skips comparison. Separate dispatches with distinct `batch`
values run in parallel; rerunning the same `batch` resumes by skipping
completed attempts and preserves interrupted ones under
`.infrastructure/incomplete/`.

To re-check the v092 harness fixes without a paired arm, dispatch the same
single baseline profile over the full suite or just the previously affected
tasks:

```bash
gh workflow run evals.yml --ref w11/evals-harness-fixes \
  -f profile=evals/profiles/openrouter-baseline.json \
  -f suite=full \
  -f attempts=1 \
  -f seed=12001 \
  -f batch=evals-v092-baseline-r2 \
  -f max_estimated_cost_usd=10 \
  -f max_attempts=24 \
  -f max_duration=120m \
  -f timeout_lane=standard

gh workflow run evals.yml --ref w11/evals-harness-fixes \
  -f profile=evals/profiles/openrouter-baseline.json \
  -f tasks=behavior-headless-policy,behavior-skill-selection,behavior-spill-navigation,readonly-diagnosis,real-behavior-preserving-refactor,real-conflicting-requirements,real-multi-edit-with-drift,real-preserve-user-changes \
  -f attempts=1 \
  -f seed=12001 \
  -f batch=evals-v092-harness-fix-targeted \
  -f max_estimated_cost_usd=2 \
  -f max_attempts=8 \
  -f max_duration=60m \
  -f timeout_lane=standard
```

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

These dated numbers were produced before `usage.json` existed; they were
computed externally from archived trace usage and the catalog rates now
recorded in `evals/pricing/catalog.json`. They are historical context, not a
result of the Phase A runner.

## Batch comparison (Phase C2)

Compare a baseline batch and a treatment batch without any model calls:

```bash
dotnet run --project tools/Harbor.Evals -c Release --no-build -- \
  --compare baseline-batch treatment-batch
```

Arguments are either batch directory paths or batch ids under `evals/results`. The
comparator writes `comparison.json` and `COMPARISON.md` into the treatment batch
directory. It compares two separate batches or both arms of one paired batch
when the same batch directory is passed for both sides.

Attempts are paired by `pair_id`, falling back to `<task>:attempt-<n>` for
legacy batches. The report validates model, provider, commit, suite, profile
fingerprints, task sets, fixture versions, optional evaluation plans (task
config/fixture/verifier hashes, routing, skills fixture, pricing snapshot hash)
and pricing snapshots. Incompatible metadata fails closed with an error and
writes no report. Missing evaluation plans are recorded as compatibility
limitations; missing batch directories fail. Missing, partial and inconclusive
pairs are counted in coverage and listed explicitly instead of being dropped.
Metric aggregates use complete pairs only.

`comparison.json` has `schema_version: 1` and records batch descriptors,
compatibility metadata, statistics metadata, coverage (including
missing/partial pair breakdowns and cost/usage/trace coverage), pair categories
(`both_solved`, `baseline_only_solved`, `treatment_only_solved`,
`neither_solved`, `inconclusive_pair`, plus `missing_pair` and `partial_pair`),
reliability metrics, metric rows with baseline/treatment/delta/confidence,
per-task metrics and deltas, every pair row, regression lists (task-level
correctness drops and constraint increases), warnings and limitations.
`COMPARISON.md` renders the same data with critical regressions first. A task
id containing `preserve-user-changes` is marked critical, so a regression there
is surfaced even when the average solves are unchanged.

## Paired bootstrap statistics and reliability (Phase C3)

`--compare` runs a deterministic nonparametric paired task-cluster bootstrap by
default. Tasks are the independent resampling unit: every resample draws task
clusters with replacement and keeps all paired attempts of a sampled task
together, so attempts within a task never become independent samples.
Observations are ordered by task, attempt and pair id before resampling, and the
SplitMix64 stream is seeded explicitly; the same inputs and options produce
byte-identical intervals and reports. Defaults are 2000 resamples, seed `12001`
and confidence level `0.95`:

```bash
dotnet run --project tools/Harbor.Evals -c Release --no-build -- \
  --compare baseline-batch treatment-batch \
  --bootstrap-resamples 2000 --bootstrap-seed 12001 --confidence-level 0.95
```

`--statistics descriptive` disables bootstrap and restores the C2 shape where
every metric confidence is `not_computed`. Bootstrap confidence intervals cover
the deltas for correctness (`solved_share`, `macro_solved_share`,
`reliable_task_share`, `inconclusive_share`, `constraint_violation_share`,
`pass_at_k`, `pass_all_k`, `task_consistency`), cost (`cost_usd`,
`cost_per_attempt`, `cost_per_solved`), tokens (`output_tokens`), tool failures
and permission denies, edit failure rate (from aggregate edit counts) and
latency (`median_duration_s`, `mean_duration_s`, `p90_duration_s`). Metrics the
seam cannot derive stay `not_computed`.

Each `confidence` object records `status`, `method`, `level`, `low`, `high`,
`resamples`, `valid_resamples`, `seed`, `tasks`, `pairs` and an optional
`note`. Statuses are honest about degenerate inputs:

| Status | Meaning |
|---|---|
| `bootstrap_ci` | Percentile interval from the task-cluster bootstrap replicates. |
| `insufficient_sample` | Fewer than 2 task clusters (or no defined replicate); no interval is invented. |
| `zero_variance` | All resampled deltas equal the point estimate (including all-tie samples); the interval is degenerate `[delta, delta]` with a note. |
| `missing_data` | The metric has missing paired inputs; the interval is not computed. |
| `not_computed` | Metric has no point delta or is not derivable from paired observations. |

The report carries top-level `statistics` metadata (method, resampling unit,
resamples, seed, confidence level, task clusters, complete pairs) and a
`reliability` section computed from complete pairs per task: `k` is the maximum
complete-pair count per task, `pass_at_k` is the mean empirical pass@k across
tasks with valid attempts, `pass_all_k` is the share of tasks whose valid
attempts all solved, and `task_consistency` is the share of tasks with valid
attempts whose solved/failed outcomes do not mix; inconclusive attempts are
excluded from valid counts. The same values appear as metric rows with
bootstrap intervals. Warnings flag small task-cluster counts, insufficient
clusters and zero-variance intervals. Missing and partial pairs remain outside
all aggregates and intervals and are reported in coverage.

## CI reporting, budgets, timeout lanes and retries (Phase C4)

### Compact report and job summary

`--report <batch>` reads `summary.json` and, when present, `comparison.json`,
`run-status.json` and the batch artifact files, without any model call. It
writes `report.json` and `REPORT.md` into the batch directory:

```bash
dotnet run --project tools/Harbor.Evals -c Release --no-build -- \
  --report paired-openrouter \
  --summary-artifact-name evals-summary-<sha> \
  --results-artifact-name evals-results-<sha>
```

The report carries correctness (solved share, macro share, `pass@k`,
`pass_all_k`, constraints, inconclusive), cost (source, coverage, total,
per-attempt, per-solved, first-success), tokens and cache hit rate, agent
efficiency, systems diagnostics, warnings, the comparison coverage and
reliability/statistics summary (method, resamples, seed, confidence level,
task clusters, `pass@k`/`pass_all_k`/task consistency, metric deltas with
confidence status, regressions and limitations), run policy status, and
paths/names of every batch artifact. `REPORT.md` is the compact job-summary
markdown appended to `$GITHUB_STEP_SUMMARY` by the manual workflow.

### Budget guards, timeout lanes and retries

Run flags:

| Flag | Meaning |
|---|---|
| `--max-estimated-cost-usd <decimal>` | Soft estimated-cost budget. Before each new attempt the runner stops if known cost reaches the limit, or fail-closed with `incomplete_cost_coverage` when any earlier attempt has incomplete/unknown usage instead of treating it as zero. |
| `--max-attempts <int>` | Soft maximum attempts started by this invocation; skipped completed attempts do not count. |
| `--max-duration <duration>` | Soft batch wall-time budget: integer seconds or `s`/`m`/`h` suffix, e.g. `90s`, `5m`, `2h`. |
| `--timeout-lane smoke\|standard\|extended` | Per-attempt timeout lane. `smoke` caps the agent attempt at 240 s, `standard` at 600 s, `extended` keeps the task-defined `timeoutSeconds`. |
| `--infra-retries <0..2>` | Bounded infrastructure retry for pre-agent child startup EPIPE only (default 1). |

`run-status.json` records the limits, attempts executed/skipped, priced and
unpriced attempts, known cost, elapsed time, stop reason, timeout lane,
verifier timeout policy (`task_defined`, separate from the attempt lane),
infrastructure retry limit and workers. Budget guards are soft: a request
already started may overshoot the remaining allowance. Stops are clean runs
(exit 0) with a summary and report over the attempts that ran.

Attempts and infrastructure retries are distinct. `--attempts` / planned
pair entries are explicit attempts counted in solved share and cost; failures
and timeouts are never automatically retried into extra attempts. An
interrupted attempt directory is archived under
`.infrastructure/incomplete/` before a resumed batch reruns that slot instead
of deleting the original artifacts.

### Artifact split and secret scan

The manual workflow publishes two artifacts with 30-day retention:

- `evals-summary-<sha>`: `summary.json`, `SUMMARY.md`, `comparison.json`,
  `COMPARISON.md`, `pricing-snapshot.json`, `evaluation-plan.json`,
  `batch-metadata.json`, `run-status.json`, `report.json`, `REPORT.md`, and
  per-attempt `usage.json` / `trace-stats.json` under their relative paths;
- `evals-results-<sha>`: the full diagnostic tree under `evals/results/`
  (raw logs, events, traces, workspace and verifier output).

Stage the compact set without copying raw traces or workspaces:

```bash
dotnet run --project tools/Harbor.Evals -c Release --no-build -- \
  --export-summary <batch-dir> --output evals/summary-artifacts/<batch>
```

The workflow scans the whole archive (both the staged compact set and full
results), not only `attempt.json`, before upload:

```bash
dotnet run --project tools/Harbor.Evals -c Release --no-build -- \
  --scan-secrets evals/results
```

The scanner checks for configured `*_API_KEY` values and common credential
shapes across every file and prints only the path, line and finding kind.
Findings fail the workflow before any artifact upload; secret values are never
printed.

## Manual agent-claim annotation (v0)

`agentClaim` (`success | failure | unknown`) is set by a human, never parsed
from the transcript. After a batch finishes:

1. Read `results/<batch>/<task>/attempt-N/stdout.raw.log`.
2. Edit that attempt's `verdict.json`: set `agentClaim`, and `falseSuccess`
   (`true` only on explicit success claim + proven check failure).
3. Recompute the batch summary (no re-run, writes `summary.json`, `SUMMARY.md`,
   `batch-metadata.json`):
   `dotnet run --project tools/Harbor.Evals -c Release --no-build -- --tasks evals/tasks --profile evals/profiles/local.json --summarize <batch>`.
   For an old batch without `pricing-snapshot.json`, cost stays unknown; add
   `--reprice` to re-evaluate explicitly with the current catalog.

## Live-run disclaimer

Live evals on a rotating endpoint measure Harbor together with the
provider's current routing policy. Results are diagnostic/descriptive;
single runs and small samples prove neither improvement nor non-regression.
Scripted runs check runtime on a controlled stream but do not replace
measuring the model's task-solving. Interleaved A/B (alternating versions
close in time, randomized order, no cherry-picking, model id recorded,
timeouts counted) only for behavioral changes; no automatic live
non-regression gate.

## Open (later phases / follow-ups)

- Deterministic tool repair diagnostics and experiments (Phase D).
- Windows verifiers remain unsupported by design.
- `full_cost_to_success` semantics stay open; the field remains null.
- Parallel attempts (`--workers` stays 1 by default and is recorded in metadata)
  and finer per-suite time budgets remain follow-up scope.
