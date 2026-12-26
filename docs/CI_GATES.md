# CI gates: the policy for the python tools in `tools/`

This document says three things:

1. why the gates in `tools/` are python and not C#,
2. what the compiler takes over, and what stays in python because the compiler
   cannot see it,
3. what every gate owes the repository, and what a gate must not do.

The last one is not prose with nothing behind it. The gate table below is
checked by [`tools/check-gate-policy.py`](../tools/check-gate-policy.py), which
reads the table, the scripts in `tools/` and the workflow files, and fails when
they disagree. A policy that only says "remember to update the table" decays
into a table that describes a repository which no longer exists.

## The measured picture

Measured on this branch (`dev` at `1c79f203` plus this branch's commits),
the tree the table was last reconciled against:

| | |
|---|---|
| python tools in `tools/` | 9 files, 9 139 lines |
| of them, the `check-*.py` family | 6 files, 7 253 lines |
| workflows that run a python tool | 3: `ci.yml`, `demo.yml`, `docs.yml` |
| gates that block a build | 45 |
| gates that report and let the build pass | 0 |
| controls for compile-time gates | 1 (the compiled `check-tunit-analyzer-gate`) |
| reporters, helpers, libraries | 10 reporters, 10 helpers, 1 library |
| tools with a self-test | 63 |
| tools with a ratchet | 26 |
| tools with a floor | 38 |
| tools whose self-test no workflow ran before this change | 3 (`pack-validate.py`, `normalize-mtimes.py`, and `test-skips`, which this change compiles) |
| gates in a workflow that runs a script that is not in the tree | 0 |

The last two rows are the two gaps this policy closed on the way in, and both
were found by the checker rather than by reading: the checker was run against
the tree before the table was written, and it named them. The last row is now
0: `ci.yml`'s `public-api` job runs the compiled `check-public-api-resign` gate and
`tools/public-api-nonvacuity.sh`, both of which are in the tree (the job that
used to name the removed `check-public-api-abstractions.py` is the `public-api
freeze` one, and it was re-wired).

Two more gaps, found the same way and worth naming.

The policy was written against a base that had already moved, and the rebased
tree carried python tools the first draft of the table did not know about
(`check-reference-trimmer.py` and `msbuild-evaluation-cost.py` on the first
move, `check-dup-jscpd.py`, `check-no-test-sdk.py` and
`run-e2e-avalonia-shards.py` on the second). Those .py files are gone now:
the gates live in `tools/bin/harbor-gates-linux-x64`. The checker named each
of them on its first run against the new base, which is the whole argument
for having it.

The second move also found something worse: a squash that took the wrong side
of a conflict in `ci.yml` had dropped TWO gate jobs. The `reference-trimmer`
job and the `test-sdk-absent` job were gone from the workflow, so two gates
the tree still carried were not running at all. The checker named both: one
as `POLICY-MODE-GATE-NO-RUN`, the other as a python tool that no workflow
runs. A gate that is not wired cannot fire, and a gate that cannot fire is
what this policy is about.

## Why a gate is python or a committed binary

The reason is not speed. All the gates together take seconds, and moving
them to C# would add a restore, a build and a publish before each one.

The reason is **where the gate has to run**.

`ci.yml` ignores `**.md` and `docs/**` on purpose, for both `push` and
`pull_request`. A documentation-only pull request therefore never starts the
.NET build, and it gets a second workflow, `docs.yml`, which is deliberately
SDK-free. If those checks were C#, the check of the documentation of a pull
request that fixes the build would need the build to work first, and the
build is exactly what that pull request may have broken. The dependency would
be circular.

The same argument holds for the gates that run inside `ci.yml`: they read
files the build produced (a TRX, a publish log, a `.nupkg`) and files the
restore produced (`obj/project.assets.json`). They do not build anything. A
gate that needs the SDK cannot run on the pull request that fixes the build,
and a gate that needs a built Harbor cannot run on a documentation pull
request at all.

So a gate in this repository is a program that runs where Harbor does not
exist: no CLI, no product assemblies, no product dependencies, no NuGet
restore.

**A gate is one of two things**, and the difference is where its
implementation lives, not what it checks:

- a **python script** over files and artifacts: the standard library of a
  language every runner has, with nothing to build and nothing to install;
- a **compiled gate** of this repository: one multi-call binary
  (`harbor-gates <gate> [flags]`), one directory of Go sources per gate
  under `tools/gates/`, and the binary committed to the tree so that it
  runs where there is no SDK, no build of Harbor, and no python.

The reason for the second form is the first reason, sharpened: a gate has to
run where there is no SDK and no build, **and it must not cost the runner
minutes**. A committed binary satisfies both. The price is that a reviewer
cannot read a binary, and the answer to that is a machine check: the
`gates-binary` workflow rebuilds the binary from the sources in the same
tree and compares the bytes with the committed ones, so "the binary is what
the sources say" is a fact and not a promise.

Three reasons, and only three, put a check in `tools/` at all:

1. **It must run without the SDK and without a successful build.** The check
   has to work on the pull request that breaks the build.
2. **The invariant is a text or a tree, not a program.** A link, an anchor, a
   `file:line`, a markdown shape, a `.csproj`, a CI shard list, a TRX: all of
   them are files, and a file is read with a file API.
3. **It reads an artifact something else produced.** The test results, the
   publish log, the packed NuGet, the restore graph. The gate is a judge of an
   artifact, not a producer of one.

If none of the three holds, the check is a C# tool or a Roslyn analyzer, and
it belongs in the build, not in `tools/`.

## The docs single batch lane

All docs checks run in one workflow, `.github/workflows/docs.yml`. Commit
`87626512` removed the `paths:` filter on `pull_request`, so every pull
request starts this workflow and all six of its required status checks are
reported there: checker self-test, internal links, markdown lint, normative
citations, tree gates, and test project coverage. A docs change is checked
on its own pull request; it does not need a product slot to reach a gate.

The gates are batched, not split by product. The `tree` job runs every tree
gate in one command, `harbor-gates all`, and prints one table. The three
docs-specific gates (`check-md-links`, `md-lint`, and `check-doc-cites`)
scan the whole markdown tree in their own jobs. No workflow outside
`docs.yml` runs a markdown check. The full `docfx build` lives in
`docs-site.yml` behind a narrow trigger on the site inputs; that split is
by capability (SDK-free static checks versus an SDK build), not by product.

This note records the design for epic #1068. No gate, floor, or threshold
was changed here.

## Screen preview policy

[`screen-preview.yml`](../.github/workflows/screen-preview.yml) renders
the `ScreenPreviewHarness` scenarios on the merge base and on the PR
head, and uploads base/after galleries plus a sticky PR comment. Its
policy is opt-in, and that choice is deliberate:

- It runs only when a PR carries the `tui-preview` label (on the
  `labeled` event and on later pushes to that PR), or when someone
  dispatches it on a branch. A PR that affects TUI pixels carries the
  label, as the agent guide requires.
- It is not a required check, and no always-running no-op version of
  it exists. A required check must report on every PR head; a preview
  job that usually does nothing would report a name that looks like
  coverage where no preview was rendered. The always-reported name in
  this repository is `gate` in `ci.yml`, and it decides from the lane
  outcomes, not from preview artifacts.
- It has no nightly lane on `dev`. A dev push has no PR to comment on
  and the base and head of a nightly render are the same tree or one
  commit apart, so the gallery would cost two worktree builds for a
  review nobody is asked to make. Golden correctness on `dev` is
  gated by the deterministic golden and UI tests in `ci.yml` and by
  the `goldens` regeneration workflow, not by a rendered gallery.
- The cost is the reason for the opt-in. One preview run builds two
  worktrees (base and head) inside a 30 minute timeout. On every push
  to a labelled PR that cost repeats, so turning the label on is a
  deliberate spend.
- What the preview proves is visual, not logical. A changed golden
  without a rendered entry fails the preview job, and compile errors
  in the head fail it too, but both are already caught by the `build`
  and golden tests in `ci.yml`. The preview exists so a reviewer can
  see the pixel change. It must never be read as a correctness gate.

Revisit this policy only if the preview becomes cheap and
deterministic enough to run on every UI pull request, or if the
golden tests leave the required lane. Until then, the label is the
trigger and the artifact is the evidence.

## What is not done in python

Anything that needs a type, a symbol, or a resolved semantic model. A text
scan over source code cannot prove a property of the program it describes,
and the gates that try are the ones that cry wolf.

The public-API freeze is the worked example, and it is a decision rather than
a complaint about python.

**What it was.** Two python text scanners, 1212 lines between them:
`tools/check-public-api.py` for the contract assembly and
`tools/check-public-api-abstractions.py` for the facade. They read the source
text and matched member declarations against a committed baseline.

**What it is.** `Microsoft.CodeAnalysis.PublicApiAnalyzers` 5.6.0, attached to
the two frozen assemblies only, with `PrivateAssets=all`. `RS0016` (a public
symbol that the shipped file does not declare) and `RS0017` (a declared symbol
the code no longer has) fail the ordinary `build` job of `ci.yml`. The freeze
now lives where the freeze was always supposed to live: in the compile.

**Why the swap is not a downgrade.** The analyzer reads the compiler's symbol
table, so it sees what a line scan cannot:

- nullability (`RS0036` / `RS0037` / `RS0041`): `string` and `string?` are
  different signatures to the consumer, and a text scan saw only the word
  `string`;
- optional parameters (`RS0026` / `RS0027`), the compatibility rule that
  matters most when a surface is being frozen;
- a constructor that makes an inherited base `protected` (`RS0022`);
- implicit constructors and property accessors, which have no `public`
  keyword in the source at all;
- `const` and enum values, generic arity, and `init` accessors, all of which
  are part of a signature.

The inventory of analyzers and the decisions about them live in
[docs/ANALYZERS.md](REFERENCE.md).

**What stayed in python, and why.** Half of the freeze cannot be a compile
gate: a change to the frozen surface has to be re-signed in the same commit,
and that is a question about a history, not about a tree. A compiler sees one
tree. So the re-signing rule is the compiled `check-public-api-resign` gate
([`tools/gates/check-public-api-resign/main.go`](../tools/gates/check-public-api-resign/main.go)),
and it is in the table below.

**How a compile-time gate proves it is not blind.** A python gate proves that
with `--self-test`. A compiler analyzer has no flag to run, so its
non-vacuity proof is a job:
[`tools/public-api-nonvacuity.sh`](../tools/public-api-nonvacuity.sh) builds a
throwaway project against the real analyzer and requires the build to fail
with `error RS0016`, then to pass once the row the analyzer asked for is
added, then to fail with `error RS0017` when the member is removed. The
lesson generalises: a gate that cannot be shown to fail is not a gate, and
how you show it depends on what the gate is made of.

## The rule of choice

Ask what the invariant needs:

| The invariant needs | The gate is |
|---|---|
| a link, an anchor, a heading shape, a `file:line` | a python text gate |
| a file tree, a `.csproj`, a CI list, a TRX, a baseline | a python file gate |
| the git history | a python gate over git plumbing |
| a resolved package graph | a python gate over `obj/project.assets.json` (a file) |
| a type, a symbol, a resolved overload set, a compiler's notion of visibility | a Roslyn analyzer, in the build |
| a duration | a benchmark, in [docs/BENCHMARKS.md](BENCHMARKS.md) |

The tie is broken by the question, not by the language the author is
comfortable in. A gate that asks "does this symbol exist?" is a compiler
question, and answering it with a regex is how a gate ends up reporting
findings that are not defects.

## What every gate owes

1. **A self-test with a planted control.** A gate that cannot fire is
   indistinguishable from a gate that is silent. The control is a real
   defect, and the self-test asserts both that the gate fails on it and what
   the gate says about it. A self-test that only asserts "exit code 1" is
   half a self-test: the message is the part a reader needs.
2. **A ratchet, and a floor that is not loosened.** Two different numbers,
   two different rules. A **baseline** (an exceptions file) is a ratchet: its
   rows may only shrink, because every row is a violation the tree is allowed
   to keep, and a new one is a new finding. A **floor** (`--min-*`) is the
   non-vacuity proof in numeric form: a scan that quietly narrowed must go red
   instead of reporting a clean tree. A floor is set AT the measured count,
   it is lowered in the same diff as the change that legitimately lowered the
   number, where a reviewer sees it, and it is RAISED when the measured count
   grows - a higher floor is stricter, and stricter is not a hole. What a
   floor may never do is be loosened to hide a regression.
3. **A deterministic exit.** The same tree gives the same exit code. No
   clock, no network, no randomness, no dependence on the machine.
4. **A message that names the violator.** "3 problems" costs the reader the
   whole run; the path, the line and the member cost nothing.
5. **No allow-list of files to skip, and no `continue-on-error`.** A skipped
   set is invisible at review time, and a gate that cannot fail is
   decoration.
6. **A header that says why it is python.** One line, near the top, in the
   form `Stdlib only - no pip, no network, no dotnet.` A **compiled** gate
   says why it is compiled instead, and its sources live under
   `tools/gates/<gate>/`, one directory per gate, with the standard library
   only and no external module.
7. **A compiled gate owes the repository its source, its bytes and its
   name.** The source is in `tools/gates/<gate>/`, the binaries are in
   `tools/bin/harbor-gates-linux-x64` and `tools/bin/harbor-gates-linux-arm64`,
   the hashes are in `tools/bin/SHA256SUMS`, and the name of the subcommand
   is the name of the directory. A pull request that changes one of them
   without the others is red, and the message names what to rebuild. There
   is never a python original and a compiled twin of the same gate in the
   tree: the twin is how a drifted pair is caught.

## What a gate must not do

- **Measure time.** A time threshold is a benchmark, and a benchmark belongs
  in [docs/BENCHMARKS.md](BENCHMARKS.md) with a methodology and a provenance.
  A gate that fails on a slow runner is a gate that gets switched off, and
  then it protects nothing.
- **Duplicate a gate that already exists.** Each of the six `check-*.py`
  tools answers a different question, and each states its question in its
  header so the next author can see the shape of what is already covered.
- **Require dotnet.** See the reason the gates are python at all.
- **Claim to be a gate while running advisory.** The table records the mode
  CI actually runs each tool in, and the policy checker fails when a row and
  its invocation disagree. The duplication gate used to be advisory while
  its removal programme ran; it blocks now, and the table says so.

## The gate table

Every python tool in `tools/` (9 files), plus the COMPILED gates, whose
sources are in `tools/gates/<gate>/` and whose binary is committed to the
tree. Eight tools are run by a workflow; the ninth is `md_gate.py`,
which is loaded by other tools rather than run. All of them are listed, because a tool
that is not listed is a tool nobody
reviews. The table records, for each one, the question
it answers, where its implementation lives, where it runs, whether it blocks a
build, whether it has a
self-test, the ratchet it holds, and the floors CI passes it. The table is
checked by `tools/check-gate-policy.py`, which fails when it stops describing
the tree: it names a tool the table does not list, and it names a table row
the tree does not have.

The modes are:

- **gate** - it fails a build.
- **advisory** - it reports and lets the build pass (`--warn-only`).
- **control** - it proves that a COMPILE-time gate is armed, so it runs the
  compiler. There are two of those: this one for the TUnit analyzer
  promotion, and `tools/public-api-nonvacuity.sh` for the public-API freeze.
- **reporter** - it prints and never fails.
- **helper** - a tool the pipeline uses, not a check of its own.
- **library** - imported by other tools, run by no workflow.

| Script | Implementation | What it checks | Runs in | Jobs | Mode | Self-test | Baseline | Floors |
|---|---|---|---|---|---|---|---|---|
| `tools/bin/harbor-gates-linux-x64 aggregate-analyzer-cost` | compiled: `tools/gates/aggregate-analyzer-cost` | the analyzer cost table: what each analyzer pack costs the compiler, summed over the builds | meas-analyzer-cost.yml | aggregate | reporter | `--self-test` | — | — |
| `tools/bin/harbor-gates-linux-x64 aggregate-build-vcpu` | compiled: `tools/gates/aggregate-build-vcpu` | the measurement table: the wall time, the CPU utilisation and the task aggregates of the runs, pooled per arm and divided by the baseline. The nightly lane's measurement job runs it over its two arms | nightly.yml | measurement | reporter | `--self-test` | — | — |
| `tools/bin/harbor-gates-linux-x64 all` | compiled: `tools/gates/all` | every gate of this repository that needs nothing but the tree, in ONE command: the compiled tree gates start in parallel and print one table (gate, exit code, time, first line of the output). The list of them is in `tools/gates/all/gates.go`, and it is checked against the workflows, so a gate that needs what the build produces cannot be in it | docs.yml | selftest, tree | gate | `--self-test` | — | — |
| `tools/bin/harbor-gates-linux-x64 aot-publish-gate` | compiled: `tools/gates/aot-publish-gate` | the AOT publish's outcome and diagnostics against the committed record | ci.yml | aot-publish | gate | `--selftest` | `.github/aot-warning-baseline.txt` | — |
| `tools/bin/harbor-gates-linux-x64 banned-api-exemptions` | compiled: `tools/gates/banned-api-exemptions` | the catalogue of every `#pragma warning disable RS0030` the product tree carries matches the suppressions the tree actually has: the ban is a security control, and the suppression catalogue is the one switch that turns it off, so a stale row or an unjustified suppression is a hole in it | docs.yml | selftest, tree | gate | `--self-test` | `BannedSymbols.txt` | `--min-exemptions 3` |
| `tools/bin/harbor-gates-linux-x64 changelog-assemble` | compiled: `tools/gates/changelog-assemble` | the changelog fragments are not already in the `[Unreleased]` section of `CHANGELOG.md` (the release would write them twice), and the assembly is idempotent. A RELEASE-time tool, not a gate on the pull-request path: a pull request owns its own `changelog/fragments/<pr-number>.md` and never edits `CHANGELOG.md` itself, so two pull requests never touch the same bytes | docs.yml | selftest, tree | helper | `--self-test` | — | — |
| `tools/bin/harbor-gates-linux-x64 check-abstractions-contract` | compiled: `tools/gates/check-abstractions-contract` | every dependency the five guarded `src/` projects declare is load-bearing | docs.yml | selftest, tree | gate | `--self-test` | — | `--min-packages 18 --min-namespaces 7 --min-files 141` |
| `tools/bin/harbor-gates-linux-x64 check-analyzer-scope` | compiled: `tools/gates/check-analyzer-scope` | where each analyzer package is allowed to run: the scope table in `tools/analyzer-scope.json` against the tree, so a family cannot spread back to every project | ci.yml, docs.yml | analyzer-scope, selftest, tree | gate | `--self-test` | `tools/analyzer-scope.json` | `--min-files 150` |
| `tools/bin/harbor-gates-linux-x64 check-arch-anchors` | compiled: `tools/gates/check-arch-anchors` | may an architecture rule anchor on a LINE NUMBER: a `file:line` is a coordinate, and every line inserted above it moves the coordinate | docs.yml | extras, selftest, tree | gate | `--self-test` | `tools/arch-anchor-exceptions.txt` | `--min-files 40` |
| `tools/bin/harbor-gates-linux-x64 check-arch-rules` | compiled: `tools/gates/check-arch-rules` | the authoritative pure-text architecture rules in Go (12 entries): the four heavy scans (panel key-route reachability, token-cell single home, approval-gate waiter race, process-environment isolation) and 8 JSON table rules in `tools/gates/check-arch-rules/rules.json` | docs.yml | selftest, tree | gate | `--self-test` | — | `--min-files 3000` |
| `tools/bin/harbor-gates-linux-x64 check-arch-suite-once` | compiled: `tools/gates/check-arch-suite-once` | the architecture suite runs EXACTLY ONCE on every lane of ci.yml: every job that can compile the solution switches the build-time gate off for pull_request AND push events, the `arch` shard runs the suite, and no other job does. Zero executions is a finding too, and so is a lane that switched the gate back on | ci.yml, docs.yml | build, tree | gate | `--self-test` | — | `--min-shards 4` |
| `tools/bin/harbor-gates-linux-x64 check-compiled-tree` | compiled: `tools/gates/check-compiled-tree` | the lane compiled the tree it was given: every project whose SOURCES changed since the commit the restored outputs were built from was COMPILED in this run, not skipped. The build-output cache and the mtime normalisation make the compile incremental, and a skipped project is never handed to the compiler, so a compile error in it never reaches the build (issue #2100) | ci.yml, docs.yml | build, selftest | gate | `--self-test` | — | `--min-projects 100` |
| `tools/bin/harbor-gates-linux-x64 check-coverage-registry` | compiled: `tools/gates/check-coverage-registry` | the coverage registry (which file is deliberately uncovered, and why) still matches the tree | docs.yml, nightly.yml | coverage, selftest | gate | `--self-test` | `tools/coverage-registry.txt` | `--min-covered 400 --min-files 1200` |
| `tools/check-contrast.py` | python | WCAG 2.1 AA contrast of the Avalonia theme token pairs is MEASURED from the real Dark.axaml/Light.axaml dictionaries (body ≥ 4.5:1, large/UI ≥ 3:1), not asserted from hex literals pinned in a test | docs.yml | extras | gate | `--self-test` | — | `--min-pairs 8` |
| `tools/check-accessible-names.py` | python | every focusable Avalonia control in a View AXAML declares an accessible name (Content, ToolTip.Tip or AutomationProperties.Name): a new nameless control fails with its `file:line`, and a ratchet row the tree no longer produces fails too, so the exception list can only shrink | docs.yml | extras | gate | `--self-test` | `tools/accessible-names-baseline.txt` | `--min-files 46 --min-controls 96 --min-baseline 20` |
| `tools/check-doc-cites.py` | python | a `file::Symbol` anchor in a normative document still names an identifier in that file, a legacy `file:line` still points at a line, a `file::Symbol` anchor in `tests/**/*.cs` prose still names an identifier in that file (the stable replacement for the history-anchored line-drift census, which no longer has any recorded sites), and a type it names is still built | docs.yml | cites, selftest | gate | `--self-test` | — | `--min-files 2 --min-cites 100 --min-types 50 --min-api 12 --min-test-cites 70 --min-guide-usings 30 --min-base-lists 2` |
| `tools/bin/harbor-gates-linux-x64 check-doc-facts` | compiled: `tools/gates/check-doc-facts` | a count the onboarding documents state still equals the count of tracked files | docs.yml | selftest, tree | gate | `--self-test` | — | `--min-facts 5` |
| `tools/bin/harbor-gates-linux-x64 check-dup-jscpd` | compiled: `tools/gates/check-dup-jscpd` | the second duplication detector: jscpd over the whole maintained C# surface, against a committed snapshot of the clones the tree has today | docs.yml | dupjscpd, selftest | gate | `--self-test` | `tools/jscpd-baseline.json` | — |
| `tools/bin/harbor-gates-linux-x64 check-event-topology` | compiled: `tools/gates/check-event-topology` | the producer and subscriber tables of `docs/EVENT_TOPOLOGY.md` and `docs/EVENT_BUS_SINKS.md` name the tree's real `PublishAsync` and `Subscribe` call sites by method anchor: every anchor resolves to a method that holds the call, every publish in the file is covered, and every file under `src/` and `apps/` that publishes has a row. A line-number row moved whenever code above it moved; a method anchor does not | docs.yml | extras, selftest | gate | `--self-test` | — | `--min-producers 8 --min-sites 38 --min-subscribers 24` |
| `tools/bin/harbor-gates-linux-x64 check-gate-bench-set` | compiled: `tools/gates/check-gate-bench-set` | the measured gate set is the set CI runs: every gate a workflow runs is in `bench/gates/tools.tsv` or in `bench/gates/excluded.tsv`, the exclusions carry a reason, and the measured row passes the arguments the workflow passes | docs.yml | extras, selftest | gate | `--self-test` | — | `--min-gates 47` |
| `tools/check-gate-policy.py` | python | this table still describes the gates the repository runs | docs.yml | extras, selftest | gate | `--self-test` | `docs/CI_GATES.md` | `--min-gates 67` |
| `tools/bin/harbor-gates-linux-x64 check-local-merge-loss` | compiled: `tools/gates/check-local-merge-loss` | a local squash-merge into dev dropped no content: what each merge removed is still missing | docs.yml | merge-loss, selftest, tree | gate | `--self-test` | `tools/merge-loss-exceptions.txt` | `--min-merges 1` |
| `tools/bin/harbor-gates-linux-x64 check-md-links` | compiled: `tools/gates/check-md-links` | every internal link, anchor and `path/File.cs:123` reference resolves | docs.yml | links, selftest, tree | gate | `--self-test` | — | `--min-files 380 --min-refs 1800` |
| `tools/bin/harbor-gates-linux-x64 check-no-test-sdk` | compiled: `tools/gates/check-no-test-sdk` | no project file declares `Microsoft.NET.Test.Sdk`, the VSTest host that stops TUnit's discovery | ci.yml, docs.yml | test-sdk-absent, tree | gate | `--self-test` | — | `--min-files 150` |
| `tools/bin/harbor-gates-linux-x64 check-public-api-resign` | compiled: `tools/gates/check-public-api-resign` | a change to the frozen surface is re-signed in the same commit, no row of a frozen baseline is written twice, and a baseline edit that only removes a row is a correction rather than a re-signing | ci.yml, docs.yml | public-api, selftest, tree | gate | `--self-test` | `src/Harbor.Abstractions.Contracts/PublicAPI.Shipped.txt` | `--min-rows src/Harbor.Abstractions.Contracts=1896 --min-rows src/Harbor.Abstractions=1269` |
| `tools/bin/harbor-gates-linux-x64 check-reference-trimmer` | compiled: `tools/gates/check-reference-trimmer` | does any project in the tree reference a package or a sibling project the compiler never uses | ci.yml, docs.yml | build, selftest | gate | `--self-test` | `tools/reference-trimmer-baseline.txt` | `--min-projects 100` |
| `tools/bin/harbor-gates-linux-x64 check-result-chains` | compiled: `tools/gates/check-result-chains` | the chain candidates among the `if (x.IsFailure)` guard sites in `src/` and `apps/` — the census issue #1558 is measured against, and a ratchet on it | docs.yml | extras, selftest, tree | gate | `--self-test` | `tools/result-chains-baseline.json` | — |
| `tools/bin/harbor-gates-linux-x64 check-ruleset-checks` | compiled: `tools/gates/check-ruleset-checks` | every required status check in a ruleset has a workflow job able to publish it, so a rule cannot block every pull request by demanding a check nobody runs | docs.yml | extras, selftest | gate | `--self-test` | — | `--min-rulesets 2 --min-checks 16` |
| `tools/bin/harbor-gates-linux-x64 check-shard-balance` | compiled: `tools/gates/check-shard-balance` | are the CI test shards balanced by what their projects cost: the heaviest shard's wall against the lightest one's, from the shard lists of the one source and the recorded cost of every project | docs.yml | selftest, extras, tree | gate | `--self-test` | `tools/shard-costs.json` | `--min-projects 37` |
| `tools/bin/harbor-gates-linux-x64 check-string-switch` | compiled: `tools/gates/check-string-switch` | does a `switch` compare a string literal, and is every ladder that is still there named with a reason | docs.yml | selftest, extras, tree | gate | `--self-test` | `tools/string-switch-exceptions.txt` | `--min-labels 280` |
| `tools/bin/harbor-gates-linux-x64 check-test-dup` | compiled: `tools/gates/check-test-dup` | a test body is a copy of another test body | docs.yml | selftest, extras, tree | gate | `--self-test` | `tools/test-dup-baseline.json` | `--min-files 800 --min-methods 9000` |
| `tools/bin/harbor-gates-linux-x64 check-test-json-reflection` | compiled: `tools/gates/check-test-json-reflection` | no test serializes through the reflection resolver | docs.yml | extras, selftest, tree | gate | `--self-test` | `tools/test-json-reflection-exceptions.txt` | — |
| `tools/bin/harbor-gates-linux-x64 check-test-packages` | compiled: `tools/gates/check-test-packages` | which packages a test or sample project may reference, and whether a banned one is among them | ci.yml, docs.yml | build, selftest, test-packages | gate | `--self-test` | `tools/test-package-exceptions.txt` | `--min-projects 43 --min-declared 40 --min-packages 1400 --min-output-dirs 40` |
| `tools/bin/harbor-gates-linux-x64 check-test-projects` | compiled: `tools/gates/check-test-projects` | every test project in the solution is discovered by a CI run | docs.yml | selftest, testprojects, tree | gate | `--self-test` | `tools/test-project-baseline.txt` | `--min-projects 43 --min-tested 37 --min-lists 7 --min-claims 37 --min-contexts 41` |
| `tools/bin/harbor-gates-linux-x64 check-tool-schema-pin` | compiled: `tools/gates/check-tool-schema-pin` | the parameter schema of every builtin tool still is the one that was pinned: the schema is the tool's contract with the model, and a schema that moved while the pin did not is a model that may send something the tool does not accept | docs.yml | selftest, extras, tree | gate | `--selftest` | — | `--min-tools 25` |
| `tools/bin/harbor-gates-linux-x64 check-tunit-analyzer-gate` | compiled: `tools/gates/check-tunit-analyzer-gate` | the control for the TUnit analyzer gate: the analyzer must report a planted offender, and a waiver must suppress exactly its own site | ci.yml | build | control | `--selftest` | — | — |
| `tools/bin/harbor-gates-linux-x64 check-workflows` | compiled: `tools/gates/check-workflows` | no workflow file declares the same key twice in one mapping — in the block form (`if:` twice in one step), behind a quoted key (`"if":` twice) or inside a flow mapping (`with: {a: 1, a: 2}`) — and no line stands where a block sequence's entry must stand (the arm64 twin written at the indent of the list instead of the indent of the step). YAML forbids all of it, and GitHub refuses to parse a file that does it — SILENTLY: the run is created with ZERO jobs and closes as a failure, so the lane is not red, it is absent, and every pull request that waits for it waits forever. It happened here: the `ci` workflow had no jobs at all on runs 39627731779 and 39627783779, and sixteen on the run before them | docs.yml | selftest, extras | gate | `--self-test` | — | `--min-files 18` |
| `tools/bin/harbor-gates-linux-x64 check-xml-doc-coverage` | compiled: `tools/gates/check-xml-doc-coverage` | every public member of the frozen contract assemblies (Harbor.Abstractions.Contracts and Harbor.Abstractions) carries an XML doc | docs.yml | selftest, tree | gate | `--self-test` | — | `--min-members 1344 --min-documented 1324 --min-coverage 0.98` |
| `tools/ci-selftests.py` | python | the `selftest` job's step list has ONE source (`tools/ci-gate-selftests.json`): the 52 self-test steps and the comment that says what each proves live in that file, and `--write` regenerates the marked block in docs.yml. The gate refuses a step list edited away from its source (issue #2205) | docs.yml | extras, selftest | gate | `--self-test` | — | `--min-steps 48` |
| `tools/check-arch-twins.py` | python | the three arm64/x64 report twins in ci.yml's `test` job are ONE step each, calling `.github/actions/arch-gate`: each caller keeps `if: always()` and both literal `runner.arch` guards, and no orphan arm64 binary call is left to become a duplicate-key mapping (issue #2205) | docs.yml | extras | gate | `--self-test` | — | — |
| `tools/check-demo-screens.py` | python | each recorded demo GIF still shows at least the distinct-screen floor pinned in `demo/toolchain.lock`: a recording that lost a state fails even when its frames, duration, size and final screen still match the drift gate (#2509); the self-test feeds it an artificially flattened GIF and requires a red verdict | demo.yml, docs.yml | demo-gifs, selftest | gate | `--self-test` | `demo/toolchain.lock` | — |
| `tools/ci-shard-slices.py` | python | the CI project lists have ONE source (`tools/ci-project-lists.json`), and every place that names a test project to run it says what the source says: the `test` job's matrix, the build job's upload slices, the coverage list, the OS matrix and (issue #2205) the `HARBOR_BUILD_OUTPUT_CACHE_PATHS` block whose lines are the cache's version. `--write` regenerates them; the gate is what runs in CI | ci.yml | build | gate | `--self-test` | — | `--min-shards 4 --min-projects 37` |
| `tools/ci-cache-hygiene.py` | python | deletes GitHub Actions caches on deleted branches, non-open pull-request refs and branches inactive for `--stale-days`, while keeping every cache on `dev`, `master` and open pull requests. Dry-run is the default; `--apply` deletes after all state is fetched | cache-hygiene.yml | prune | helper | `--self-test` | — | — |
| `tools/bin/harbor-gates-linux-x64 codemod-test-events` | compiled: `tools/gates/codemod-test-events` | rewrites the hand-built test events and test messages in `tests/` into the shared `TestEvents` and `TestMessages` builders, and reports the forms it will not touch. A tool a human runs, and no workflow runs it | — | — | helper | — | — | — |
| `tools/bin/harbor-gates-linux-x64 codemod-tool-names` | compiled: `tools/gates/codemod-tool-names` | rewrites the tool-name string literals in `src/` and `apps/` onto the `WellKnownTools` catalog (#1564), and reports the literals it will not touch. A tool a human runs, and no workflow runs it | — | — | helper | — | — | — |
| `tools/bin/harbor-gates-linux-x64 codemod-tool-schemas` | compiled: `tools/gates/codemod-tool-schemas` | rewrites the hand-written JSON parameter schemas of the builtin tools into the [ToolParam] declarations the generator renders, and writes the pin they are hashed into. A tool a human runs, and no workflow runs it | — | — | helper | — | — | — |
| `tools/bin/harbor-gates-linux-x64 contract-domains` | compiled: `tools/gates/contract-domains` | who uses the two contract roots: for every type of `Harbor.Abstractions.Contracts` and `Harbor.Abstractions`, the number of projects of the solution whose code names it; the groups of types with a consumer set of their own; which of those groups can move out without a dependency crossing the cut; and what one more assembly costs. The measurement issue #2113 asks for, and it is re-runnable: the same command before a split and after it says what the split bought. A measurement a human runs; only its self-test is called by CI | docs.yml | selftest | helper | `--self-test` | `tools/contract-domains-baseline.txt` | — |
| `tools/bin/harbor-gates-linux-x64 coverage-report` | compiled: `tools/gates/coverage-report` | the per-project and per-file coverage report of a run | docs.yml, nightly.yml | coverage, selftest | reporter | `--self-test` | `tools/coverage-registry.txt` | `--min-files 1200` |
| `tools/bin/harbor-gates-linux-x64 demo-repro` | compiled: `tools/gates/demo-repro` | the demo playback is reproducible, and the GIFs are within their frame budget | demo.yml, docs.yml | demo-gifs, demo-reproducibility, selftest | gate | `--self-test` | `assets/demo/baseline.json` | — |
| `tools/bin/harbor-gates-linux-x64 gen-artifacts` | compiled: `tools/gates/gen-artifacts` | the unified `--write` generator for `docs/SEAM_GRAPH.md`, `docs/PLUGIN_INVENTORY.json`, `tests/Harbor.Architecture.Tests/rule-tiers.json` and `docs/IPC_UNION_POINTS.json`: `--check` fails when any committed artifact differs from the tree, `--write` regenerates all four, and `--self-test` proves a stale ledger, a mutated IPC union tag, a duplicate tag and an unledgered rule fail | docs.yml | extras | gate | `--self-test` | — | `--min-unions 3 --min-tags 33` |
| `tools/bin/harbor-gates-linux-x64 gen-e2e-shards` | compiled: `tools/gates/gen-e2e-shards` | generates the process plan of the headless Avalonia E2E suite. A tool a human runs, and no workflow runs it | docs.yml | selftest | helper | `--self-test` | — | — |
| `tools/bin/harbor-gates-linux-x64 gen-plugin-inventory` | compiled: `tools/gates/gen-plugin-inventory` | the committed plugin inventory snapshot still matches the tree: the extension axes, the per-route verdicts and the plugins the repository ships, in the same schema the product writes at runtime for the live composition | docs.yml | extras, selftest, tree | gate | `--self-test` | `docs/PLUGIN_INVENTORY.json` | `--min-axes 7 --min-routes 7 --min-plugins 6` |
| `tools/bin/harbor-gates-linux-x64 gen-seam-graph` | compiled: `tools/gates/gen-seam-graph` | the committed seam graph still matches the tree: who implements a seam, who consumes it, who is registered in the container, and what each route does with each extension axis | docs.yml | selftest, tree | gate | `--self-test` | `docs/SEAM_GRAPH.md` | `--min-files 2523 --min-interfaces 191` |
| `tools/bin/harbor-gates-linux-x64 gen-workflows` | compiled: `tools/gates/gen-workflows` | the workflow files this gate GENERATES are artifacts, not manuscripts: their source of truth is the Go model under `tools/gates/gen-workflows/workflows/`, one file per workflow, and the gate refuses a committed file the model does not produce. One model per workflow is also the answer to the merge conflict: two agents that edit two workflow files edit two Go files, and their diffs cannot overlap. `--write` regenerates the files, `--check` fails on a hand edit and names the first line that differs, `--report` prints the numbers, and `--self-test` proves the checker is red on a hand edit, on a missing file and below its floor | docs.yml | selftest, extras | gate | `--self-test` | — | `--min-files 1` |
| `tools/bin/harbor-gates-linux-x64 go-quality` | compiled: `tools/gates/go-quality` | the Go sources of the gates themselves: every file under `tools/gates/` parses and is gofmt-clean, the module vets and builds, every package the table calls a gate carries a `selftest.go`, and the registry in `tools/gates/main.go` names exactly the packages that exist, once each. The formatting rule needs no toolchain (go/format is the code gofmt is built on); the vet and the build do, and the gate exits 2 rather than green when they cannot run | docs.yml, gates-binary.yml | go-quality, selftest | gate | `--self-test` | — | `--min-files 97 --min-packages 35` |
| `tools/bin/harbor-gates-linux-x64 guard-triage` | compiled: `tools/gates/guard-triage` | what each architecture-guard firing MEANT: a defect, a style rule, or noise on code the repository allows | ci.yml, docs.yml | selftest, test | reporter | `--self-test` | `tools/guard-triage-classes.json` | `--min-guard-files 100` |
| `tools/bin/harbor-gates-linux-x64 md-lint` | compiled: `tools/gates/md-lint` | the tracked markdown obeys the invariants the repository claims | docs.yml | lint, selftest, tree | gate | `--self-test` | — | `--min-files 380 --min-lines 61700` |
| `tools/md_gate.py` | python | shared plumbing for the two markdown gates: the tracked-file list, the floors, the fixture harness | — | — | library | — | — | — |
| `tools/bin/harbor-gates-linux-x64 measure-build-cpu` | compiled: `tools/gates/measure-build-cpu` | what a build command costs: the wall time, the CPU utilisation sampled from `/proc/stat`, the CPU accounted per process, and MSBuild's own task aggregates | meas-build-vcpu.yml, meas-analyzer-cost.yml, nightly.yml | measure, measurement | reporter | `--self-test` | — | — |
| `tools/bin/harbor-gates-linux-x64 measure-compile-cost` | compiled: `tools/gates/measure-compile-cost` | what every project of the tree costs the compiler, measured from a build log, and what a change in one of them costs everybody who depends on it: the radius, its price, and whether a project grew past its budget. The instrument goes red when a project grew by more than 20 % AND by more than 10 s; the nightly lane runs it over the serial compile and prints the verdict into the job summary | nightly.yml, docs.yml | measurement, extras | reporter | `--self-test` | `tools/compile-cost-baseline.txt` | `--min-projects 100` |
| `tools/bin/harbor-gates-linux-x64 measure-project-graph` | compiled: `tools/gates/measure-project-graph` | the shape of the project dependency graph: the depth, the level widths and the critical path, parsed from the solution and the `ProjectReference` edges. A measurement a human runs; only its self-test is called by CI | docs.yml | selftest | helper | `--self-test` | — | — |
| `tools/bin/harbor-gates-linux-x64 msbuild-evaluation-cost` | compiled: `tools/gates/msbuild-evaluation-cost` | what a Release compile spends on MSBuild project evaluation, read from the performance summary | nightly.yml | measurement | reporter | `--self-test` | — | — |
| `tools/bin/harbor-gates-linux-x64 normalize-mtimes` | compiled: `tools/gates/normalize-mtimes` | the source mtimes tell the truth, so MSBuild can skip what did not change | ci.yml, docs.yml | build, aot-publish, selftest | helper | `--self-test` | — | — |
| `tools/bin/harbor-gates-linux-x64 pack-validate` | compiled: `tools/gates/pack-validate` | every packed `Harbor.*` NuGet package carries its metadata, its README and its lib | ci.yml, docs.yml | pack, selftest | gate | `--selftest` | — | — |
| `tools/bin/harbor-gates-linux-x64 pr-cost` | compiled: `tools/gates/pr-cost` | what one pull request costs: the runner-minutes, the wall, the critical path, the peak width, and the bill split by article, read from the job list of a CI run. The wall is the MAXIMUM of the parallel workflows and not their sum, the busy time excludes the wait for a runner, and a timestamp that cannot be parsed is an error rather than a bill of zero. A measurement a human runs; only its self-test is called by CI | docs.yml | selftest | helper | `--self-test` | — | — |
| `tools/bin/harbor-gates-linux-x64 restore-runtimes` | compiled: `tools/gates/restore-runtimes` | relinks the native `runtimes/<rid>/native` assets omitted from the build-output cache back into every restored project output directory from the NuGet global packages folder, downloading only packages the restored cache does not hold | ci.yml, docs.yml | build, selftest | helper | `--self-test` | — | — |
| `tools/bin/harbor-gates-linux-x64 run-e2e-avalonia-shards` | compiled: `tools/gates/run-e2e-avalonia-shards` | runs the headless Avalonia E2E plan, one process per shard, each with its own filter and screenshot directory | docs.yml | selftest | helper | `--self-test` | — | — |
| `tools/bin/harbor-gates-linux-x64 test-census` | compiled: `tools/gates/test-census` | the per-test and per-project wall census of a CI run; the `test` job reaches it through `.github/actions/arch-gate`, which the policy reader cannot see through `uses:` | docs.yml | selftest | reporter | `--self-test` | — | — |
| `tools/bin/harbor-gates-linux-x64 test-measurements` | compiled: `tools/gates/test-measurements` | the per-test measurements a CI run printed; the `test` job reaches it through `.github/actions/arch-gate`, which the policy reader cannot see through `uses:` | docs.yml | selftest | reporter | `--self-test` | — | — |
| `tools/bin/harbor-gates-linux-x64 test-skips` | compiled: `tools/gates/test-skips` | the tests a run skipped, and the reason each declared; the `test` job reaches it through `.github/actions/arch-gate`, which the policy reader cannot see through `uses:` | docs.yml | selftest | reporter | `--self-test` | — | — |
| `tools/bin/harbor-gates-linux-x64 check-no-nuke` | compiled: `tools/gates/check-no-nuke` | no build-system reference to the retired orchestrator survives: its NuGet package id or namespace in code and project files, and its old CLI invocation, telemetry switches, temp directory and version property in workflows and bootstrap scripts. The historical ADR that describes the migration is excluded in the gate itself. Blocking, with a planted package reference as the positive control | docs.yml, fallout-pilot.yml | full-parity, extras, pack-parity, selftest | gate | `--self-test` | — | — |
Two things the table says that are easy to miss:

- The compiled `msbuild-evaluation-cost` gate measures time, and it is NOT a
  gate. It
  is a reporter in a workflow of its own, and the policy's "a gate must not
  measure time" rule applies to gates alone: a measurement that fails a build
  on a slow runner is a gate that gets switched off, and a measurement that
  only reports belongs where this one is.
- `tools/ci-shard-slices.py` USED to have no self-test, for the same
  reason: it compared two things CI itself produced (the shard list
  against the slice list, two recordings of the same tape). Since the
  lists came from one source (issue #1800), the fixture is a desync
  planted in the tree rather than a flag, and the gate has one.

## The checker

[`tools/check-gate-policy.py`](../tools/check-gate-policy.py) is the rule
above, in code. It reads four sources - the table, the scripts in `tools/`,
the workflow files, and the list of the tree runner - and fails when they
disagree:

| Rule | What it catches |
|---|---|
| `POLICY-SCRIPT-UNDOCUMENTED` | a script CI runs that the table does not name |
| `POLICY-INVOCATION-DEAD` | a workflow running a script that is not in the tree |
| `POLICY-WORKFLOW-UNDECLARED` | a script run by a workflow the table does not name, or a workflow the table names that does not run it |
| `POLICY-JOB-UNKNOWN` | a job the table names that does not exist, or that does not run the script |
| `POLICY-MODE-GATE-NO-RUN` | a gate whose only CI use is its own self-test |
| `POLICY-MODE-GATE-WARN-ONLY` | a gate CI runs with `--warn-only` |
| `POLICY-MODE-ADVISORY-NOT-WARN-ONLY` | an advisory gate CI runs without `--warn-only` |
| `POLICY-SELFTEST-UNSUPPORTED` | a self-test flag the script does not accept, or a script that has one the table denies |
| `POLICY-SELFTEST-NOT-RUN` | a script with a self-test that no workflow ever runs |
| `POLICY-FLOORS-DIVERGE` | floors the table claims that CI does not pass, and floors CI passes that the script does not accept |
| `POLICY-BASELINE-MISSING` | a ratchet the table names that is not in the tree, or that the script never reads |
| `POLICY-HEADER-MISSING` | a gate whose header does not say why it is python |
| `POLICY-DOTNET-CALL` | a gate that shells out to dotnet |
| `POLICY-TIME-CALL` | a gate that measures time |
| `POLICY-SCRIPT-MISSING` | a row naming a script that is not in the tree |
| `POLICY-DUPLICATE-SCRIPT` | two rows for one script |
| `POLICY-TABLE-EMPTY` | a table that lost rows |
| `POLICY-ALL-LIST-UNREADABLE` | the list of the tree runner cannot be read, so the checker cannot tell which gates the runner runs |
| `POLICY-ALL-GATE-MISSING` | a gate of the list of the tree runner that is in neither `tools/gates/<name>/` nor `tools/<name>.py` |
| `POLICY-ALL-GATE-UNRUN` | a gate of the list of the tree runner that no workflow runs, neither directly nor through the runner |
| `POLICY-ALL-FLOORS-WEAKER` | the tree runner runs a gate with fewer floors than the gate's own job passes |

The rules it does not enforce are the ones no file can answer: what a gate
checks, that its message names the violator, that it has no allow-list, and
that it does not duplicate another gate. Those are reviewed by a human, and
the document says so rather than pretending otherwise.

## The tree runner is a runner, and the policy reads its list

`harbor-gates all` runs many gates in ONE command, and a workflow that
calls it runs every gate of its list that is compiled into the binary. That
makes the runner a THIRD source of truth about what CI runs, and the
checker has to read it - otherwise the table above describes a tree that
does not exist any more the moment a per-gate job is replaced by the runner.

**Where the list comes from.** The list is the Go source of the runner's
package, [`tools/gates/all/gates.go`](../tools/gates/all/gates.go), and NOT
the output of `harbor-gates all --list`:

- the committed binaries are LINUX binaries, and the checker has to run on
  any machine a developer sits at. A verdict that depends on the runner's
  operating system is a verdict that is green by never running on every
  machine that is not linux;
- `--list` prints a HUMAN table ("what each gate needs"). Recovering
  machine facts out of a human table couples the policy to a presentation
  format, and the format is the thing most likely to change for a reader's
  sake.

The source cannot drift from the binary: the binary IS the build of that
source, the `gates-binary` workflow rebuilds the binary from the sources in
the same tree and compares the bytes with the committed ones, and it
rebuilds and commits it on every push to `dev`. A pull request that changes
the list without rebuilding the binary is red there, not green here. And the
parse is LOUD: a list that cannot be read is a finding
(`POLICY-ALL-LIST-UNREADABLE`), never an empty list.

**What the runner really runs.** The binary must not need python, so the
runner runs the gates of the list that are COMPILED into it. A gate that is
still a python script is not one of them: it needs a workflow of its own,
and the local runner ([`tools/check-local.sh`](../tools/check-local.sh))
runs it with python3.

**The floors travel with the list.** The list carries the flags the
workflow passes each gate, and the checker compares them with the floors the
gate's own job passes. A runner that passed FEWER floors than another
runner would be a runner where the gate can be green because it scanned
nothing, and that is `POLICY-ALL-FLOORS-WEAKER`. The floors are therefore
checked BY THE LIST of gates and not by the lines of a workflow: a gate
whose job is deleted is still a gate with floors, and the runner is what
passes them now.

**What the table says about it.** For every gate the runner runs, the table
names the workflow and the job of the runner (`docs.yml`, `tree`) beside the
job that owns the gate, and the floors cell is the floors the runner passes
it. The `tree` job of `docs.yml` is the job that runs
`check-abstractions-contract`, `check-doc-facts`, `check-xml-doc-coverage`
and `gen-seam-graph`; their own jobs are gone, and the table says so.

**What it costs.** The runner's one command, measured from a green CI run,
spends 3 s on the compiled gates and 17 s on the whole job (issue #2135). The
number, its provenance and the split between compiled and python gates are in
[docs/BENCHMARKS.md](BENCHMARKS.md) §10.3.

Run it:

```bash
./tools/check-gate-policy.py --self-test
./tools/check-gate-policy.py --min-gates 67
```

Its own `--self-test` plants one defect per rule in a synthetic tree and
asserts that the rule fires, and that the same tree without the defect is
clean. A rule that cannot fire is indistinguishable from a rule that found
nothing, which is the failure every gate in this repository is tested
against. The tree runner has its own fixtures: a gate of its list that
nothing runs, a gate it runs without the floors of its own job, and a gate
of its list that is not in the tree at all.

## Release dry-run gate

`.github/workflows/release.yml` builds the five-RID matrix once on
`workflow_dispatch`, packages and smokes every archive, and creates no tag or
Release when the `tag` input is empty; it uploads `harbor-release-dryrun`
(archives, `SHA256SUMS.txt`, and `version.txt`). A dispatch with
`tag=vX.Y.Z` creates the annotated tag and GitHub Release from those same
validated archives, refusing an existing tag or Release.

A `v*` tag push never rebuilds binaries. When the Release is missing, the
`github-release` job queries the Actions API for a successful
`workflow_dispatch` run at the tag commit, downloads its
`harbor-release-dryrun` artifact, requires the five archives and matching
`version.txt`, verifies their checksums, and creates the Release with
`--verify-tag`. A tag whose commit has no matching validated dry-run
artifact fails before the Release step. A tag push that finds an existing
Release is a no-op.

## Adding a gate

1. Decide the question first, and put it in the header of the script. If the
   question needs a type or a symbol, it is an analyzer, not a gate here.
2. Write the failure path first: the planted control, the exit code, and the
   message. A gate whose message does not name the violator will be rewritten
   later, and the rewrite is the expensive part.
3. Give it a floor, and set the floor at the measured value. A floor below the
   measurement cannot tell "the tree got smaller" from "the matcher stopped
   matching".
4. Give it a ratchet, if the tree already violates the rule. The ratchet is a
   committed file that can only shrink.
5. Add it to the table above, and add its self-test to the `selftest` job of
   `docs.yml` (or to the job that runs it). The checker will say so if you
   forget, which is the point of the checker.
6. List it in [`tools/README.md`](../tools/README.md), whose first rule is
   that every script is listed.
7. Add the script to the `paths:` list of `docs.yml`, so that a pull request
   that edits the gate runs it. A gate made green by never running is the
   failure this repository has already paid for three times.

### Adding a COMPILED gate

A gate that costs more than a couple of seconds on every pull request is a
gate that should be compiled. The steps are the same as above, with the
implementation living in `tools/gates/<gate>/` instead of in
`tools/<gate>.py`:

1. The gate's name is the name of its directory and the name of its
   subcommand: `tools/gates/gen-seam-graph/` is `harbor-gates gen-seam-graph`.
   The unified generator for the derived documents and ledgers is
   `harbor-gates gen-artifacts --write` (check mode is `--check`).
2. The sources use the standard library only, and there is no `go.sum`: a
   gate that fetched something at run time could not run on a runner with no
   network.
3. The flags and the printed text are the ones the python original had.
   Compare the output of the two on the same tree BEFORE the original is
   deleted: the same exit code, the same text, the same verdicts.
4. `tools/build-gates.sh` builds the binary for both architectures and
   writes `tools/bin/SHA256SUMS`. Commit the binary with the sources: the
   binary IS the gate, and the sources without it are not a gate.
5. Delete the python original in the same pull request. A python original
   and a compiled twin of the same gate are two implementations of one
   gate, and they drift.
6. The workflow runs `tools/bin/harbor-gates-linux-x64 <gate> ...`, and the
   table row names that command and the source directory.
