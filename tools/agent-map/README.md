# agent-map

Static project and test graph helper for Harbor. The module uses the Go standard library only and never runs `dotnet`.

The generator parses `Harbor.slnx`, every reachable `*.csproj`, and the nearest `Directory.Build.props` and `Directory.Build.targets` files with local `<Import>` chains. It resolves relative paths, backslash paths, simple macros such as `$(MSBuildThisFileDirectory)` and `$(MSBuildProjectName)`, and simple quoted `==` and `!=` conditions. It does not evaluate MSBuild targets, properties from arbitrary files, or NuGet imports.

## Commands

Run from the repository root:

```bash
go -C tools/agent-map vet ./...
go -C tools/agent-map test ./...
go -C tools/agent-map run . generate --repo ../.. --out /tmp/opencode/harbor-agent-map
go -C tools/agent-map run . stats --graph /tmp/opencode/harbor-agent-map/project-graph.json --top 10
go -C tools/agent-map run . affected --graph /tmp/opencode/harbor-agent-map/project-graph.json --file src/Harbor.Abstractions/ZLinqDropInAssemblyAttribute.cs
go -C tools/agent-map run . fetch
```

`generate` writes `project-graph.json` and `test-projects.json`. The checked-in tree stays clean because generated JSON is produced only in CI or a temp directory.

`affected` accepts repeated `--file` flags. Unknown files, empty input, unresolved graph references, unsupported graph versions, and unreadable project fields return every project and test with `fallback: true` and an explicit `fallbackReason`. Exit code 0 means a result was written, including a conservative fallback result. Exit code 2 means a usage, I/O, or graph load error.

`stats` prints graph counts, top fan-in and fan-out projects, and the test mapping. `show` is an alias.

`fetch` asks `gh` for the latest successful `agent-map.yml` run on `dev` and downloads the `project-graph` artifact into the user cache directory (`~/.cache/harbor-agent-map` on Linux) or `--out`. It downloads into a staging temp directory without `--clobber` and replaces `project-graph.json` and `test-projects.json` only after the download succeeds, so it works with `gh` versions that lack `--clobber` and keeps existing files untouched on failure. It needs an authenticated `gh` CLI and no secrets in the repo. The manual alternative is:

```bash
gh run list --workflow agent-map.yml --branch dev --status success --limit 1
gh run download <RUN_ID> --name project-graph --dir /tmp/opencode/harbor-agent-map
```

## Schema

`project-graph.json`:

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
  "conditional": [],
  "skippedContrib": []
}
```

`test-projects.json` is the same envelope with `version`, `generatedFrom`, and `tests`.

`isTest` is true for projects under `tests/` or projects whose csproj sets an unconditional `IsTestProject` to `true`. On `dev` at `761910b8`, the graph has 116 projects from 114 solution rows plus the referenced-only projects, and 46 test-tree projects.

`unresolved` lists references whose target is missing or outside the repository, or whose macro did not resolve. A non-empty `unresolved` list sets `conservative: true`. `conditional` records every evaluated project reference condition and whether the edge was included. `skippedContrib` records references to projects under `contrib/`, which are excluded from the graph. Skipped contrib references do not force fallback because the product and test graph does not include `contrib/`.

`affected` output:

```json
{
  "version": 1,
  "generatedFrom": "<git-head-sha>",
  "fallback": false,
  "files": [
    {
      "file": "src/Harbor.X/File.cs",
      "project": "Harbor.X",
      "path": "src/Harbor.X/Harbor.X.csproj",
      "reason": "owner"
    }
  ],
  "affectedProjects": [
    {
      "name": "Harbor.X",
      "path": "src/Harbor.X/Harbor.X.csproj",
      "dir": "src/Harbor.X",
      "isTest": false,
      "reason": "changed file: src/Harbor.X/File.cs"
    }
  ],
  "affectedTests": []
}
```

## How affected selection works

1. Normalize each changed path relative to the repository.
2. Map the file to the project with the longest matching directory prefix.
3. Build the reverse reference graph and walk it transitively from the owning project.
4. Return the affected projects sorted by name and the affected tests whose names are in that set.

The walk tolerates cycles. Missing graph data never produces a narrow answer: the command returns every project and test and names the fallback reason.

## Tests

`go test ./...` covers solution and csproj parsing, macro and condition handling, referenced-only project closure, deterministic output, contrib skipping, cycles, longest-prefix mapping, multiple files, unknown-file fallback, empty input, unresolved graph fallback, malformed graph fallback, and the stats summary.
