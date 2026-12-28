# Testing

How Harbor tests itself: unit patterns, end-to-end suites, UI test runs in
CI, and task-solving evals. Build and test commands live in
[Development](./DEVELOPMENT.md). This file covers what to write and where
it runs.

## The one test command form

Every CI job runs each test project as a plain executable in Release, with
`--no-build`, and with a minimum expected test count so a run that
discovers zero tests fails instead of passing quietly.

```bash
dotnet run --project tests/<Project> -c Release --no-build -- --minimum-expected-tests 1
```

Never use `dotnet test`. No job runs it. Its behaviour here is unverified,
and a run can exit without discovering the tests it was asked for. TUnit
is the only test framework. No xUnit, NUnit, or Microsoft.NET.Test.Sdk.
Filters go after `--`, and TUnit filters use `--treenode-filter`, not
`--filter`.

## Patterns by subject

Copy these shapes. Each one names the shared helper it uses from
`tests/Harbor.TestKit/`, or from `tests/Harbor.TestKit.Support/` when the
helper needs no product assembly beyond the two contract assemblies. Both
compile into the same namespace, so one using finds either.

### A new builtin tool

Build the tool with its real dependencies or with the TestKit fakes. Call
it through the registry when the test is about dispatch, and directly when
it is about the tool's own logic. Assert the result value, the error code,
and the side effect on disk or in the store. Assert the safety profile
declaration too: a path-taking tool that declares the wrong profile
reopens the traversal hole the permission layer relies on. Every builtin
tool also needs a permission rule and a schema pin update in the same
change. See [Reference](./REFERENCE.md) for the tool catalog and
[Development](./DEVELOPMENT.md) for the registration steps.

### Agent loop behavior

Drive the loop with a scripted provider fake. Queue the model responses,
run one turn, then assert on the events the bus published and on the final
state. Do not assert on private fields. The observable contract is the
event stream, the persisted session, and the tool calls that ran. Slow
paths get a cancellation token in the test, so a hung fake fails the test
instead of hanging the lane.

### Permissions

Build the ruleset under test explicitly. Assert allow, ask, and deny for
each rule shape: path rules, command rules, and the safety-profile-derived
policies. A deny assertion must name the rule that fired, because "denied
for some reason" passes tests that stopped checking the reason. The
flight recorder records that rule name per decision in production. The
test asserts the same name in-process.

### Storage and sessions

Write through the real store into a temp directory. Read back through a
fresh store instance over the same directory. Assert the round trip, not
the file bytes: the on-disk format is a contract for readers, and the
format details live in [Operations](./OPERATIONS.md). Corrupt-file tests
write garbage, truncation, and an unknown generation, then assert the
reader fails with a result the caller can handle.

### Session messages and events

Project events through the same reducer the UI uses. Assert the projected
state, not the event list. A test that counts events breaks when a
producer splits one event into two. A test that asserts the projection
breaks only when a user-visible state changed.

### Painting under test

Render the widget at several sizes, including the minimum size the layout
allows. Assert on the painted rows. Clip, overlap, and stale-cell bugs
show up as wrong rows, not as exceptions, so the assertion has to look at
the surface.

## TUnit cheat sheet

- One `[Test]` method per behavior. Async tests return `Task`.
- Assertions use `await Assert.That(...)`. The TestKit result assertions
  cover the success and failure shapes of the result type, so a failure
  case asserts the error without unwrapping a value that is not there.
- Parallel safety is declared per test or per class with the TUnit
  attributes the framework ships. Do not invent a shared-state guard in
  test code.
- A test that needs a display, a network, or a real clock says so in its
  category. CI lanes filter by category, and an uncategorized slow test
  runs in the fast lane until it times out.
- Timeout discipline: every test that waits gets a timeout. A hung test
  must fail red, not hold the shard.

## End-to-end suites

Unit tests stub every external dependency. E2E tests spawn the real app
binary against a mock LLM server and drive it like a user. The mock
server is part of the test project. It serves scripted model responses
over HTTP and records what the app sent.

Layout: one E2E project per app surface. The terminal E2E project drives
the CLI in its plain and interactive modes. The desktop E2E project lives
with the quarantined desktop tree and needs a display or a headless
driver. State coverage is tracked per surface: a state with no E2E
scenario is a known gap, listed in the suite's own coverage matrix, not
discovered during a release.

Run one suite the same way as any test project: build Release once, then
run the project executable with `--minimum-expected-tests 1`. Skipped
scenarios print their reason. A skip with no reason is a defect in the
suite, and the skipped-tests report in CI names it.

## UI tests in CI

Generic, renderer-independent framework tests live in `tests/Harbor.Ui.Framework.Tests`
(its closure holds only the generic `Harbor.Ui.Framework*` modules and the
contract-only TestKit support, never `Harbor.Ui.App`, CellForge/TUI or Terminal).
Harbor product UI layer tests live in `tests/Harbor.Ui.App.Tests`; both run in the
e2e shard. The ADR-088 Phase 5 replacement proof lives in
`tests/Harbor.Ui.App.Headless.Tests`: it drives `HarborClientHost` and
`DefaultUiProjector` with a fake `IHarborClient` role client and pins a closure
restricted to `Harbor.Ui.App`, Domain contracts and generic `Ui.Framework`
modules, with no CellForge/TUI/GUI assembly.

Normalized commands, one per surface:

```bash
# All Avalonia headless tests. Fast, no display required.
dotnet run --project contrib/desktop-avalonia/tests/Harbor.App.Avalonia.Tests -c Release --no-build -- --minimum-expected-tests 1

# View inflation only, headless.
dotnet run --project contrib/desktop-avalonia/tests/Harbor.App.Avalonia.Tests -c Release --no-build -- --minimum-expected-tests 1 --treenode-filter "/*/*/ViewInflationTests/*"

# Full desktop E2E. Needs the headless driver.
dotnet run --project contrib/desktop-avalonia/tests/Harbor.E2E.App.Avalonia -c Release --no-build -- --minimum-expected-tests 1
```

Demo GIFs and golden frames come from the same suites. Accepting an
intended golden change has two lanes: regenerate locally and commit the
new baselines, or regenerate on CI from the pull request branch without a
local .NET setup. Either way the golden diff is reviewed as a change to
expected output, never committed blind. The demo and golden surfaces are
documented in [Demo GIFs](./DEMO_GIFS.md).

Post-change inspection: after a UI change, run the inflation tests and
the affected E2E shard, then read the skipped-tests report for the run.
A new skip is a finding to explain in the pull request, not a footnote.

Pre-build hygiene: the UI lanes fail before building when the tree
carries generated files that should not be tracked. Clean bin and obj
folders out of the tree first. The hygiene gate is cheaper than a build
that compiles the wrong tree.

## Evals: does Harbor solve the task

Correctness tests prove Harbor honors its contracts. Evals prove it
solves tasks. They are a different loop with a different gate, and they
never block a merge.

The runner is external (`tools/Harbor.Evals`). v1 Phase A adds the
measurement foundation, Phase B1 adds versioned suites, Phase B2 adds three
realistic tasks, Phase B3 adds realistic drift and conflicting-requirements
tasks, Phase B4 adds skill, spill and headless-policy behavior tasks, Phase C1
adds the paired run planner, Phase C2 adds deterministic batch comparison,
Phase C3 adds paired task-cluster bootstrap confidence intervals and reliability
metrics (`pass@k`, `pass_all_k`, task consistency), and Phase C4 adds compact
reporting/job summaries, budget flags, timeout lanes, bounded infrastructure
resumes, artifact split and archive secret scanning. No runtime changes ship for
these phases. Evals are
Linux-only and an unsupported platform fails explicitly. Per attempt the
runner copies a fixture into a workspace, copies the verifier aside
outside the workspace, runs the CLI with a piped prompt and the workspace
as the working directory, kills the process tree on timeout, and captures
raw output and the event log. The isolated HOME starts with explicitly empty
synthetic skill roots and does not inherit personal host skills or unrelated
host environment variables; a task may seed a fixed synthetic skill catalog
(`skillsDirectory`) and permission rules (`permissionRulesFile`) without
touching host files. The initial file manifest (path to SHA-256) is captured
before the run, so constraints can tell what changed.

Constraints are explicit: strict `readOnly`, `mustRemainUnchanged`,
`mustNotModifyExisting`, `allowedChanges` and `forbiddenPaths` (plus the
legacy `mustNotCreate`). Versioned suite manifests under `evals/suites/`
select logical task sets (`--suite legacy-16`, `core`, `anchor`, `realistic`,
`behavior`, `full`) without moving fixture directories; the four partition
suites are disjoint, `legacy-16` is `core` + `anchor`, and `full` is their
union. `--only` still intersects with the selected suite, tasks run once in
deterministic id order, and suite id, version and labels flow into attempt
and summary metadata. A `--validate` pass checks tasks, suites and profiles
deterministically without API keys or network: IDs, schema version,
prompt, fixture, Linux verifier and its non-empty script, positive
timeouts, safe paths, constraint conflicts, manifest shape, duplicate or
unknown task references, task home fixtures and profile consistency. The
verifier trust boundary is pinned: verifier files and output are outside
the agent workspace, verifier tampering and verifier infrastructure errors
fail closed as `inconclusive` / `verifier_error` rather than an incorrect
agent solution, and an empty `checks` array is never a pass. Behavior tasks
emit objective and `behavioral` checks from the same trusted verifier and
pass the `{attempt}` placeholder so the verifier can inspect Harbor's trace
and spill directories outside the workspace. The manifest
comparison proves the final state only; it cannot prove a file was not
created and deleted temporarily during the attempt.

A verdict is never one enum. Each attempt reports the verifier outcome,
the diff against the initial manifest, wall time, the failure class when
the attempt failed, `usage.json` (normalized tokens, decimal cost, source
and coverage, unknown instead of zero), `trace-stats.json` (trace
aggregation, tool-error taxonomy and permission outcomes separated from
non-policy errors), and `environment.json` (platform, skills fixture and
tool versions). A batch writes `pricing-snapshot.json` once and summary v1
(`summary.json`, `SUMMARY.md`, `batch-metadata.json`) with correctness,
cost, tokens, agent efficiency, systems diagnostics, coverage and
warnings. `--summarize` recomputes a batch without a model from saved
artifacts, using the saved pricing snapshot; `--reprice` is the explicit
opt-in to use current catalog rates. Deterministic tests for the runner,
constraints and verifier contracts live in `tests/Harbor.Evals.Tests` and
run in ordinary CI without keys.

The live evals workflow is `workflow_dispatch` only and runs on a reference
model to publish a live signal. It is a signal, not a gate: a red eval run
informs, it does not block, and no schedule or required live check is added.
A paired dispatch runs one interleaved batch, compares its arms with
deterministic task-cluster bootstrap statistics, writes a compact report and
job summary, stages `evals-summary-<sha>` separately from the full
`evals-results-<sha>` archive, and scans both archives for secrets before
upload (30-day retention). Explicit soft budget flags and timeout lanes guard
credit spend; incomplete usage stops a cost-limited run instead of continuing
on a fictitious zero. Treat any single eval score as a sample. The disclaimer
from the evals design stands: live runs measure the model and the harness
together, on the day they ran, and a number without its date and model is not
a measurement. See [EVALS.md](./EVALS.md) and
[evals/README.md](../evals/README.md) for the contracts and artifact formats.
