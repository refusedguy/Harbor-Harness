# Harbor

> Modular .NET 10 AI coding agent harness — multiple providers, storages, TUIs, plugin hosting, MCP support, performance-first.

[![.NET](https://img.shields.io/badge/.NET-10.0-blue)]()
[![License](https://img.shields.io/badge/license-MIT-green)]()
[![Providers](https://img.shields.io/badge/providers-13%20JSON%20configs-blue)]()
[![Plugins](https://img.shields.io/badge/plugins-4%20samples-orange)]()

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/brand/harbor-beacon-pulse-hero-dark.png">
    <source media="(prefers-color-scheme: light)" srcset="assets/brand/harbor-beacon-pulse-hero-light.png">
    <img src="assets/brand/harbor-beacon-pulse-hero-dark.png" alt="Harbor Beacon Pulse logo" width="520">
  </picture>
</p>

Harbor is a from-scratch reimagining of AI coding agents (kilocode, opencode, pi-agent, crush) built on .NET 10. The goal: maximum modularity (every concern behind an interface, swappable via DI), NativeAOT-readiness for the core, and performance-first engineering — without the 1GB+ RAM footprint of Node.js equivalents.

<p align="center">
  <img src="assets/demo/hero-compressed.gif" alt="Harbor W16 shell — animated welcome stage with mascot transitions to the workspace shell with sidebar, context rail, tabs, streaming markdown, tool card and approval gate (deterministic storyboard, no API keys)" width="100%">
</p>

## Demo

The GIFs are recorded from the real **CellForge** W16 shell through the production widgets (welcome stage, sessions sidebar, context rail, tabs, composer, panels, command palette, settings, overlays, streaming timeline, tool cards and approval gates). Each tape runs a deterministic storyboard (`demo/storyboards.py`) through `harbor ui-debug --present` using the mock `demo/harbor-1` model — no LLM, no API keys, no network. The animation is captured frame by frame at 30 fps with real motion instead of held duplicate screens:

| | |
|---|---|
| ![W16 shell streaming markdown with docked Diff Preview panel](assets/demo/markdown-compressed.gif) | ![W16 shell permission approval gate for bash](assets/demo/approval-compressed.gif) |
| *Real W16 shell: streaming markdown, table, code block and docked Diff Preview panel* | *Real W16 shell: bash tool card, permission gate and test result* |
| ![W16 shell top strip with tabs, Ctrl+P palette, settings, Diagnostics panel and overlays](assets/demo/plain-compressed.gif) | |
| *Real W16 shell: top strip with tabs, context rail, grouped Ctrl+P palette, Settings, full-page Diagnostics panel, context breakdown and model picker* | |

Reproduce locally:

```bash
dotnet build apps/Harbor.App.Cli -c Release
demo/prepare-storyboards.sh  # generate scenarios + exact frame schedules
vhs demo/hero.tape           # requires vhs (charmbracelet) — one GIF per demo/*.tape
# or record, normalize and report all four:
tools/regen-demo.sh
# watch the legacy scripted line/agent demo directly:
dotnet run --project apps/Harbor.App.Cli -- --demo
```

CI regenerates the GIFs on TUI and demo-input changes (`.github/workflows/demo.yml`). The workflow-owned `demo-gifs/regenerate` branch carries the regenerated assets; when GitHub Actions cannot open the PR itself, run `tools/open-demo-gifs-pr.sh` with a maintainer token.

## Key features

- **LLM providers** — 4 native clients + 13 JSON-config providers:
  - Native: `Anthropic` (cache_control, extended thinking), `OpenAI` (Chat Completions + Responses API), `Ollama` (local NDJSON), `OpenAiCompatible` (generic adapter)
  - JSON configs: `anthropic`, `kilocode` (with **FREE** models), `deepseek`, `groq`, `mistral`, `xai`, `together`, `fireworks`, `cerebras`, `openrouter`, `vllm`, `ollama` presets in [`providers/*.json`](./providers/) — the very same files the onboarding picker, `/providers` and `/auth set` read, so adding one is the whole change
- **Storage backends**: `Jsonl` (default, zero native deps), `Memory` (tests), `Sqlite` — switched via `HARBOR_STORAGE`
- **Terminal UIs**:
  - `Harbor.Tui.CellForge` — the canonical fullscreen render path: own raw-mode input pipeline (kitty keyboard protocol, SGR mouse 1000/1002/1006, bracketed paste), cell-grid diff renderer (`DiffEngine`), zero-allocation steady-state budgets, virtualized chat timeline with streaming markdown and unified-diff blocks, and a responsive interactive shell (Left/Top/Rail/Off sidebar presets, resizable left rail, collapsible right context sidebar with session/model/tokens/files/LSP/MCP, docked mascot with footer fallback, strict `/` Prompt/Session vs `Ctrl+P` Workspace/App split, unified `/model` picker, masked `/providers` auth modal, `/sessions` picker, and `IPanelRegistry` panels; custom sharp-cell rail icons, tab close/right-click menus, and resizable left/right panel docks). See [Operations](./docs/OPERATIONS.md#interactive-shell-cellforge).
  - `AnsiTuiRenderer` / `PlainTuiRenderer` — classic streaming/plain-text renderers
  - Additional interactive renderers (`Spectre.Tui` shell, `Fullscreen`, `Terminal.Gui`, `Termina`, `RazorConsole`) physically live in [`contrib/tui/`](./contrib/tui) but are compiled into the default CLI build
  - `Notifications` renderer (desktop OS notifications), Avalonia desktop app (`apps/Harbor.App.Avalonia`)
  - The SharpConsoleUI renderer (`Harbor.Tui.NickConsoleEx`) is **not** part of the product any more. It and the vendored `nickprotop/ConsoleEx` submodule moved to [`contrib/`](./contrib) (unmaintained, not built by CI, not published). `HARBOR_TUI=nickconsoleex` selects nothing. See [ADR-019](./docs/adr/ADR-019-vendored-sharpconsoleui-renderer-leaves-the-product.md).
- **Harbor mascots** — five built-in 3D candidates with `Portopus` as the default, selectable `mix` (default), `cel`, and `balatro` art styles, a Welcome Stage with water and backdrop controls, and custom SDF or pixel packs in [`samples/mascots/`](./samples/mascots/)
- **25 builtin tools** under [`src/Harbor.Tools.Builtin`](./src/Harbor.Tools.Builtin): `read`, `write`, `edit`, `bash`, `glob`, `grep`, `ls`, `skill`, `patch`, `notebook`, `tree`, `lsp`, `task` (sub-agent delegation), `webfetch`, `ripgrep`, `mcp` (plus `read_mcp_resource`, `mcp_prompt`, `session_read`, `session_steer`, `harbor_inspect`, `plugin_manager` — plugin management with a per-change approval gate, `goal` — the agent's verdict on the session's goal, `ask_user_question` — the model asks the human a structured question, `spill_read` — read back a tool output that did not fit the context)
- **MCP support** — Model Context Protocol servers over stdio in an out-of-process host: registry, JSON-RPC transport, argv parsing, source-generated serialization ([AOT-safe](./docs/DEVELOPMENT.md)); a single `mcp` tool surface maps any configured server's tools into the agent; server instructions are aggregated into the system prompt
- **Sub-agents** — builtin agents `code`, `plan`, `explore` (own permissions per `PermissionRuleset`); the `task` tool delegates to child agents through `IAgentRegistry`
- **Plugin hosting** — layered architecture instead of one monolithic loader: `Harbor.Plugins.{Abstractions,Compilation,Instantiation,Registration,Hosting,Runtime,Host,Storage}`; CS-source plugins are compiled in-memory by Roslyn at startup (drop a `.cs` into `~/.harbor/plugins/`)
- **Event bus** — typed `IEventBus` pub/sub decoupling: renderers, loggers, plugins subscribe to `AgentEvent`s only, never call Core directly
- **Permissions** — `allow | ask | deny` per tool per glob, plus granular tool categories (`read/write/network/exec/mcp`) and per-agent rulesets
- **Compaction** — anchored-summary context compaction when the model's context window fills up
- **Remote/daemon mode** — headless IPC server (`harbor headless`, `harbor daemon start`) with pairing codes + terminal QR rendering; remote transport project `Harbor.Transport.Remote`
- **Telemetry** — `Harbor.Telemetry.Core` + OTLP exporter
- **Railway Oriented Programming** — `Result<T>` everywhere (`CSharpFunctionalExtensions`); exceptions reserved for truly exceptional failures
- **Performance techniques** — `FrozenDictionary` registries, `ArrayPool<T>`, `StringBuilderPool`, `Channel<T>` streaming, manual `for` loops on hot paths, zero `unsafe`
- **TUnit tests** — source-generated test discovery across 37 test projects under [`tests/`](./tests)

## Quick start

### Install from a release (no .NET needed)

Every `v*` tag ships self-contained NativeAOT binaries on the repo's [GitHub Releases](https://github.com/refusedguy/Harbor-Harness/releases) — no .NET SDK or runtime is required. Each archive contains the `Harbor.App.Cli` binary (`Harbor.App.Cli.exe` on Windows) plus the bundled `providers/` directory it reads at startup; `SHA256SUMS.txt` holds the checksums of all assets.

| Asset | Platform |
|---|---|
| `harbor-linux-x64.tar.gz` | Linux x64 (built on ubuntu-latest — runs on glibc of the same era or newer) |
| `harbor-win-x64.zip` | Windows x64 |
| `harbor-win-arm64.zip` | Windows ARM64 |
| `harbor-osx-x64.tar.gz` | macOS Intel |
| `harbor-osx-arm64.tar.gz` | macOS Apple Silicon |

Linux / macOS one-liner (detects the RID, verifies the download against
`SHA256SUMS.txt`, installs into `/usr/local/lib/harbor` plus a
`/usr/local/bin/harbor` shim; `--prefix ~/.local` for a rootless install,
`--tag v0.8.0` to pin a release):

```bash
curl -fsSL https://raw.githubusercontent.com/refusedguy/Harbor-Harness/dev/dist/install.sh | sh
```

The same script installs, updates, and uninstalls. The installer keeps a
copy of itself at `<install>/lib/harbor/install.sh` and the release archive
ships `install.sh` beside the binary:

```bash
# update in place: verify, stage, stop harbor.service when active, swap with
# backup/rollback, smoke-test, restart the service; ~/.harbor is preserved
sh ~/.local/lib/harbor/install.sh --update

# uninstall: remove the install dir, owned shim and owned harbor.service user
# unit; keep ~/.harbor unless --purge is passed
sh ~/.local/lib/harbor/install.sh --uninstall
sh ~/.local/lib/harbor/install.sh --uninstall --purge
```

`--prefix DIR` and `--install-dir DIR` select the target; update and
uninstall auto-detect `~/.local/lib/harbor` then `/usr/local/lib/harbor`
when neither is passed. `--no-service` skips systemctl, and `--preserve-pid
PID` keeps the calling process alive during an update (the app passes its
own pid).

Harbor checks GitHub Releases in the background on startup and compares the
latest tag with the running version, selecting `harbor-<rid>.tar.gz` (or
`.zip` on Windows). Ctrl+P → **About** shows the version, author, license,
repository/releases links, install path, platform/RID, update state, last
check, latest version, errors, and Check now / Install actions. When a newer
release has a matching asset and the install directory is writable, Harbor
runs the installed `install.sh --update` (or `install.ps1 -Update` on
Windows) automatically, so the service is stopped, files replaced and the
service restarted without manual steps; the open TUI keeps running and uses
the new version on its next start. An available update also shows as
`↑ Update available vX.Y.Z` at the bottom of the expanded left sidebar and
as a pinned bottom-left `↑` glyph on the 5-column rail; clicking either (or
pressing Enter on the sidebar row) opens About. Updates are non-fatal when
offline or blocked; About reports the reason.

Knobs: `HARBOR_UPDATE_DISABLED=1` disables automatic check and apply (manual
Check now still works), `HARBOR_UPDATE_AUTO_APPLY=0` keeps checking but
requires the About Install action, `HARBOR_UPDATE_API` overrides the latest
release JSON URL, `HARBOR_INSTALL_DIR` sets the install root, and
`HARBOR_UPDATE_SCRIPT` overrides the install script path.

Manual install, Linux x64:

```bash
mkdir -p ~/harbor && cd ~/harbor
curl -L https://github.com/refusedguy/Harbor-Harness/releases/latest/download/harbor-linux-x64.tar.gz -o harbor.tar.gz
tar -xzf harbor.tar.gz
./Harbor.App.Cli --version

export KILO_API_KEY=klo_...   # or your provider's key — see below
./Harbor.App.Cli
```

> **macOS Gatekeeper**: release binaries are unsigned and not notarized, so
> macOS may block the first run with an "unidentified developer" dialog.
> Either right-click `Harbor.App.Cli` in Finder and choose **Open** once, or
> clear the quarantine attribute from a terminal (adjust the path to your
> install prefix; `/usr/local` is the `install.sh` default):
>
> ```bash
> xattr -d com.apple.quarantine /usr/local/lib/harbor/Harbor.App.Cli
> ```

Windows, PowerShell (5.1 or 7; detects `win-x64`/`win-arm64`, verifies the
download against `SHA256SUMS.txt`, installs into
`%LOCALAPPDATA%\Programs\Harbor` with a `harbor.cmd` shim, and adds that
directory to the User PATH — no administrator rights needed):

```powershell
irm https://raw.githubusercontent.com/refusedguy/Harbor-Harness/dev/dist/install.ps1 | iex
```

Pinned release or custom options (`-Tag`, `-InstallDir`, `-NoPath`): save
the script first, then run it — open a new terminal afterwards so the PATH
change applies:

```powershell
Invoke-WebRequest https://raw.githubusercontent.com/refusedguy/Harbor-Harness/dev/dist/install.ps1 -OutFile .\install.ps1
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Tag v0.8.0

# update an existing install in place (rolls back on failure)
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Update

# uninstall the install dir, shim and User PATH entry; keep %USERPROFILE%\.harbor
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Uninstall
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Uninstall -Purge
```

Manual Windows install: download `harbor-win-x64.zip` (or `harbor-win-arm64.zip`),
extract it, and run `Harbor.App.Cli.exe` from that directory.

> **Not shipped**: `linux-arm64` / `linux-musl-x64` binaries — NativeAOT cross-compilation for both needs toolchains the GitHub runners do not provide (reasoning is in `.github/workflows/release.yml`); build from source instead.

### Build from source

```bash
# Install .NET 10, then:
git clone https://github.com/refusedguy/Harbor-Harness.git
cd Harbor-Harness
dotnet build
# The repo's only submodule is contrib/external/ConsoleEx — the vendored
# SharpConsoleUI tree, which is not part of the product any more (ADR-019).
# A plain clone builds Harbor; fetch it only if you want to work on that
# renderer yourself:
# git submodule update --init --recursive

# Option A — Kilocode free model (recommended, no credit card)
export KILO_API_KEY=klo_...
export HARBOR_MODEL=kilocode/tencent/hy3:free

# Option B — Anthropic
export ANTHROPIC_API_KEY=sk-ant-...

# Option C — OpenRouter (200+ models)
export OPENROUTER_API_KEY=sk-or-...

# Interactive REPL (Spectre.Tui shell by default)
dotnet run --project apps/Harbor.App.Cli

# One-shot ask
dotnet run --project apps/Harbor.App.Cli -- ask "What is 2+2?"

# CellForge — the canonical interactive cell-diff renderer (opt-in)
HARBOR_TUI=cellforge dotnet run --project apps/Harbor.App.Cli

# Desktop GUI
dotnet run --project apps/Harbor.App.Avalonia
```

CLI verbs (see `help`): `ask <prompt> | run | demo | setup | auth | config | providers | models [provider] | sessions | mcp | serve | tui | events | storage | logs | daemon (start|stop|status) | plugins | skills | headless | help | version` (`status`/`ide` need a daemon build).

> **Env var note**: Kilocode uses `KILO_API_KEY` (not `KILOCODE_API_KEY`). Get a free key at <https://kilo.ai>.

See [docs/OPERATIONS.md](./docs/OPERATIONS.md) for the full guide and [docs/DEVELOPMENT.md](./docs/DEVELOPMENT.md) for build variants (granular feature flags such as `no-plugins` / `no-all-providers` via the build orchestrator).

### Which renderer and storage should I use?

Two environment variables choose the pieces that shape a session. Leave them unset to accept the build defaults.

| Need | Set | Why |
|---|---|---|
| Pipe output to another command, write logs, or run in CI | `HARBOR_TUI=plain` | No ANSI escapes, one event per line, safe for `grep` and log files |
| Interactive REPL with a virtualized chat timeline, streaming diffs, and the W16 shell chrome | `HARBOR_TUI=cellforge` | Full-screen cell-diff renderer with sidebar/palette/pickers/panels |
| The richer Spectre-based fullscreen shell | `HARBOR_TUI=spectre-tui` | Only in builds made with `HarborWithSpectreTui=true`. A plain `dotnet build` falls back to `plain` with a warning in the log |
| Keep sessions as readable files you can grep or archive | `HARBOR_STORAGE=jsonl` | Append-only JSONL, the default |
| Query sessions through SQL or keep them in one database file | `HARBOR_STORAGE=sqlite` | SQLite store |
| Ephemeral run where nothing is written to disk | `HARBOR_STORAGE=memory` | Sessions live only in the process |

The full renderer matrix and the build-time caveats are in [docs/ALTERNATIVE_UIS.md](./docs/UI_AND_DESIGN.md). The on-disk session format is described in [docs/SESSION_FORMAT.md](./docs/OPERATIONS.md).

## E2E verified — Kilocode free model

Harbor's documented end-to-end path runs against the Kilocode gateway using the free `tencent/hy3:free` model ($0 cost).

```bash
export KILO_API_KEY=klo_xxxxxxxxxxxxxxxxxxxxxx
export HARBOR_MODEL=kilocode/tencent/hy3:free
export HARBOR_TUI=plain   # plain is easiest to pipe / inspect
dotnet run --project apps/Harbor.App.Cli -- ask "Print hello world in 3 languages"
```

Captured output (regression baseline):

```
[agent_start] session=8f3c…
[turn_start] turn=1
[message_start] id=01HN…
Hello! Here are three ways to print "Hello, World!":

  1. Python:  print("Hello, World!")
  2. Rust:    println!("Hello, World!");
  3. Go:      fmt.Println("Hello, World!")

[message_end] id=01HN…
[turn_end] turn=1
[agent_end] new_messages=1

status: kilocode/tencent/hy3:free | agent: code | $0.0000 | 142↑ 87↓ | idle
```

This exercises provider auto-discovery (`providers/kilocode.json`), env-var auth resolution, `AgentLoop` streaming, the event sequence (`agent_start → turn_start → message_* → message_end → turn_end → agent_end`), and the status bar. The E2E checklist lives in [AGENTS.md §E2E testing](./AGENTS.md#e2e-testing).

## Benchmarks

Numbers and methodology live in [docs/BENCHMARKS.md](./docs/BENCHMARKS.md). Historical spot-checks (2026-08-22, i5-8250U, Release JIT): cold start ~38 ms Debug JIT / ~28 MB RSS idle / ~5 MB binary — see that doc for current tables and bottlenecks before quoting anything.

## Architecture

Clean / Hexagonal layering enforced mechanically by [tests/Harbor.Architecture.Tests](./tests/Harbor.Architecture.Tests). Canonical reference: [docs/ARCHITECTURE_LAYERS.md](./docs/ARCHITECTURE_LAYERS.md).

```
Domain            Harbor.Abstractions (+ .Contracts), Harbor.Diagnostics.Abstractions,
                  Harbor.Extensions, Harbor.Ipc.Abstractions,
                  Harbor.Ui.Framework.Abstractions
Application       Harbor.Application, Harbor.Registries, Harbor.Plugins.Abstractions,
                  Harbor.AgentRuntime, Harbor.SessionContext, Harbor.ChangeTracking,
                  Harbor.Hooks, Harbor.Permissions, Harbor.Onboarding,
                  Harbor.PolicyConfig
Infrastructure    Harbor.Storage.{Jsonl,Memory,Sqlite}, Harbor.Providers.{Anthropic,
                  OpenAI,Ollama,OpenAiCompatible,Shared}, Harbor.Tools.Builtin,
                  Harbor.Logging, Harbor.Telemetry.*, Harbor.Transport.Remote,
                  Harbor.Lsp, Harbor.Terminal.Pty,
                  Harbor.Ipc.{Client,InProcess,Operations,Server},
                  Harbor.Plugins.{Compilation,Hosting,Instantiation,Registration,
                                  Runtime,Storage}
Presentation      Harbor.Ui.App (Harbor ports, strings, palettes, services, session
                  orchestration, projection, state/effects and panels — non-packable),
                  Harbor.Ui.Framework (+ .Abstractions/.State/.ViewModels/.Rendering/.Services
                  — generic TEA store/primitives),
                  Harbor.Desktop.{Abstractions,ViewModels,Shared,Animations},
                  Harbor.DesignSystem, Harbor.Terminal.Abstractions,
                  Harbor.Tui.{AnsiPlain,CellForge,CellForge.Syntax,CellForge.Prompts,CellForge.Primitives,Notifications},
                  apps/Harbor.App.Avalonia
Composition Root  apps/Harbor.App.Cli (+ src/Harbor.Hosting, Harbor.Plugins.Host)
```

All IDs are strongly-typed value objects (`SessionId`, `ProviderId`, `ToolName`, …) in the `Harbor.Abstractions.Models.Identifiers` namespace (file: `src/Harbor.Abstractions.Contracts/Models/Identifiers/Identifiers.cs` — the namespace was kept when the models moved to the Contracts project). Agent state reaches every UI exclusively as `AgentEvent`s published on `IEventBus` — renderers never touch Core.

### Data flow

```
User prompt → IAgent.PromptAsync → AgentLoop.RunAsync → SystemPromptBuilder
           → ILlmClient.StreamAsync (IAsyncEnumerable<LlmEvent>) → IEventBus.PublishAsync
           → ToolCallStart/Delta/End → ToolRegistry → permissions (allow/ask/deny)
           → ITool.ExecuteAsync (parallel or sequential) → next turn / compaction
```

### Pattern catalog

| Pattern | Where |
|---|---|
| Strategy | `ILlmClient`, `ITool`, `ITuiRenderer`, `ISessionStore` |
| Registry | `ProviderRegistry`, `ToolRegistry`, `AgentRegistry`, `ViewRegistry` (frozen dictionaries) |
| Observer | `IEventBus` pub/sub for agent events |
| Value Object | `SessionId`, `MessageId`, `ToolCallId`, `ProviderId`, `ModelRef`, `ToolName`, `AgentName` |
| Repository | `ISessionStore` (Jsonl / Memory / Sqlite) |
| Plugin | `IPlugin` + `IToolPlugin` / `IProviderPlugin` / `IAgentPlugin` / `ITuiPanelPlugin`; `ITuiPlugin` is a closed seam (#564) |
| Chain of Responsibility | `AgentLoop`: prompt → LLM stream → tools → next turn → compaction |

Full catalog with real code: [docs/PATTERNS.md](./docs/QUALITY_AND_GUARDS.md), forbidden practices: [docs/ANTIPATTERNS.md](./docs/QUALITY_AND_GUARDS.md).

## Testing

```bash
# Build first, then run tests per project (recommended):
dotnet run --project tests/Harbor.Core.Tests -c Release --no-build -- --minimum-expected-tests 1
```

Framework: [TUnit](https://github.com/thomhurst/TUnit). Shared helpers: [tests/Harbor.TestKit](./tests/Harbor.TestKit). Known/flaky tests are listed in [docs/ROADMAP.md](./docs/ROADMAP.md); don't treat those as your regression.

`dotnet test` is not used in this repository and no CI job runs it, so its
behaviour here is unverified — see
[CONTRIBUTING.md §Why not `dotnet test`](./CONTRIBUTING.md#why-not-dotnet-test).

## Documentation

Users:
- [Getting Started](./docs/OPERATIONS.md) — install, configure, first prompt
- [Build & Publish](./docs/DEVELOPMENT.md) — build variants, publish, distribute
- [Examples Cookbook](./docs/EXAMPLES.md) — 40+ "How do I...?" recipes
- [Tools Catalog](./docs/REFERENCE.md) — every builtin tool: schema, examples, decision matrix

Developers:
- [Architecture](./docs/ARCHITECTURE.md) + [Architecture Layers](./docs/ARCHITECTURE_LAYERS.md) + [docs/specs/](./docs/specs/README.md)
- [Development Guide](./docs/DEVELOPMENT.md) — workflows + principles checklist
- [Plugin Development](./docs/PLUGINS.md) / [Plugin System](./docs/PLUGINS.md)
- [Component Catalog](./docs/UI_AND_DESIGN.md) — reusable UI components across Avalonia/Blazor/WPF
- [Pattern Catalog](./docs/QUALITY_AND_GUARDS.md) / [Antipatterns](./docs/QUALITY_AND_GUARDS.md) / [Code Principles Audit](./docs/QUALITY_AND_GUARDS.md)
- [UI and Design](./docs/UI_AND_DESIGN.md) — interactive shell and renderer design (contrib/tui/Harbor.Tui.SpectreTui)
- [UI Debug and Gallery](./docs/UI_DEBUG.md) — headless `harbor ui-debug --all` screen/state matrix, screenshots, contact sheets and manifest
- [UI Artifacts](./docs/UI_ARTIFACTS.md) — real-terminal Ghostty captures and the CI `ui-artifacts` job
- For AI agents: [AGENTS.md](./AGENTS.md) (operations), [CLAUDE.md](./CLAUDE.md) (conventions), and [Agent tools](./docs/AGENT_TOOLS.md) (tool and command index)

Design specs: 16+ documents in [docs/specs/](./docs/specs/README.md) — architecture, plugins, providers, tools, sessions, MCP, TUI, NativeAOT, benchmarks.

## Roadmap

See [docs/ROADMAP.md](./docs/ROADMAP.md) for the authoritative plan. Recent highlights:

- Done: ConsoleEx MVP (CE-0…CE-5) — second in-process terminal renderer with raw-mode input, cell-diff rendering, PTY-based e2e coverage
- Done: Result-rail refactors (ROP-B/C/D), plugin hosting split, MCP out-of-process integration, unified provider-preset catalog with health checks and live `/model` rebinding
- Next: sub-agent hardening, two-process architecture exploration (NativeAOT core + JIT UI over UDS), session branching/search

## License

MIT — see [LICENSE](./LICENSE).

Report a vulnerability privately — see [SECURITY.md](./SECURITY.md).

## Acknowledgments

Architectural inspiration: [pi-agent](https://github.com/earendil-works/pi) (JSONL sessions, event protocol), [kilocode](https://github.com/kilo-org/kilocode) (permission patterns, compaction), [opencode](https://github.com/anomalyco/opencode), [crush](https://github.com/charmbracelet/crush).

Libraries: CSharpFunctionalExtensions, CommunityToolkit.Mvvm, MemoryPack, NonBlocking, TUnit, Spectre.Console, Microsoft.Data.Sqlite, ZLinq.
