# Development

How to build, test, publish, and upgrade Harbor. The architecture overview
lives in [Architecture](./ARCHITECTURE.md). The gate list lives in
[CI gates, the frozen table](./CI_GATES.md) and [CI and gates](./CI_AND_GATES.md).
Operations such as configuration, environment variables, and troubleshooting
live in [Operations](./OPERATIONS.md).

## Verification runs in CI only

Agent streams do not build, restore, or test locally. There are no local
builds in this repository's agent workflow. CI on GitHub Actions is the
verification. The commands below are the commands CI runs. A human may run
them locally. An agent must not run `dotnet build`, `dotnet test`, `go build`,
or any gate binary locally, and commits from agent streams use
`git commit --no-verify`.

## Prerequisites

- .NET 10 SDK
- Git
- Go, only for the gate tools under `tools/gates/` (CI builds them)

## Build commands CI runs

```bash
# Restore and build the solution in Release
dotnet build -c Release

# Build one project
dotnet build -c Release src/Harbor.Application

# The CLI, one-shot prompt
dotnet run --project apps/Harbor.App.Cli -c Release -- ask "Print hello world"
```

Contrib projects under `contrib/` are not part of the product build and CI
does not compile them. Build-time switches exist for the optional renderer
families and for the daemon split. CI uses the defaults. One binary is the
product shape: the in-process mode is the default IPC transport, and the
client and server assemblies are an opt-in split, not a second product.

## Test commands CI runs

Tests run as plain executables, one project at a time. Never use
`dotnet test`. No CI job runs it, so its behavior here is unverified.

```bash
# Build first. Tests below use --no-build.
dotnet build -c Release

# One test project
dotnet run --project tests/Harbor.Tools.Builtin.Tests -c Release --no-build -- --minimum-expected-tests 1

# One test class. TUnit uses --treenode-filter, not --filter. Filters go after --.
dotnet run --project tests/Harbor.Tools.Builtin.Tests -c Release --no-build -- --minimum-expected-tests 1 --treenode-filter "/*/*/ReadToolTests/*"
```

TUnit only. No xUnit, NUnit, or Microsoft.NET.Test.Sdk in test projects.
See [Testing](./TESTING.md) for patterns, helpers, E2E suites, and evals.

## Central package management

Versions live in one place. `Directory.Packages.props` at the repo root pins
every `PackageVersion`. Project files reference packages without a version.
`Directory.Build.props` holds shared build properties. `Directory.Build.targets`
holds shared targets. Evaluation order runs props, then packages, then
targets.

To add a package:

1. Add the `PackageVersion` entry to `Directory.Packages.props`.
2. Add a `PackageReference` with no version to the project file.
3. Let CI build. The dependency contract gate fails on a package nobody
   loads, so a phantom entry turns red there, not in a review comment.

To upgrade a package, change its one `PackageVersion` line and let CI run.
To remove a package, delete the `PackageReference` and leave the central
version alone. Analyzer and source-generator packages ride as private assets
from the same central file. The gated dependency contract for the frozen
contract assemblies is in [CI and gates](./CI_AND_GATES.md).

## Publish lanes

CI publishes four shapes from the same tree.

- Framework-dependent: small, needs a .NET 10 runtime.
- Self-contained: no runtime needed, larger.
- Single-file self-contained: one file, no runtime.
- Native AOT: smallest and fastest startup. This lane is a ratchet, not a
  green light. The AOT publish gate inventories the published binary's
  reflection and trim surface. A new entry in that inventory is a finding to
  review, not a test failure to silence. The `minimal` AOT profile does not
  compile. Use the full-tree profile the gate publishes.

`dotnet pack` produces the library set under `Harbor.*`. The packable set is
the library assemblies only. The CLI ships as a global tool with package id
`Harbor.App.Cli` and a `harbor` command name. After a publish, the provider
configs under `providers/` ride inside the binary. `harbor` with no arguments
lists them. The release checklist for a tag cut lives in
[Operations](./OPERATIONS.md).

## Daily and pre-release builds

Nightly artifacts come from the scheduled workflow on the default branch.
A nightly build is a snapshot of the tip, with a stability warning: it is
not a release. Tagged releases come from the release workflow on a `v*`
tag. Beta artifacts come from the beta workflow. Each lane publishes the
same four shapes above for the same platforms. To build the exact tip
yourself, use the build commands in this file.

## Upgrading an install

Check the installed version first.

```bash
harbor --version
```

Source checkouts update with `git pull` and a CI-verified build. Tagged
release archives unpack over the existing install directory. Config under
`~/.harbor/` and plugins under `~/.harbor/plugins/` survive an upgrade, so
an upgrade never edits them. Roll back by reinstalling the previous tagged
archive over the same directory. Config keys that moved between versions
are listed in [Operations](./OPERATIONS.md).

## Remote access over a private network

Harbor's daemon can listen on a private overlay network such as Tailscale
while a phone or a second machine runs the client against it. The daemon
binds the overlay address only. The client connects to the daemon's
overlay name and port. Auth on the overlay is the overlay's device trust.
Harbor adds no second credential layer on that path, and the listener must
never bind a public interface for this recipe. Run the daemon under a user
systemd service when it must survive a logout. Check the mesh with the
overlay tool's own status command from both ends before you debug Harbor.

## The build system is Fallout

The NUKE build project is retired. The build orchestrator lives in
`build/_build.fallout/` and drives the same targets CI calls. Treat that
tree as generated build logic: edit the model, not the output. The YAML
boundary stays YAML. Job skeletons, triggers, and permissions stay in
`.github/workflows/`. The generated workflow files come from the Go model
under `tools/gates/gen-workflows/workflows/`, and a gate refuses a committed
file the model does not produce. The full verdict and the per-file table
live in [CI and gates](./CI_AND_GATES.md).

## How CI checks read

Two kinds of rules exist, and they live in two languages on purpose.

- A rule over pure text, files, or shapes compiles to a Go gate under
  `tools/gates/`. The compiled binary is `tools/bin/harbor-gates-linux-x64`.
  Go gates read the tree as bytes and text. They need no SDK, so they run
  in the cheap docs lane on every pull request.
- A rule over meaning (types, inheritance, call sites, layering) is C#.
  It needs Roslyn or Cecil, so it runs in the architecture test suite or
  in a Roslyn analyzer. The compiler is the judge.

A text rule written in C# pays a full compile to read bytes. A semantic
rule written as text matching breaks on the first rename that keeps the
spelling. Pick the lane by what the rule reads, not by habit.

### Analyzer licences

A build-time analyzer is a dependency like any other, and the licence question
is asked the same way: read the licence that the pinned version ships, then
decide whether the use is inside it.

**An analyzer does not reach the product.** Every analyzer package in this
repository is referenced with `PrivateAssets=all` and
`ExcludeAssets="runtime"` (`Directory.Build.props`), so nothing it contributes
is copied into a Harbor binary or into a consumer's dependency graph: the
analyzer assemblies are consumed by the compiler, and the one analyzer package
that also carries a runtime assembly (`Excubo.Analyzers.Annotations`) has that
asset excluded. What its licence has to permit is the build, not what Harbor
ships.

**Read the licence in the nupkg, not the registry field.** The version to read
is the pinned one. `SonarAnalyzer.CSharp` declares its licence as a FILE
rather than as an SPDX expression: the nuspec says
`<license type="file">licenses\LICENSE.txt</license>`, and that file is the
licence. Some packages in the tree declare no licence in the nuspec at all, so
the registry field alone does not always answer the question. LGPL is not a
disqualifier for a build-time analyzer either: `SecurityCodeScan` was rejected
on activity and duplication, not on the licence (`docs/ANALYZERS.md`).

**The one source-available package, and its AI clause.**
`SonarAnalyzer.CSharp` 10.29.0.143774 ships the "SONAR Source-Available
License v1.0" (last updated November 13, 2024). It grants a copyright and a
patent licence "for any Non-competitive Purpose", and it defines that term as
any purpose except three:

- (a) providing a product or service with the same or substantially similar
  functionality as SonarQube;
- (b) competing with SonarQube;
- (c) employing, using or engaging artificial intelligence technology that is
  not part of the Program to ingest, interpret, analyze, train on or interact
  with the data the Program provides, or to engage with the Program in any
  manner.

How those land on Harbor:

- (a) and (b) do not bite. Harbor is an AI coding harness, not a code quality
  platform, and it offers nothing that substitutes for SonarQube.
- (c) does not reach the product. The "Program" is the analyzer's own
  contribution and the data it provides are its diagnostics; the Harbor
  runtime consumes neither. The analyzer runs inside the compiler at build
  time, the package never reaches a binary, and no Harbor code reads a
  diagnostic.
- (c) does reach the dev workflow, on the widest reading. The diagnostics are
  in this repository's build log, and an AI agent working on the repository
  reads the build log. On a literal reading, that is AI interacting with data
  the Program provided.

**The decision, and what it is not.** The package stays (`docs/ANALYZERS.md`,
the `SonarAnalyzer.CSharp` row). The reason this is not a licence clearance
is stated rather than hidden: reading (c) as a ban on AI-assisted development
that uses a Roslyn analyzer would make the licence unusable for the audience
SonarSource ships it to, so the plausible reading is the narrow one, about AI
over Sonar's own analysis data and engine. That is a reading of a licence, not
a legal opinion, and the owner may take a different one. If the owner does,
the way out is measured: the package contributes 0 findings to `src/` and
`apps/` today (476 sites, every one under `tests/`), so removing it costs the
product tree 447 preventive rules and the test tree the 116 sites that are
still worth reading, and it costs the shipped binary nothing.

**When you add an analyzer, the licence is part of the check.** Read the
`license` element of the nuspec inside the nupkg, and read the file it points
at when it is a file. LGPL-3.0 and source-available licences are not
disqualifiers for a build-time analyzer. A release that has been abandoned for
years, and a rule family this tree already has, are.

## Performance budgets: allocated bytes are strict, wall time has headroom

CI measures performance in two currencies and treats them differently.

Allocated bytes are deterministic on a GitHub runner. The same input
allocates the same bytes, so an allocation budget is a strict gate. A
regression of one byte over budget turns the lane red. This is the gate
that keeps hot paths allocation-free: pooled buffers over fresh builders,
indexed loops over LINQ, no per-line JSON parsing in streaming or rendering.

Wall time is not deterministic on a shared runner. The same work takes a
different time on every run, so a strict wall-time budget would be a coin
flip. Wall-time measurements therefore carry `VarianceHeadroom` only. The
headroom absorbs runner noise. It never excuses allocated bytes. Report a
speedup or a regression with the budget it moved, the currency it moved
in, and the run that measured it. Never quote a wall-time number without
its headroom.

## Keep the design thin

Patterns, SOLID, and GoF shapes enter this codebase only where two real
implementations exist today or a hot-path contract needs the seam. Zero new
interfaces without two real implementations. No middleware or decorator
chain over every event in the event bus. The default shape is a small
function, a frozen registry built once at composition, and one obvious
call path. Read the long form in [Quality and guards](./QUALITY_AND_GUARDS.md).

## Flight recorder: Harbor.Logging traces

`Harbor.Logging` is a thin flight recorder, not a tracing framework. It
attaches fail-isolated listeners to the existing `ActivitySource` named
`Harbor` and to the `Harbor` meter, and writes JSONL. Recording can never
crash or slow the agent: the writer is bounded, drops on overflow, and
disables itself quietly on failure.

Four coarse seams write events. No seam wraps every event on the bus.

- `turn`: one record per agent turn. Id, model, duration, stop reason,
  token totals, and error when the turn failed.
- `llm`: one record per provider call. Provider, model, cache and output
  tokens, cost when known, time to first token, retries, HTTP status, and
  error.
- `tool`: one record per tool execution. Tool name, duration, outcome, and
  error code when the call failed.
- `permission`: one record per permission decision. The decision (allow,
  ask, or deny) and the exact rule or policy name that fired.

`HARBOR_DEBUG=1` opts into bounded, redacted debug records from the
`Harbor.Debug` activity source: `startup` phase totals and memory,
`ipc` request/response/error/overflow/reconnect events, `provider` HTTP
status/TTFT/cache/retry/error classification, redacted tool call detail
with exit code, `lsp` notify/wait/timeout/diagnostic counts, `compaction`
trigger/estimate/actual/savings/retry, per-turn `memory` snapshots and a
`system` spot snapshot. The `startup`, `memory` and `system` records carry
a bounded, fail-safe process/OS metrics snapshot: managed heap, RSS and
peak RSS, Linux `/proc/self/io` read/write bytes and syscall counts, major
page faults and context switches, GC allocated/pause/collection counts,
and cgroup v2 current/peak/swap plus `memory.stat` (`anon`, `file`,
`kernel`, `slab`, `slab_reclaimable`). Windows/macOS fall back to
`System.Diagnostics.Process` and GC counters. Normal runs pay only a
cached enabled check, emit none of these and never read `/proc` or cgroup
files.

`harbor trace stats` reports peak and current memory, peak RSS, I/O bytes,
GC allocated/pause/collection counts and cgroup memory when the trace
contains those fields. A trace written by an older build keeps the older
`Peak memory` rows and prints `n/a` for the new sections.

Traces land at `~/.harbor/traces/<session-id>.jsonl`. `HARBOR_HOME` moves
the root, as it does for config. Read the tail, errors, or summary stats
of the latest or a named session:

```bash
harbor trace tail
harbor trace stats
```

`harbor doctor` reports daemon PID/uptime/endpoint/version agreement and
RSS/threads, `HARBOR_HOME` and trace-directory writability, provider key
presence as yes/no only, loaded provider JSON count, config parse
validity, and optional `systemd --user` unit status.

Paste about five trace lines into a bug report. That is enough to locate
the failing turn, call, tool, or decision without a debugger. Values are
redacted and truncated before they reach disk. OpenTelemetry export is a
small follow-up, not a rewrite: the same source and meter names can back
an exporter later, and the exporter stays out of the core AOT binary. The
usage notes and the schema live with the assembly in
`src/Harbor.Logging/README.md`.

For repeatable load and memory checks, run the deterministic stress
harness in `tests/Harbor.LoadTests/StressHarness.cs` (streaming bursts,
frame tick rendering, event-bus bursts, IPC reconnect dialing and JSONL
storage appends/reads). It writes one JSONL metric record per scenario with
duration, allocated bytes and the same process/OS snapshot where available:

```bash
tools/stress-harness.sh all 32
HARBOR_STRESS_JSONL=/tmp/harbor-stress.jsonl tools/stress-harness.sh all 32
```

The harness is intentionally outside the benchmark gates: it has no
wall-clock ceiling and only fails on a scenario correctness error. See
[BENCHMARKS.md](./BENCHMARKS.md) for its methodology and follow-ups.

## Workflow: contribute a plugin

A plugin is a single `.cs` file with a public class that implements a
plugin interface from the shared contracts. Drop it in
`~/.harbor/plugins/` for a user-global plugin or `<project>/.harbor/plugins/`
for a project-local one, then restart Harbor. The CLI never compiles
plugins itself. An out-of-process host compiles and serves them. The full
guide, the contract, and five worked examples live in
[Plugins](./PLUGINS.md). The closed TUI view seam is not a plugin surface:
for a panel, implement the panel plugin interface instead. See
[Plugins](./PLUGINS.md) for the reason and the shape.

## Documentation changes

Markdown is LF, UTF-8 without a BOM, with exactly one trailing newline and
ATX headings. Internal links must resolve. The docs workflow checks links,
anchors, and markdown shape on every pull request, and the count floors in
that workflow are set at the measured tree. A pull request that removes
documents lowers the floors in the same diff, in every mirror: the workflow,
the gate runner table, the benchmark set, and the gate table. The top-level
doc count in `AGENTS.md` must match the tracked files directly under
`docs/`. The nav file `docs/toc.yml` must list every top-level doc.
Generated files (`llms.txt`, `llms-full.txt`, `docs/SEAM_GRAPH.md`) are
regenerated by their generators. Never edit them by hand.

## Release engineering notes

The packaging strategy is one tree, four publish shapes, three artifact
lanes (nightly, beta, tagged). Versioning follows SemVer on the `v*` tag.
The update story is manual: unpack the new archive over the old install.
No auto-updater ships in the CLI, because a self-updating binary that
executes code it downloaded is a larger trust decision than this project
has taken. Platform notes: Windows users unpack with `Expand-Archive`,
Linux and macOS with `tar`, and every lane publishes a checksum next to
the archive. The owner checklist for cutting a tag lives in
[Operations](./OPERATIONS.md).
