# AGENTS.md — Guide for AI agents working on Harbor

Operational guide for AI agents. Code conventions live in [CLAUDE.md](CLAUDE.md); the layering matrix reference is [docs/ARCHITECTURE_LAYERS.md](docs/ARCHITECTURE_LAYERS.md).

## Agent tooling

Start with [docs/AGENT_TOOLS.md](docs/AGENT_TOOLS.md), the index of agent-facing
tools and exact commands: `harbor-insights` MCP tools for sessions, notes,
subagent traces, PR/CI status, worktrees, and affected projects; the project
map (`docs/AGENT_MAP.md`); worktree lifecycle (`tools/worktree-ops.sh`), CI
release binary install (`tools/install-harbor-ci.sh`), UI debug/gallery diff
and artifact capture (`docs/UI_DEBUG.md`, `docs/UI_ARTIFACTS.md`); tree and
docs gates (`harbor-gates`, `check-md-links`, `md-lint`); build-log/cache
helpers; and startup, memory, TUI, and load harnesses. Use those before
hand-rolling `gh`, `git`, or `rg` loops.

## Before you write code

Search the codebase before you write new code. Use `rg` and graft (`graft ask "<question>"`, `graft grep "<literal>"`) to find an existing helper, pattern, seam, or analogous implementation, and read the nearby code and tests first.

Follow the pattern the repository already uses. Do not build a parallel mechanism when one exists: `Result<T>` (CSharpFunctionalExtensions) for expected failures, strongly typed identifiers parsed with `TryCreate`, source-generated `JsonSerializerContext` or `Utf8JsonReader`/`Utf8JsonWriter` for JSON, existing factories, catalogs, registries and DI seams, and existing test helpers (`ScanRule`, `SharedSourceTreeSnapshot`, `SourceCommentStripper`/`SourceCommentBlanker` in architecture tests, TestKit helpers).

Design for SOLID, extensibility, and clean boundaries. Respect the requested `<ProjectReference>` direction and layering, and match existing contracts, formats, byte and encoding behavior, and error shapes exactly. Read the current contract and its tests before you change them.

Consult [docs/PATTERNS.md](docs/QUALITY_AND_GUARDS.md), [docs/ANTIPATTERNS.md](docs/QUALITY_AND_GUARDS.md), and the relevant architecture docs before you introduce a new abstraction. Make the smallest coherent change. No drive-by refactors. Short why-comments only; this is not permission to dump long comments.

## Find the affected projects first

Before reading many files, use the project map to find the owning project and the affected tests. See [docs/AGENT_MAP.md](docs/AGENT_MAP.md). Prefer the `harbor-insights` MCP tool `project_affected` when MCP or Code Mode is available; in shell-only contexts download the latest `project-graph` artifact from the `agent-map` workflow on `dev` with `go -C tools/agent-map run . fetch`, or generate a static graph locally with `go -C tools/agent-map run . generate --repo ../.. --out /tmp/opencode/harbor-agent-map`, then run `harbor-insights affected` or `go -C tools/agent-map run . affected --graph <project-graph.json> --file <path>`, repeating `--file` for each changed path, and start with the returned projects and test projects.

The map is a static Go parser over `Harbor.slnx`, `*.csproj` and `Directory.Build.*`. It needs no local `dotnet` build. The no local `dotnet` build rule below remains in force: CI is the only build and verification.

## Repo map

```
docs/ — 35 top-level docs (architecture, development, ci and gates, testing, evals, plugins, ui and design, operations, quality and guards, reference, roadmap, patterns in quality and guards, ...)
docs/specs/ — 20 design specification documents
providers/ — 13 JSON LLM provider configs (embedded via <EmbedProviders>)
tests/ — 47 test/bench projects, one directory each
src/ — product assemblies, every concern behind an interface
apps/ — Harbor.App.Cli, the CLI entry point and composition root
contrib/ — unmaintained, not compiled by CI
```
(`tests/` holds 49 directories: the 47 projects plus `fixtures/` and `Plugins/`, which are data.)

Avalonia desktop code (`Harbor.App.Avalonia`, `Harbor.Desktop.*`) is quarantined under `contrib/desktop-avalonia/` and is not part of the product build. `Harbor.Ui.Framework.*` and `src/Harbor.Logging` stay in `src/` as intentional seed assemblies. Dated records stay dated: `docs/adr/`, `docs/specs/`, `docs/.kilo-docs/` and `docs/audit-archive/` are snapshots, not current guidance.

## Layers

Dependency direction is inward only. The enforced source of truth is `FullLayerMatrixTests.Matrix` in `tests/Harbor.Architecture.Tests`; [ARCHITECTURE_LAYERS.md](docs/ARCHITECTURE_LAYERS.md) §2 is the prose matrix. Check §2 before adding any `<ProjectReference>`.

| Layer | Projects |
|---|---|
| **Domain** | `Harbor.Abstractions` (+ `.Contracts`), `Harbor.Diagnostics.Abstractions`, `Harbor.Extensions`, `Harbor.Ipc.Abstractions`, `Harbor.Ui.Framework.Abstractions` |
| **Application** | `Harbor.Application`, `Harbor.Registries`, `Harbor.Plugins.Abstractions`, `Harbor.AgentRuntime`, `Harbor.SessionContext`, `Harbor.ChangeTracking`, `Harbor.Hooks`, `Harbor.Permissions`, `Harbor.Onboarding`, `Harbor.PolicyConfig` |
| **Infrastructure** | `Harbor.Storage.{Jsonl,Memory,Sqlite}`, `Harbor.Providers.{Anthropic,OpenAI,Ollama,OpenAiCompatible,Shared}`, `Harbor.Tools.Builtin`, `Harbor.Logging`, `Harbor.Telemetry.*`, `Harbor.Transport.Remote`, `Harbor.Lsp`, `Harbor.Terminal.Pty`, `Harbor.Ipc.{Client,InProcess,Server}`, `Harbor.Plugins.{Compilation,Hosting,Instantiation,Registration,Runtime,Storage}` |
| **Presentation** | `Harbor.Ui.Framework` (+ `.State`, `.ViewModels`, `.Projection`, `.Rendering`, `.Services`, `.Sessions`), `Harbor.DesignSystem`, `Harbor.Terminal.Abstractions`, `Harbor.Tui.{AnsiPlain,CellForge,CellForge.Syntax,CellForge.Prompts,CellForge.Primitives,Notifications}` |
| **Composition Root** | `apps/Harbor.App.Cli`, `Harbor.Hosting`, `Harbor.Plugins.Host` |

## Before you start

- Work only in the worktree and branch you were assigned. Never edit the main checkout from a spawned stream, and never push or open a PR unless told to.
- Read [CLAUDE.md](CLAUDE.md) for conventions and [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md) for the workflow before changing code.
- `Harbor.Abstractions` is a frozen contract. Do not add dependencies to it; the compiled contract gate enforces the census.

## UI debug and visual QA

Do not poke the interactive TUI by hand for visual QA. Render every changed or
affected screen, state, panel, modal, settings category, layout, theme, size and
interaction flow with the headless gallery first, then inspect the PNG
screenshots and contact sheets:

```bash
harbor ui-debug --list                              # scenarios, groups, matrix
harbor ui-debug --all --out /tmp/harbor-ui-debug    # full matrix bundle
harbor ui-debug --group panels --out /tmp/ui-panels # one group
harbor ui-debug --scenario 'panel-*' --out /tmp/ui  # one id or glob
harbor ui-debug --validate                          # matrix + render check, no output
```

The tool is also spelled `harbor ui` or `harbor ui debug`. Outputs under
`--out`: `manifest.json`, `index.html`, `frames/<id>.jsonl|.txt|.ansi`,
`screenshots/<id>-fNN.png`, `contact-sheets/<group>-NN.png`. The manifest is
deterministic and carries coverage tags plus validation errors; `--all` and
`--validate` fail on matrix gaps, duplicate ids, zero-frame scenarios or render
failures. See [docs/UI_DEBUG.md](docs/UI_DEBUG.md) for the full matrix, JSON
scenario fields, new panel/overlay ops and adding scenarios/tests.

Add or adjust scenarios in `apps/Harbor.App.Cli/Commands/UiDebugGallery.cs`
with dimension tags (`theme:`, `size:`, `shell:`, `panel:`, `settings:`,
`welcome-scene:`, `welcome-backdrop:`, `welcome-effects:`,
`mascot-candidate:`, `mascot-state:`, `palette:`, `overlay:`,
`panels-placement:`, `regression:`, `flow:`), keep `UiDebugGallery.Validate`
updated, and cover them in `tests/Harbor.App.Cli.Tests/UiDebugGalleryTests.cs`.
Panel scenarios are generated from `CellForgePanelRegistry`, so they follow
registry removals automatically.

Real-terminal evidence and the PR sticky comment still come from the CI
`ui-artifacts` job (display name `ui artifacts`, Ghostty under Xvfb/tmux). It
validates `shots/*.png`, `index.html`, `results.json` and the scripted tmux
assertions on every UI-changing PR. Reproduce locally with
`tools/ui-artifacts/capture.sh --cli <binary> --out <dir>` or
`tools/ui-artifacts/ui-gallery.sh --cli <binary> --out <dir>`. Copy the
`UI artifacts: <run-url> (present | missing: reason)` line into the final
answer and PR. See [docs/UI_ARTIFACTS.md](docs/UI_ARTIFACTS.md).

## Build and verify

There are no local builds. Verification runs in CI only: no local `dotnet build`, `restore`, `test`, `run` or `publish`. Commits from agent streams use `git commit --no-verify`.

Tests run per project as plain executables, exactly as CI runs them:

```bash
dotnet run --project tests/<Project> -c Release --no-build -- --minimum-expected-tests 1
```

Never use `dotnet test`. After every project-reference change, also run `tests/Harbor.Architecture.Tests` once. Docs-only changes are gated by the docs workflow (`check-md-links` and `md-lint`), not by the .NET build.

## Rules

- Expected failures return `Result<T>`. Never read `.Value` without checking `IsSuccess`, and never throw for a failure the caller can handle.
- The core is NativeAOT-ready. No reflection or dynamic code in `src/` or `apps/`, except `src/Harbor.Plugins.*`, which loads plugin code by design. No `Newtonsoft.Json`, no EF Core, no `Spectre.Console.Cli`, no xUnit or NUnit (TUnit only).
- Every `ITool` declares `SafetyProfile` (`Path()`, `Command()` or `Opaque`); permission safety policies are derived from those declarations. The `notebook` and `mcp` tools declare `Path()` so the traversal guard covers them; MCP adapters declare `Opaque`.
- Tool parameter schemas are pinned in `src/Harbor.Tools.Builtin/Schemas/tool-schemas.sha256.json`. A schema change updates the pin in the same commit (`harbor-gates codemod-tool-schemas --write-pin`); the schema-pin gate fails otherwise.
- Public API surfaces are frozen by a Roslyn analyzer in the build. Do not change them casually.
- `ITuiPlugin` is a closed seam (#564): it is dispatched and collects nothing, so `RegisterTui` is never called. Use `ITuiPanelPlugin` for a plugin panel; in-tree views register in the renderer that paints them.
- Never weaken a CI gate floor in the same diff as the change the floor polices.
- Markdown is LF, UTF-8 without BOM, one trailing newline, ATX headings. Internal links must resolve; dated snapshots are not rewritten to look current.

## Performance profiling

Use existing tools before writing a new one:

- In-process renderer, allocation, input-latency and perf-gate contracts live in `tests/Harbor.Tui.PerfTests`; see `docs/BENCHMARKS.md` §4.6 for the `[interactive-perf]` report format.
- Real-PTY idle TUI measurement is `tools/ui-perf/ui_perf.py --binary <artifact> --duration <seconds>`; it reports CPU, RSS/HWM, PTY bytes, frame markers and Kitty APC counts against an installed binary or CI artifact without a local build. See `tools/ui-perf/README.md` for flags and limitations.
- Startup/RSS: `tools/startup-budget.sh`; spawn-to-first-frame: `tools/measure-tui-ttff.sh`; daemon/attach memory and heap dumps: `tools/acceptance/{measure-memory,dump-heap}.sh`; offline load: `tools/load/`; dev diagnostics builds and `dotnet-trace`/`dotnet-dump` recipes: `docs/DEVELOPMENT.md` §Dev diagnostics and profiling.

## Common tasks

### Add a builtin tool

1. Add the tool class under `src/Harbor.Tools.Builtin/Tools/`, declaring `SafetyProfile` and `ParameterSchema`.
2. Register it in `CreateToolRegistry` in `src/Harbor.Hosting/Modules/ToolsCatalog.cs`.
3. Add its permission rule to `PermissionRuleset.Default`.
4. Add tests in `tests/Harbor.Tools.Builtin.Tests` and update the schema pin if the schema is new.

A new JSON-only provider is one file under `providers/`; a new builtin agent is a factory in `AgentDefinition` plus one registration line. See [docs/EXAMPLES.md](docs/EXAMPLES.md) and [docs/TOOLS_CATALOG.md](docs/REFERENCE.md).

## Env var quick reference

| Provider | Env var |
|---|---|
| `kilocode` | `KILO_API_KEY` |
| `anthropic` | `ANTHROPIC_API_KEY` |
| `openai` | `OPENAI_API_KEY` |
| `openrouter` | `OPENROUTER_API_KEY` |
| `deepseek` | `DEEPSEEK_API_KEY` |
| `groq` | `GROQ_API_KEY` |
| `mistral` | `MISTRAL_API_KEY` |
| `xai` | `XAI_API_KEY` |
| `together` | `TOGETHER_API_KEY` |
| `fireworks` | `FIREWORKS_API_KEY` |
| `cerebras` | `CEREBRAS_API_KEY` |
| `ollama`, `vllm` (local) | (none) |

Kilocode uses `KILO_API_KEY`, not `KILOCODE_API_KEY`.

## E2E testing

The free model is `kilocode/tencent/hy3:free` — no credit card required, and it is the provider's declared `defaultModel` in `providers/kilocode.json`. The **E2E-verified** provider is **Kilocode** with the free `tencent/hy3:free` model at $0 cost. Note the live evals profile deliberately differs; see [docs/EVALS.md](docs/TESTING.md).

```bash
export KILO_API_KEY=klo_xxxxxxxxxxxxxxxxxxxxxx
export HARBOR_MODEL=kilocode/tencent/hy3:free
export HARBOR_TUI=plain
dotnet run --project apps/Harbor.App.Cli -- ask "Print hello world in 3 languages"
```

Expected output ends with a status line readers diff against a real run:

```
status: kilocode/tencent/hy3:free | agent: code | $0.0000 | 142↑ 87↓ | idle
```

## What NOT to do

- Do not run local `dotnet build`, `restore`, `test`, `run`, or `publish` to "verify" a change; CI is the verification. Tree and docs gates (`harbor-gates check-md-links`, `md-lint`, `all`), Go tooling under `tools/`, and Python helpers need no .NET SDK and can run locally.
- Do not use `dotnet test`, `Newtonsoft.Json`, EF Core, `Spectre.Console.Cli`, xUnit or NUnit.
- Do not add a tool without `SafetyProfile`, a permission rule and tests, or change a schema without updating the pin.
- Do not add a `<ProjectReference>` without checking the layer matrix in `docs/ARCHITECTURE_LAYERS.md` §2.
- Do not teach `ITuiPlugin` as a way to add a view, and do not add code to `contrib/` expecting CI to compile it.
- Do not rewrite dated records (`docs/adr/`, `docs/specs/`, `docs/.kilo-docs/`, `docs/audit-archive/`, `CHANGELOG.md`) to match today's tree.
