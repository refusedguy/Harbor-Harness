# CLAUDE.md — Code conventions for Harbor

Conventions only. Operational rules (worktrees, CI verification, layer table, E2E) live in [AGENTS.md](AGENTS.md); architecture reference is [docs/ARCHITECTURE_LAYERS.md](docs/ARCHITECTURE_LAYERS.md).

## Conventions

- Search for an existing helper, pattern, seam, or analogous implementation before you write new code, and follow it instead of inventing a parallel one. See "Before you write code" in [AGENTS.md](AGENTS.md).
- Types are PascalCase, interfaces carry an `I` prefix, immutable data uses `record`. Identifiers are strongly typed (`SessionId`, `ProviderId`, `ToolName`, `AgentName`); parse them with their `TryCreate` helpers instead of comparing raw strings.
- Registries are frozen dictionaries built once at composition. Concrete implementations are constructed only in the composition root (`apps/Harbor.App.Cli/Hosting/` and `src/Harbor.Hosting/Modules/`); everything else takes interfaces.
- Layering is inward-only: Domain references no Harbor project, Application references Domain, Infrastructure references Domain, Presentation references Domain plus Presentation siblings. The table is in [AGENTS.md](AGENTS.md); never widen a reference without checking the matrix there.
- Comments are short and state why, never a reasoning trace. Long analysis belongs in the commit message or the PR body, not above the code.
- Hot paths (streaming, rendering, per-token work) avoid allocations: pooled buffers over fresh `StringBuilder`s, indexed loops over LINQ, no per-line `JsonDocument`. Measure before optimizing a cold path, and quote numbers only from [docs/BENCHMARKS.md](docs/BENCHMARKS.md).

## Git and diffs

- Smallest diff that solves the problem. No drive-by refactors, renames or formatting sweeps in a fix.
- Conventional commit subjects. Agent-stream commits use `git commit --no-verify`; CI remains the verification for every commit.
- Never weaken, skip or delete a test to make a run green without naming the duplication or defect that made it obsolete.

## Result and errors

- Expected failures return `Result<T>` (CSharpFunctionalExtensions). Check `IsSuccess` before touching `Value`; `Value` on a failure throws.
- Do not throw exceptions for expected failures: missing files, invalid arguments, denied permissions and provider errors are `Result.Failure` values the caller handles.
- Async code propagates `CancellationToken`, never blocks with `.Result` or `.Wait()`, and never fire-and-forgets without observing faults.

## JSON and AOT

- `System.Text.Json` only. No `Newtonsoft.Json` anywhere, including tests and samples.
- Hot paths use `Utf8JsonReader`/`Utf8JsonWriter` or a source-generated `JsonSerializerContext`; do not serialize through reflection over `Dictionary<string, object?>`. The core must stay NativeAOT-ready.
- No reflection emit, `Assembly.Load` or dynamic code in `src/` or `apps/`. The only exception is `src/Harbor.Plugins.*`, whose job is loading plugin code. No EF Core and no `Spectre.Console.Cli`.

## Tools

- Every `ITool` declares `SafetyProfile`. `Path()` puts the argument under the path-traversal guard, `Command()` under the destructive-command deny, and `Opaque` opts out explicitly. Permission safety policies are derived from these declarations, so declaring `Opaque` for a path-taking tool reopens the traversal hole. The `notebook` and `mcp` tools declare `Path()` for exactly this reason; MCP adapters declare `Opaque` because their arguments are provider-defined.
- A new builtin tool also needs a `PermissionRuleset.Default` rule and tests. Parameter schemas are pinned in `src/Harbor.Tools.Builtin/Schemas/tool-schemas.sha256.json`; update the pin in the same commit as any schema change.
- Public API surfaces are frozen by a Roslyn analyzer in the build. Treat a public-surface change as deliberate: update the baseline in the same commit and say why.

## TUI and plugins

- `ITuiPlugin` is a closed seam (#564): the host dispatches the marker and stores nothing, so `RegisterTui` has no caller and a plugin view is never painted. For a plugin panel, implement `ITuiPanelPlugin`.
- In-tree views are `ITuiViewModel` plus a view registered in the renderer that paints it. UI code receives agent state only as `AgentEvent`s over `IEventBus`; renderers never reference Application or Registries.
- The canonical interactive renderer is CellForge (`HARBOR_TUI=cellforge`); ANSI-streaming and plain pipes use AnsiPlain. `contrib/` shells are unmaintained and out of the build.
- Renderer state is a projection of `AgentEvent`s, never a second call path into the agent. New shell features go into state and a reducer first, then the view that paints the state.

## Tests and docs

- TUnit only. Tests run per project as plain executables via CI (`--minimum-expected-tests 1`); never `dotnet test`. Assert observable behavior, not internals.
- Markdown is LF, UTF-8 without BOM, exactly one trailing newline, ATX headings with one space. Internal links and anchors must resolve; the docs workflow checks both.
- Dated material (`docs/adr/`, `docs/specs/`, `docs/.kilo-docs/`, `docs/audit-archive/`, `CHANGELOG.md`) records the past. Do not rewrite it to match the current tree.
- `llms.txt` and `llms-full.txt` are generated by `tools/gen-llms.go`. Never edit them by hand; regenerate after renaming a canonical document.

## Code review checklist

- Layer direction respected; any new `<ProjectReference>` checked against the matrix in [AGENTS.md](AGENTS.md).
- No `.Value` without `IsSuccess`; no exceptions for expected failures; cancellation propagated.
- Tools declare `SafetyProfile`, have a permission rule and tests, and schema changes update the golden pin.
- No banned APIs: no Newtonsoft, EF Core, `Spectre.Console.Cli`, xUnit/NUnit, or reflection/dynamic code outside `Harbor.Plugins.*`.
- Tests added or updated, targeting the affected test project; architecture suite noted for reference changes.
- Docs links resolve, counts in root docs still match the tree, and no gate floor was weakened in the same diff.
