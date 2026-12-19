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

Traces land at `~/.harbor/traces/<session-id>.jsonl`. `HARBOR_HOME` moves
the root, as it does for config. Read the tail of the latest or a named
session with the trace command:

```bash
harbor trace tail
```

Paste about five trace lines into a bug report. That is enough to locate
the failing turn, call, tool, or decision without a debugger. Values are
redacted and truncated before they reach disk. OpenTelemetry export is a
small follow-up, not a rewrite: the same source and meter names can back
an exporter later, and the exporter stays out of the core AOT binary. The
usage notes and the schema live with the assembly in
`src/Harbor.Logging/README.md`.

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
