# Agent map

The agent map answers two questions without a local `dotnet` build or MSBuild evaluation: which project owns a file, and which projects and test projects a change can affect. Use it before reading many files, so exploration starts from the owning project and the affected test projects. The tool lives in [tools/agent-map](../tools/agent-map/README.md). The CI workflow that publishes the graph is [agent-map.yml](../.github/workflows/agent-map.yml).

## How the map works

`agent-map generate` parses `Harbor.slnx`, every project reachable from it through project references, each project file, and the nearest `Directory.Build.props` and `Directory.Build.targets` files, including local `<Import>` chains. It handles relative and backslash paths, semicolon lists, simple macros such as `$(MSBuildThisFileDirectory)`, `$(MSBuildProjectName)` and `$(MSBuildProjectDirectory)`, and simple quoted `==` and `!=` conditions.

The parser records edges from `ProjectReference Include` items and skips projects under `contrib/`. References to missing projects and unresolved macros go to `unresolved`. References with conditions go to `conditional`, with the condition text and whether the edge was included. A condition this parser cannot decide includes the edge conservatively. References to `contrib/` projects go to `skippedContrib` and do not create an edge.

`isTest` is true for projects under `tests/` and for projects whose project file sets an unconditional `IsTestProject` to `true`. The tests list therefore includes the benchmark, fixture and helper projects under `tests/` conservatively. The map computes direct `fanIn` and `fanOut`, records `generatedFrom` from `git rev-parse HEAD`, and sorts projects, references and arrays so output is byte-for-byte deterministic.

On `dev` at `761910b8`, the map contains 114 solution rows and 116 projects after adding referenced-only projects. It lists 46 test-tree projects, no unresolved references, 80 conditional references and 6 skipped contrib references.

## Getting the graph

Prefer the `harbor-insights` MCP tool `project_affected` when MCP or Code Mode is available; in shell-only contexts use `harbor-insights affected` or `agent-map affected` as the CLI fallback (see [docs/AGENT_TOOLS.md](AGENT_TOOLS.md)).

CI publishes a `project-graph` artifact on pushes to `dev` when solution, project, source, app, test, sample, build or tool paths change. The artifact holds `project-graph.json` and `test-projects.json` and is retained for 14 days. Pull requests touching the tool, its docs or the workflow run the Go tests and generator for validation, without uploading a dev artifact.

Download the latest `dev` artifact with the helper:

```bash
go -C tools/agent-map run . fetch --out ~/.cache/harbor-insights
```

`fetch` stores the artifact under the user cache directory (`~/.cache/harbor-agent-map` on Linux) or `--out`. It downloads into a temporary staging directory without `--clobber` and copies `project-graph.json`/`test-projects.json` into the output directory only after the download succeeds, so it works with older `gh` versions and leaves existing files untouched on failure. The `gh` alternative is:

```bash
gh run list --workflow agent-map.yml --branch dev --status success --limit 1
gh run download <RUN_ID> --name project-graph --dir /tmp/opencode/harbor-agent-map
```

You can also generate the graph from the current checkout without CI:

```bash
go -C tools/agent-map run . generate --repo ../.. --out /tmp/opencode/harbor-agent-map
```

Both routes produce the same JSON schema. The local route reads the working tree and takes `generatedFrom` from `HEAD`.

## Query commands

Summary of counts, highest fan-in and fan-out projects, and test mappings:

```bash
go -C tools/agent-map run . stats --graph /tmp/opencode/harbor-agent-map/project-graph.json --top 10
```

Affected projects and tests for one changed file:

```bash
go -C tools/agent-map run . affected \
  --graph /tmp/opencode/harbor-agent-map/project-graph.json \
  --file src/Harbor.Abstractions/ZLinqDropInAssemblyAttribute.cs
```

Affected projects and tests for several changed files:

```bash
go -C tools/agent-map run . affected \
  --graph /tmp/opencode/harbor-agent-map/project-graph.json \
  --file src/Harbor.Abstractions/ZLinqDropInAssemblyAttribute.cs \
  --file tests/Harbor.Abstractions.Tests/Harbor.Abstractions.Tests.csproj
```

Pass every path with `--file`. A loop over a diff looks like this:

```bash
graph=/tmp/opencode/harbor-agent-map/project-graph.json
args=()
while IFS= read -r file; do
  [ -n "$file" ] && args+=(--file "$file")
done < <(git diff --name-only origin/dev...HEAD)
go -C tools/agent-map run . affected --graph "$graph" "${args[@]}"
```

`affected` maps each file to the project with the longest matching directory prefix, builds the reverse transitive reference closure from the owning project, and filters the tests list to that closure. The output includes `files` with the owner project and project file, `affectedProjects` with `name`, `path`, `dir`, `isTest` and `reason`, and `affectedTests` with `name`, `path`, `references` and `reason`. Cycles terminate.

## Schema

`project-graph.json` has this shape:

```json
{
  "version": 1,
  "generatedFrom": "<git-head-sha>",
  "projects": [
    {
      "name": "Harbor.X",
      "path": "src/Harbor.X/Harbor.X.csproj",
      "dir": "src/Harbor.X",
      "references": ["Harbor.Y"],
      "isTest": false,
      "fanIn": 0,
      "fanOut": 1
    }
  ],
  "tests": [
    {
      "name": "Harbor.X.Tests",
      "path": "tests/Harbor.X.Tests/Harbor.X.Tests.csproj",
      "references": ["Harbor.X"]
    }
  ],
  "stats": {
    "solutionProjects": 114,
    "projects": 116,
    "tests": 46,
    "unresolved": 0,
    "conditional": 80
  },
  "conservative": false,
  "unresolved": [],
  "conditional": [
    {
      "project": "Harbor.X",
      "reference": "Harbor.Arch.Analyzers",
      "source": "src/Directory.Build.props",
      "condition": "'$(MSBuildProjectName)' != 'Harbor.Arch.Analyzers'",
      "included": true
    }
  ],
  "skippedContrib": [
    {
      "project": "Harbor.Hosting",
      "reference": "Harbor.Tui.Spectre",
      "source": "src/Harbor.Hosting/Harbor.Hosting.csproj",
      "condition": "'$(HarborWithSpectreTui)' == 'true'",
      "reason": "contrib project skipped: contrib/tui/Harbor.Tui.Spectre/Harbor.Tui.Spectre.csproj"
    }
  ]
}
```

`test-projects.json` carries `version`, `generatedFrom` and `tests` only. Each `unresolved` entry has `project`, `reference`, `source` and `reason`. The schema is shared with the local insights MCP consumer; keep `version` and existing field names stable when adding fields.

## Conservative fallback

`affected` returns every project and every test with `fallback: true` and `fallbackReason` set when:

| Condition | Fallback reason |
|---|---|
| A changed file is outside every project directory | `unknown-file: <path>` |
| No file arguments were supplied | `no-files` |
| The graph lists unresolved references or sets `conservative: true` | `graph-has-unresolved-references` |
| The graph version is not 1 | `unsupported-graph-version:<n>` |
| The graph is empty or a project entry lacks name, path or directory | graph fallback generated from `--repo` when available |
| The graph JSON cannot be read or decoded | `graph-unparseable: ...`, with all projects regenerated from `--repo` |

A conservative answer is still a valid command result, so `affected` exits 0 and callers read `fallback` from the JSON. Bad arguments and I/O errors exit 2 with a message on stderr. `skippedContrib` entries do not trigger fallback because they are declared outside the product graph.

## Limits

This is a static parser, not an MSBuild evaluation. It does not evaluate NuGet imports, imported SDK targets, arbitrary property functions, or conditions beyond simple quoted equality and inequality. Unknown conditions include their edges conservatively and are recorded in `conditional`. A missing target or unresolved macro makes the graph conservative and forces full fallback until fixed.

Files outside project directories, including root `Directory.Build.props`, `Directory.Packages.props` and docs, map to no project and therefore fall back to every project. Tests that read the source tree, docs or fixtures directly, such as architecture scanners, are not modeled as extra edges; run the architecture suite after every project-reference change as required by [AGENTS.md](../AGENTS.md). The map selects projects and test projects, not individual test methods. `contrib/` projects are outside the graph. Artifacts reflect the last `dev` push, so regenerate locally for branch or uncommitted changes.

## Using the map before reading code

1. List the changed files with `git diff --name-only`.
2. Run `harbor-insights` MCP `project_affected` with the changed files when MCP/Code Mode is available, or `agent-map affected` / `harbor-insights affected` with one `--file` per changed path in shell-only contexts.
3. Start reading in the owning project directory and the affected test projects instead of scanning the whole tree.
4. Use `agent-map stats` to see which projects depend on a shared assembly before editing a contract or layer boundary.
5. Regenerate the graph when `Harbor.slnx`, project files or `Directory.Build.*` changed.

## Updating docs and entry points

New projects and tests are picked up from `Harbor.slnx` and project references; no generated JSON is committed. Update [TESTING.md](TESTING.md) and [AGENTS.md](../AGENTS.md) when test commands or canonical entry points change. If the JSON schema changes, bump `version` and update [tools/agent-map/README.md](../tools/agent-map/README.md), this page and the MCP consumer in the same change. Keep the module standard-library-only and run `go test ./...` and `go vet ./...` from `tools/agent-map`.
