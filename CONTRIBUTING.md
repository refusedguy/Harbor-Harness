# Contributing

Harbor is a modular .NET 10 AI coding harness. Before changing anything, read
[`AGENTS.md`](AGENTS.md) — it is the operational guide, and
[`CLAUDE.md`](CLAUDE.md) carries the code conventions it cross-references.

If you are stuck before you reach the build, see
[Getting help](./docs/OPERATIONS.md) for the support channel and the data to include
in a report.

## Build and test

```bash
dotnet build
```

Tests run as **plain executables** — that is the form every CI job executes. Run
one project at a time:

```bash
dotnet run --project tests/<Project> -c Release --no-build -- --minimum-expected-tests 1
```

TUnit filters use `--treenode-filter` (forwarded after `--`), not `--filter`.

### Why not `dotnet test`

`global.json` selects `Microsoft.Testing.Platform` as the `dotnet test` runner,
which changes what that command accepts. Two real breakages, which earlier
versions of this file conflated into a single wrong explanation:

- **VSTest-era options are rejected.** `--logger` and `--filter` are not
  recognised by the MTP runner and come back as *invalid command-line
  arguments* — exit code **5**. A run that genuinely discovers no tests exits
  **8**. `CHANGELOG.md` (sprint *ci-cd-maturity*) records that removing a single
  `--logger` flag turned `renderer-perf-gate.yml` green.
- **`Microsoft.NET.Test.Sdk` is not used, and must not be.** It was declared in
  16 test projects and pinned in `Directory.Packages.props`; #1893 removed all
  of them. TUnit's installation docs state that the package must not be used
  with TUnit because it stops test discovery. The compiled `check-no-test-sdk` gate
  fails the build if it comes back.

Because of the second point the earlier claim that `dotnet test` "discovers zero
tests repo-wide" was never right as written: the package named as the blocker
was never in most of the test projects, and it is not in any of them now. No CI
job has run `dotnet test` since, so its current per-project behaviour is
**unverified** rather than known. That is why the plain-executable form above
is the only one documented, and why you should not read `dotnet test` as
"safe, just undocumented".
Run [`tests/Harbor.Architecture.Tests/`](tests/Harbor.Architecture.Tests) after
**every** project-reference change — the layering matrix is enforced there and
nowhere else.

Documentation is gated separately from code: `ci.yml` ignores `**.md` and
`docs/**` on purpose, so a docs-only change runs
`harbor-gates check-md-links` and `harbor-gates md-lint` instead. Both must
pass:

```bash
./tools/bin/harbor-gates-linux-x64 check-md-links
./tools/bin/harbor-gates-linux-x64 md-lint
```

## Do not edit generated artifacts

Two kinds of file in this repository are outputs, not sources. Changing them by
hand breaks the pipeline that produces them, and because they are binaries the
damage shows up later as a merge conflict rather than as a failing build.

- **Demo GIFs** — `assets/demo/*.gif` and `assets/demo/baseline.json`, recorded by
  [`demo-gifs`](.github/workflows/demo.yml) from the tapes in `demo/`. The
  workflow regenerates them on a push to `dev`/`master`, publishes them to the
  workflow-owned `demo-gifs/regenerate` branch and opens a pull request from it;
  it does not record on pull requests. Change the tape or the renderer, merge,
  and land the result through the pull request the workflow opens.
- **Golden baselines** — `*.golden.txt` and `*.verified.*`, regenerated on demand
  by [`goldens`](.github/workflows/goldens.yml). The workflow is read-only
  (`contents: read`): it runs the CellForge golden suites with
  `HARBOR_UPDATE_GOLDENS=1`, verifies the regenerated baselines in a second pass
  without the update flag, and uploads a `goldens-regenerated-<run_id>` artifact
  containing the changed baselines, SVG sidecars, a patch, and a summary. It
  never commits or pushes. To update a baseline, dispatch the workflow on your
  branch (`gh workflow run goldens.yml --ref <branch>`), download the artifact,
  inspect the intended baseline changes, and commit only the baseline files from
  the artifact. Never hand-edit golden baselines, and never commit SVG or PNG
  files from the artifact.

Neither artifact is ever regenerated "to make a test pass". Both gates are
reporting real change; a red run means the recorded output moved, and the question
to answer is whether it was *supposed* to.

The full procedure — how to tell an intended re-record from a foreign one, what to
put in a pull request, and what the drift gate compares — is in
[`docs/DEMO_GIFS.md`](docs/DEMO_GIFS.md). Read it before regenerating a demo GIF.

## Before you open a pull request

[`docs/DEVELOPMENT.md`](docs/DEVELOPMENT.md) has the full checklist, including the
principles gate. The short version:

- `dotnet build` succeeds with zero warnings — warnings are errors here, and
  `#pragma warning disable` is not the answer.
- Every affected test project passes, run individually as shown above.
- A new tool declares its `ToolSafetyProfile`, has a permission rule in
  `PermissionRuleset.Default`, and has its own test file.
- New or moved markdown links resolve: run both doc gates.
- Your commit touches only what it claims to. Use explicit paths in `git add`;
  never `git add -A`.

Reference material: [`docs/PATTERNS.md`](docs/QUALITY_AND_GUARDS.md) for the pattern
catalogue, [`docs/ANTIPATTERNS.md`](docs/QUALITY_AND_GUARDS.md) for what is forbidden,
[`docs/CODE_PRINCIPLES_AUDIT.md`](docs/QUALITY_AND_GUARDS.md) for known
violations not to repeat, and [`docs/ROADMAP.md`](docs/ROADMAP.md) for what is
planned next.

## AI-assisted contributions

Pull requests written entirely by an agent are welcome. You, not the agent, are
responsible for the result. Read the diff as you would read a colleague's work,
and be ready to explain every line you submit.

Before you open the pull request:

- Read [`AGENTS.md`](AGENTS.md) and [`CLAUDE.md`](CLAUDE.md). They carry the
  operational rules and the code conventions that reviewers enforce.
- Follow the checklist in
  [Before you open a pull request](#before-you-open-a-pull-request). The build,
  the affected test projects, and both markdown gates must pass.
- Keep the change small. One concrete fix per pull request is easier to review
  and easier to revert than a broad rewrite.
- Stage files by explicit path. `git add -A` can pull in generated artifacts and
  unrelated work.

A pull request that leaves judgment to the agent is not ready for review. The
same standards apply to code from any source.
