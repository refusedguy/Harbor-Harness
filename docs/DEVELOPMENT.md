# Development

How to build, test, publish, and upgrade Harbor. The architecture overview
lives in [Architecture](./ARCHITECTURE.md). The gate list lives in
[CI gates, the frozen table](./CI_GATES.md) and [CI and gates](./CI_AND_GATES.md).
Operations such as configuration, environment variables, and troubleshooting
live in [Operations](./OPERATIONS.md).

## Verification runs in CI only

Agent streams do not build, restore, or test locally with the .NET SDK. There
are no local .NET builds in this repository's agent workflow. CI on GitHub
Actions is the verification. The commands below are the commands CI runs. A
human may run them locally. An agent must not run `dotnet build`,
`dotnet restore`, `dotnet test`, `dotnet run`, or `dotnet publish` locally, and
commits from agent streams use `git commit --no-verify`. Tree and docs gates
(`tools/bin/harbor-gates-linux-x64 ...`), Go tooling under `tools/`, and Python
helpers need no .NET SDK and can run locally; see
[Agent tools](./AGENT_TOOLS.md).

## Prerequisites

- .NET 11 SDK
- Git
- Go, only for the gate tools under `tools/gates/` (CI builds them)

## Build commands CI runs

```bash
# Restore and build the solution in Release
./build.sh Compile

# Build one project
dotnet build -c Release src/Harbor.Application

# The CLI, one-shot prompt
dotnet run --project apps/Harbor.App.Cli -c Release -- ask "Print hello world"
```

`./build.sh list --format json`, `./build.sh doctor --format json`, and
`./build.sh what --path <path>` report the targets, environment checks, and
affected projects. `build/build.ps1` is the Windows entry point.

Contrib projects under `contrib/` are not part of the product build and CI
does not compile them. Build-time switches exist for the optional renderer
families and for the daemon split. CI uses the defaults. One binary is the
product shape: the in-process mode is the default IPC transport, and the
client and server assemblies are an opt-in split, not a second product.

## Test commands CI runs

Tests run as plain executables, one project at a time. Never use
`dotnet test`. No CI job runs it, so its behavior here is unverified.

```bash
# Run the test target (compiles first through its Compile dependency)
./build.sh Test

# One test project after ./build.sh Compile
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

- Framework-dependent: small, needs a .NET 11 runtime.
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

## Dev diagnostics and profiling

The regular CI, beta and release pipelines stay lean. `HarborReleaseSymbols=true`
strips release artifacts, and full .NET diagnostics are opt-in with
`-p:HarborDevDiagnostics=true`. Only profiling and deep-debug builds set that
flag, so the common pipeline does not carry PDBs or EventPipe support.

Build the two diagnostic shapes only when needed:

- CoreCLR JIT build for full managed diagnostics: `dotnet publish
  apps/Harbor.App.Cli -c Release -r linux-x64 --self-contained true
  -p:HarborDevDiagnostics=true -o publish/dev-diagnostics`. This keeps
  portable PDBs and enables `dotnet-counters monitor -p <pid>`,
  `dotnet-trace collect -p <pid> --profile cpu-sampling -o harbor.nettrace`,
  `dotnet-dump collect -p <pid> -o harbor.dmp`, `dotnet-gcdump collect -p
  <pid> -o harbor.gcdump`, and `dotnet-dump analyze harbor.dmp`. Managed
  heap analysis works here because the runtime is CoreCLR.
- NativeAOT dev publish: add `-p:HarborDevDiagnostics=true` to the normal
  AOT command, for example `dotnet publish apps/Harbor.App.Cli -c Release
  -r linux-x64 --self-contained true -p:HarborWithAot=true
  -p:HarborDevDiagnostics=true -o publish/aot-dev`. That enables
  EventPipe/EventSource, Metrics, debugger support and HTTP activity
  propagation on top of the existing dev AOT stack traces and symbols.
  `dotnet-trace`, `dotnet-counters` and `dotnet-monitor` work through
  EventPipe; `gdb` and `perf` use the generated native symbols. NativeAOT
  does not support managed heap analysis, so use the CoreCLR build for
  `dotnet-gcdump` and `dotnet-dump` heap inspection.

Release builds with `-p:HarborReleaseSymbols=true` ignore the dev
diagnostics opt-in, strip the binary and PDBs, and turn the diagnostic
features off.

For steady-state interactive TUI resource numbers, run
[`tools/ui-perf/ui_perf.py`](../tools/ui-perf/ui_perf.py) against the installed
binary or a dev-diagnostics/release artifact. It opens the CellForge TUI in a
real PTY with a throwaway home, focuses the welcome screen and reports CPU,
RSS/HWM, PTY bytes, synchronized-frame markers and Kitty APC/delete rates. It
is report-only and complements `tools/measure-tui-ttff.sh` (first-frame
latency), `tools/acceptance/measure-memory.sh` (daemon/attach memory),
`tools/acceptance/dump-heap.sh` (CoreCLR heap), `tools/startup-budget.sh`, and
the in-process `Harbor.Tui.PerfTests` suite described in
[docs/BENCHMARKS.md](./BENCHMARKS.md) §4.6.

## Memory tuning and AOT size

`dist/systemd/harbor.service` sets two GC variables for `harbor serve`:

- `DOTNET_GCConserveMemory=9` bounds managed heap growth after long sessions.
- `DOTNET_GCRetainVM=0` keeps freed GC virtual memory released. The same
  setting is baked into every publish shape through
  `<RetainVMGarbageCollection>false</RetainVMGarbageCollection>` in
  `apps/Harbor.App.Cli/Harbor.App.Cli.csproj`.

The service environment applies to the daemon only. An attach client does not
inherit it, so export `DOTNET_GCConserveMemory=9` in the shell before
`harbor attach` to get the attach peak reduction.

Measured on the v0.7.1 NativeAOT Linux binary with the tiny and long5000
fixtures (two runs, MiB):

| Setting | Attach long5000 HWM | Attach long5000 anon | Daemon after long5000 RSS | Daemon after long5000 anon |
|---|---:|---:|---:|---:|
| baseline | 108.0 to 109.8 | 72.8 to 72.9 | 87.2 | 52.4 to 52.5 |
| `DOTNET_GCConserveMemory=5` | 107.2 to 107.9 | 71.3 to 73.2 | 87.0 to 87.2 | 52.4 to 52.5 |
| `DOTNET_GCConserveMemory=7` | 95.0 to 95.6 | 51.9 to 53.1 | 86.9 to 87.0 | 52.2 to 52.4 |
| `DOTNET_GCConserveMemory=8` | 91.2 to 91.5 | 46.3 to 47.4 | 87.2 | 52.3 |
| `DOTNET_GCConserveMemory=9` | 89.8 to 90.7 | 52.7 to 53.5 | 79.5 to 79.6 | 44.8 to 44.9 |
| `DOTNET_GCRetainVM=0` | 108.3 to 109.7 | 65.9 to 73.3 | 87.0 to 87.4 | 52.3 to 52.5 |
| `DOTNET_GCConserveMemory=9` + `DOTNET_GCRetainVM=0` | 89.9 to 91.2 | 45.0 to 48.9 | 79.7 | 44.8 to 44.9 |

Value 9 is the only setting that also lowers the daemon's steady RSS after a
long session (87.2 to 79.6 MiB RSS, 52.4 to 44.9 MiB anon). Values 7 and 8
lower the attach peak but leave the daemon steady RSS unchanged. Cold daemon
memory is unchanged by all of these settings. `DOTNET_GCRetainVM=0` alone shows
no measurable RSS or HWM change.

### AOT optimization and map

`Directory.Build.targets` and `apps/Harbor.App.Cli/Harbor.App.Cli.csproj`
used to set `IlcOptimizationPreference=Size`. ILC ignores that property name
and the response file recorded only `-O`. Both files now set
`OptimizationPreference=Size`, which the ILC targets map to `--Os`.
The dev-diagnostics response file before the change already carried
`--dehydrate`, `--map`, `Http3Support=false`, `MetadataUpdaterSupport=false`,
`System.Linq.Enumerable.IsSizeOptimized=true` and `IlcTrimMetadata=true`.
After the change it adds `--Os` next to the existing `-O` and adds
`--runtimeknob:System.GC.RetainVM=false` from `RetainVMGarbageCollection=false`.
The target keeps `-O` for optimization and adds `--Os` to select the size
preference.

The ILC map from the dev-diagnostics publish before the change (dev
`372443fa`, diagnostics build with symbols and EventSource enabled) totals:

| Node kind | Before bytes | Before count | After bytes | After count |
|---|---:|---:|---:|---:|
| `MethodCode` | 14,004,321 | 75,314 | 13,668,515 | 75,686 |
| `ConstructedEEType` | 5,973,236 | 52,462 | 5,964,456 | 52,399 |
| `DehydratedData` | 4,823,670 | 1 | 4,832,337 | 1 |
| `GCInfo` | 2,150,639 | 75,314 | 2,106,731 | 75,686 |
| `ArrayOfFrozenObjects` | 1,686,344 | 1 | 1,686,352 | 1 |
| `Metadata` | 1,554,920 | 1 | 1,555,498 | 1 |
| `TypeGenericDictionary` | 686,440 | 18,584 | 686,440 | 18,584 |
| `MethodGenericDictionary` | 472,680 | 22,142 | 472,648 | 22,140 |
| `WritableData` | 402,568 | 50,321 | 401,992 | 50,249 |
| `InterfaceDispatchCellSection` | 288,816 | 1 | 305,328 | 1 |
| `ResourceData` | 19,800 | 1 | 19,800 | 1 |

There is no single fat method or type to trim: the largest `MethodCode` entry
is 14,995 bytes and the largest `ConstructedEEType` is 744 bytes. Both
`Harbor.App.Cli` and `Harbor.PolicyConfig` embed the 13 provider configs
(13,775 bytes of JSON each), but the whole ILC `ResourceData` node is 19,800
bytes, so the duplicate embed is not a meaningful size target.

The dev-diagnostics AOT binary shrank from 104,336,664 to 103,765,880 bytes
(-570,784 bytes, -0.55%). `__managedcode` dropped from 14,630,199 to
13,885,027 bytes (-745,172). `.text` grew 1,340,402 to 1,341,042 bytes,
`.rodata` grew 9,309,467 to 9,317,979 bytes, and `.hydrated` grew 9,304,384 to
9,311,800 bytes. That binary keeps symbols and EventSource for diagnostics;
the stripped release binary was not built locally.

### Heap and warmup dissection

`dotnet-gcdump` on the CoreCLR dev-diagnostics publish, with the 1.6 MB
provider cache present under `~/.harbor/cache/providers` and the tiny and
long5000 fixtures:

| Point | GC heap bytes | Objects |
|---|---:|---:|
| cold serve | 1,270,070 | 17,087 |
| after first tiny attach | 2,183,035 | 20,651 |
| after tiny and long5000 attach | 15,165,332 | 75,021 |

`dotnet-gcdump report` prints the first object size for each type and size
bucket with the count of that bucket. The top 15 rows for cold serve are:

| Object bytes | Count | Type |
|---:|---:|---|
| 49,200 | 1 | `System.Int32[]` (>10K) |
| 16,408 | 2 | `System.Byte[]` (>10K) |
| 16,408 | 1 | `System.Char[]` (>10K) |
| 16,344 | 1 | `System.Object[]` (>10K) |
| 9,256 | 2 | `OptimizedInboxTextEncoder` (>1K) |
| 8,024 | 1 | `Harbor.Abstractions.Events.AgentEvent[]` (>1K) |
| 8,024 | 1 | `Harbor.Ipc.Protocol.EventEnvelope[]` (>1K) |
| 6,216 | 1 | `Entry<VirtualResolutionData,System.IntPtr>[]` (>1K) |
| 4,752 | 1 | `Entry<System.String,System.String>[]` (>1K) |
| 4,120 | 17 | `System.Byte[]` (>1K) |
| 4,024 | 1 | `LogEntry[]` (>1K) |
| 3,096 | 1 | `Entry<ToolName,ToolName,ITool>[]` (>1K) |
| 2,848 | 1 | `VolatileNode<System.Type,IMemoryPackFormatter>[]` (>1K) |
| 2,424 | 1 | `System.String[]` (>1K) |
| 2,072 | 3 | `System.Char[]` (>1K) |

The top 15 rows after the first tiny attach are:

| Object bytes | Count | Type |
|---:|---:|---|
| 524,312 | 1 | `System.Byte[]` (>100K) |
| 98,352 | 1 | `System.Int32[]` (>10K) |
| 22,088 | 1 | `Entry<System.Int32,EventSource+EventMetadata>[]` (>10K) |
| 16,408 | 2 | `System.Byte[]` (>10K) |
| 16,344 | 2 | `System.Object[]` (>10K) |
| 12,360 | 1 | `Entry<VirtualResolutionData,System.IntPtr>[]` (>10K) |
| 9,256 | 2 | `OptimizedInboxTextEncoder` (>1K) |
| 8,184 | 1 | `System.Object[]` (>1K) |
| 8,024 | 1 | `Harbor.Abstractions.Events.AgentEvent[]` (>1K) |
| 8,024 | 1 | `Harbor.Ipc.Protocol.EventEnvelope[]` (>1K) |
| 4,752 | 1 | `Entry<System.String,System.String>[]` (>1K) |
| 4,752 | 1 | `Entry<System.Type,System.Object>[]` (>1K) |
| 4,120 | 19 | `System.Byte[]` (>1K) |
| 4,024 | 1 | `LogEntry[]` (>1K) |
| 3,096 | 1 | `Entry<ToolName,ToolName,ITool>[]` (>1K) |

The top 15 rows after tiny and long5000 are:

| Object bytes | Count | Type |
|---:|---:|---|
| 524,312 | 1 | `System.Byte[]` (>100K) |
| 49,200 | 1 | `System.Int32[]` (>10K) |
| 40,024 | 1 | `Harbor.Abstractions.Models.AgentMessage[]` (>10K) |
| 22,088 | 1 | `Entry<System.Int32,EventSource+EventMetadata>[]` (>10K) |
| 16,408 | 4 | `System.Byte[]` (>10K) |
| 16,408 | 1 | `System.Char[]` (>10K) |
| 16,344 | 2 | `System.Object[]` (>10K) |
| 12,360 | 1 | `Entry<VirtualResolutionData,System.IntPtr>[]` (>10K) |
| 9,256 | 2 | `OptimizedInboxTextEncoder` (>1K) |
| 8,024 | 1 | `Harbor.Abstractions.Events.AgentEvent[]` (>1K) |
| 8,024 | 1 | `Harbor.Ipc.Protocol.EventEnvelope[]` (>1K) |
| 4,752 | 1 | `Entry<System.String,System.String>[]` (>1K) |
| 4,752 | 1 | `Entry<System.Type,System.Object>[]` (>1K) |
| 4,120 | 23 | `System.Byte[]` (>1K) |
| 4,024 | 1 | `LogEntry[]` (>1K) |

The first attach grows the GC heap by 1.08 MB and 5,674 objects. The new
retained rows are one 524,312 byte array (the 512 KiB `ChunkedLineReader`
block returned to `ArrayPool<byte>.Shared` after reading the session), one
22,088 byte EventSource metadata table, the MessagePack compiled resolver
arrays (`IReadInt64[]` and `IReadUInt64[]`, 2,072 bytes each),
`RuntimeMethodInfo[]` at 2,064 bytes, and smaller JSON, logging and DI caches.
The EventSource table exists only because the diagnostics build turns
`EventSourceSupport` on. The earlier +11 MiB warmup observation is process
working set (lazy libraries, shared pages and native runtime), not retained GC
heap.

The 1.6 MB provider cache files never appear in these heaps. Cold serve and
both attach points hold 10 `ProviderConfig` objects and no `ModelInfo` records.
`DynamicModelCatalog` is constructed at startup but reads and parses a cache
file only inside `GetModelsAsync`, and `ProviderRegistry` holds the result for
five minutes only after an explicit model-list request. The catalog stays
on demand; tests in `DynamicModelCatalogCacheTests` pin the hardcoded-model
bypass and the per-call cache read.

long5000 is session data, not warmup or catalog state: 5,005 strings over 1 KB,
5,010 `SessionLogEntry`, 5,011 immutable list nodes per graph, 2,505 user and
assistant messages each, 2,505 `Usage` records, 2,505 `ContentPart` lists and
the 40,024 byte `AgentMessage[]` root. These are the session graph retained by
`JsonlSessionStore`.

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

Source checkouts update with `git pull` and a CI-verified build. Installed
releases update in place with `install.sh --update` (or `install.ps1
-Update`) or automatically from Ctrl+P → About; both reuse the same
verify/stage/backup/swap/rollback path and restart `harbor.service` when
active. Config under `~/.harbor/` and plugins under `~/.harbor/plugins/`
survive an upgrade, so an upgrade never edits them. Roll back by reinstalling
the previous tagged archive over the same directory (or rely on the
automatic rollback when a start or smoke check fails). Config keys that
moved between versions are listed in [Operations](./OPERATIONS.md).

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

The NUKE build project is retired history. The build orchestrator lives in
`build/_build.fallout/` and drives the same targets CI calls. Use
`./build.sh Compile`, `./build.sh Test`, and the other targets listed by
`./build.sh list`. Treat that tree as build logic: edit the model, not the
output. The YAML boundary stays YAML. Job skeletons, triggers, and
permissions stay in `.github/workflows/`. The generated workflow files come
from the Go model under `tools/gates/gen-workflows/workflows/`, and a gate
refuses a committed file the model does not produce. The full verdict and
the per-file table live in [CI and gates](./CI_AND_GATES.md).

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
trigger/estimate/actual/savings/retry, and per-turn `memory` snapshots.
Normal runs pay only a cached enabled check and emit none of these.

Traces land at `~/.harbor/traces/<session-id>.jsonl`. `HARBOR_HOME` moves
the root, as it does for config. Read the tail, errors, or summary stats
of the latest or a named session:

```bash
harbor trace tail
harbor trace stats
```

`harbor trace stats` prints the first request's context breakdown when the
trace carries context metrics. The same fields are on each `turn` and `llm`
record: character/byte lengths (`system_prompt_chars`, `tool_definition_bytes`),
local estimates (`*_tokens_estimated`), provider-reported
`provider_input_tokens_actual`, and the budget fields `context_window`,
`reserved_output_tokens` and `estimated_remaining_budget`. The local budget is
`context_window - reserved_output_tokens - (system_prompt_tokens_estimated +
tool_definition_tokens_estimated + message_history_tokens_estimated)`; skill
catalog and project context estimates are subsets of the system prompt, not
additions. Evals copies the first request's breakdown into
`trace-stats.json` under `context.first_request`. Prompt contents stay out of
the metrics.

Compaction uses the same fixed overhead. The tracker charges
`system_prompt_tokens_estimated + tool_definition_tokens_estimated` against the
window, reserves the model output slice, and keeps a bounded safety reserve
before it gives the remaining budget to message history. Small windows adapt
the safety reserve instead of silently disabling compaction when the historical
16k floor is larger than the window. If the fixed overhead alone fills the
window, compaction is skipped because folding history cannot free overhead; a
compaction that still leaves the view over budget switches the run to strict
truncation instead of retrying forever.

### Deferred tools and bounded skills

Lazy tool exposure is on by default. Baseline workspace tools (`read`, `write`,
`edit`, `patch`, `bash`, `glob`, `grep`, `ls`, `skill`, `spill_read`) and the
core interaction tools (`ask_user_question`, `goal`) stay in the
API tool table with short prompt snippets. Specialized and MCP tools are ranked
deterministically and capped at eight promoted tools by default; the rest are
listed in a compact `## Deferred Tools` catalog capped at 24 lines. Selection
depends only on the resolved tool set and settings, so every turn of a session
builds the same tool table and byte-identical prompt prefix. Deferred tools are
not callable in that session; load one by name before starting the session or
widen the cap. The knobs are `HARBOR_LAZY_TOOLS=0` (full static table),
`HARBOR_LAZY_TOOL_TOP_N=<n>` (specialized promotion cap), and
`HARBOR_LAZY_LOAD_TOOLS=name1,name2` (always promote listed names).

The skill catalog stays metadata-only, skill bodies remain lazy, and the
catalog is bounded by context window (12 entries up to 8k, 16 up to 16k, 24 up
to 32k, 32 above that). Omitted skills are counted in a short note; entries are
ordered by name and descriptions are capped. Context metrics emit
`session.context.fixed_overhead`, `session.context.remaining_budget`,
`session.context.compaction` (tagged `context.trigger`) and
`session.context.size` (tagged `context.phase`) through the existing
`IMetrics` meter. Local estimates never overwrite provider-reported
`provider_input_tokens_actual`.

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
Updates go through `dist/install.sh --update` and `dist/install.ps1 -Update`:
the scripts download into a temp directory, verify `SHA256SUMS.txt`, stop
the active `harbor.service` user unit when present, swap the install
directory atomically with a backup and rollback on failure, preserve
`~/.harbor`, and restart the service. The installed copy of that script
lives next to the binary (`install.sh` or `install.ps1`). The CLI checks the
latest GitHub Release in the background on startup; Ctrl+P → About and the
sidebar/rail `↑` indicator report the state and can run the same install
script automatically when the install is writable. `HARBOR_UPDATE_DISABLED=1`
and `HARBOR_UPDATE_AUTO_APPLY=0` turn the automatic path off. Platform
notes: Windows users unpack with `Expand-Archive`, Linux and macOS with
`tar`, and every lane publishes a checksum next to the archive. The owner
checklist for cutting a tag lives in [Operations](./OPERATIONS.md).
