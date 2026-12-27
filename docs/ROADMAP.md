# Roadmap

> Harbor development roadmap. Last updated: 2026-12-20, on `dev` at `efcf1b95`
> (post-v0.5.0). Current shipped release: **v0.5.0** (tag `v0.5.0` on `ac0a30de`,
> with the Arch PKGBUILD pin at `efcf1b95`). Wave 7 has shipped as v0.5.0.
> See [CHANGELOG.md](../CHANGELOG.md) for the per-release change history.
>
> **Contrib note:** optional UI/scripting components live in [`contrib/`](../contrib/)
> (`contrib/tui/`, `contrib/apps/`, `contrib/scripting/`, `contrib/tests/`, and
> `contrib/desktop-avalonia/`; build via `contrib/Contrib.slnx`). The desktop
> Avalonia app moved there in December 2026 and is not part of the product build.

## Current State: v0.5.0 shipped (2026-12-20)

### Shipped releases

- **v0.4.0 through v0.5.0 have shipped** (Git tags `v0.4.0` to `v0.5.0` on
  `dev`; `v0.5.0` points at `ac0a30de`). v0.4.1 to v0.4.5 were NativeAOT and
  attach hotfixes. v0.4.6 added the attach resize, scroll, and `AgentEnded`
  status fixes. v0.5.0 is the Wave 7 daily-driver release.
- **v0.5.0 is the current release**. The Arch package pins `pkgver=0.5.0`
  (`dist/arch/PKGBUILD` at `efcf1b95`), and the user unit lives in
  `dist/systemd/harbor.service`.
- The binary version string now reports `0.5.0` (`Directory.Build.props`
  `<Version>`), matching the release tag.

### Wave 6 landed (merged to `dev`)

- **Cache** (#4214): provider prompt-cache markers and sticky routing,
  cache-token accounting in usage and cost, and a cache hit rate in the TUI.
- **Compaction** (#4217): tracker-matched estimates, user-role summary
  handoffs, and an incremental message conversion path for the turn runner.
- **Tools** (#4213): the `spill_read` result no longer re-spills, and Edit,
  Write, and Patch share post-edit LSP diagnostics feedback.
- **Hashline** (#4218, opt-in): `HARBOR_HASHLINE=1` makes Read render line
  hash anchors and Edit resolve anchors instead of exact text. The legacy
  matching path stays the default. A/B eval profiles ship for DeepSeek and,
  since Wave 7, for OpenRouter (`evals/profiles/`).
- **Packaging and attach** (#4216): `dist/install.sh`, the Arch package, the
  systemd user unit, and `harbor attach` against a running `harbor serve`.
  In-process mode stays the default. `harbor attach` uses the IPC client only
  when `HARBOR_MODE` is unset.
- **Visual QA and TUI polish** (#4215, #4219): deterministic screen previews,
  a read-only goldens workflow, feed and composer spacing fixes, the
  incremental `DefaultUiProjector.ProjectHistory`, and a tightened
  per-pair allocation budget (see [BENCHMARKS.md](./BENCHMARKS.md)).

### Wave 7: shipped as v0.5.0

Wave 7 was the daily-driver wave and shipped as v0.5.0 (tag `v0.5.0` on
`ac0a30de`). The target list as written is:

- [ ] True daily-driver TUI polish: chat feed, composer, status bar, sidebar,
      overlays, motion, and accessibility.
- [ ] IPC parity between the in-process REPL and `harbor attach`.
- [ ] A NativeAOT IPC smoke gate in CI for the release binary shape.
- [ ] Leaner memory and boot: startup phase timing, a startup budget, and
      profiling of the slow start before host building.
- [ ] Debug diagnostics: phase timing logs behind a trace switch, on top of
      the flight recorder below.
- [ ] Polish and hygiene: version single source of truth, docs refresh (this
      file included), and packaging fixes.

The v0.5.0 release was cut from this wave. Individual boxes below were not
re-audited in this refresh.

### ✅ Completed — Core

- **Architecture**: Clean/Hexagonal/Onion layering enforced via analyzers
- **TEA state machine** (`UiStore` + `HarborAppReducer` + `HarborAppMsg`): Elm-style unidirectional data flow
- **EventBus**: pub/sub decoupling between agent loop and UI
- **Result<T>**: Railway Oriented Programming throughout, no exceptions for expected failures
- **Zero unsafe code**: 100% safe, no `unsafe` blocks
- **NativeAOT**: release binaries publish with NativeAOT (v0.4.0 to v0.4.6).
  Dev and CI AOT publishes keep symbols and stack traces; only release
  binaries are stripped. See [BENCHMARKS.md](./BENCHMARKS.md) §3.3.
- **Flight recorder**: `Harbor.Logging` writes bounded JSONL traces for turn,
  LLM call, tool execution, and permission seams. Read them with
  `harbor trace tail` and `harbor trace errors`. See
  [DEVELOPMENT.md](./DEVELOPMENT.md) and `src/Harbor.Logging/README.md`.

### ✅ Completed — Providers (4 native + 13 JSON)

- Native: `Anthropic` (cache_control, extended thinking), `OpenAI` (Chat + Responses API for o1/o3), `Ollama` (local NDJSON), `OpenAiCompatible`
- JSON: OpenRouter, Kilo Code (with **FREE** models), DeepSeek, Groq, Mistral, xAI, Together, Fireworks, Cerebras, vLLM, + all OpenAI-compat

### ✅ Completed — Storage (3 backends)

- `Jsonl` (default, zero deps, append-only, atomic writes, parsed-message cache) — **decomposed in R31** (codec extracted)
- `Memory` (tests)
- `Sqlite` (indexed queries)

### ✅ Completed — UI (one app in `apps/` + TUI projects in src/ + optional contrib components)

- **TUI (in `Harbor.slnx`)**: `Harbor.Terminal.Abstractions` (contracts),
  `Harbor.Tui.AnsiPlain` (ids `plain`, `ansi`), and CellForge in three layers:
  `Harbor.Tui.CellForge.Engine` (the BCL-only terminal engine leaf),
  `Harbor.Tui.CellForge.Primitives` (generic widgets with no chat or LLM
  dependency), and `Harbor.Tui.CellForge` (the chat shell, id `cellforge`,
  legacy alias `consoleex`), plus `.Syntax`, `.Prompts`, and `.CodeGen`
  siblings. The SharpConsoleUI renderer (`Harbor.Tui.NickConsoleEx`, id
  `nickconsoleex`) is **not** in the product any more: it moved to `contrib/`
  (ADR-019), so `HARBOR_TUI=nickconsoleex` selects nothing.
- **TUI (optional, `contrib/tui/`, NOT in the default build)**: Spectre,
  Spectre.Fullscreen, SpectreTui, TerminalGui, Termina, RazorConsole, Sixel.
  They compile in only with `HarborWithSpectreTui=true`. In default builds the
  requested `spectre-tui` id falls back to `plain` with a warning naming the
  available ids.
- **Desktop (historical)**: the Avalonia app (`Harbor.App.Avalonia` and
  `Harbor.Desktop.*`) moved to `contrib/desktop-avalonia/` in December 2026 and
  left the product build. WPF and MAUI shells live in `contrib/apps/`.
- **Web (contrib)**: Blazor Server (`contrib/apps/Harbor.App.Blazor`), outside
  the product build.

### ✅ Completed — ConsoleEx MVP (CE-0…CE-5)

Historical record. The ConsoleEx path shipped as the CellForge renderer
(`src/Harbor.Tui.CellForge/`, id `cellforge`, legacy alias `consoleex`). It is
now the canonical interactive renderer; AnsiPlain covers ANSI-streaming and
plain pipe output. The CE-0 to CE-5 items below describe how it was built:

- **Input** (CE-0): kitty keyboard protocol, SGR mouse, bracketed paste with anti-injection; raw-mode via termios P/Invoke
- **Rendering** (CE-1): `ScreenBuffer` → `DiffEngine` cell-diff frames through `AnsiWriter` (SGR automaton, cursor elision, DECSYNC wrapper); resize policy à la ratatui
- **Widgets** (CE-2/3): virtualized chat timeline with byte-budget ring, streaming markdown with pacer-gated reveal, tool-call cards with unified-diff bodies, status segment bar + tick-driven spinner, multi-line composer
- **Live REPL wire-up** (CE-4): select via `HARBOR_TUI=cellforge` or `tui: "cellforge"` (+ kill-switch `ui.consoleEx.enabled`), `CellForgeModule` DI graph, event pump keeps all timeline mutation on the frame thread, Ctrl+C = abort turn → second press quits, event-driven frames + 80 ms spinner heartbeat, golden E2E smoke (`tests/fixtures/celldiff/ce4-consoleex-repl.golden.txt`). See [README](../src/Harbor.Tui.CellForge/README.md).
- **PTY hardening** (CE-5): `PtyHarness` runs the real process in a pseudo-terminal (`tests/Harbor.Tui.CellForge.PtyTests/`, 8 scenarios — launch/submit/kitty/mouse/paste/resize/Ctrl+C/termios); fixed Termios struct size 49→60 bytes (kernel wrote past struct → stack corruption in raw-mode Enter, commit 1749841).

### ✅ Completed — Tools (25 builtin)

`read`, `write`, `edit`, `bash`, `glob`, `grep`, `ls`, `skill`, `patch`, `notebook`, `tree`, `lsp`,
`task`, `webfetch`, `ripgrep`, `mcp`, `read_mcp_resource`, `mcp_prompt`, `session_read`, `session_steer`,
`harbor_inspect`, `plugin_manager`, `goal`, `ask_user_question`, `spill_read`
— full reference in [TOOLS_CATALOG.md](./REFERENCE.md)

### ✅ Completed — Plugin System (R30 fix) + Plugin Host Decomposition (F-sprints)

- `IPlugin`, `IToolPlugin`, `IProviderPlugin`, `IAgentPlugin` contracts (`src/Harbor.Abstractions/Plugins/IPlugin.cs`, incl. `RequiredHarborVersion`) + `ITuiPlugin` (закрытый шов, #564 — см. «TUI plugins» ниже)
- Roslyn-based CS-source plugin compiler with disk-cache decorator (`Harbor.Plugins.Compilation/RoslynPluginCompiler.cs` + `CachingCompiler.cs`)
- Dedicated plugin projects: `Harbor.Plugins.{Abstractions, Storage, Compilation, Instantiation, Registration, Hosting, Runtime}` (source → compile → instantiate → register → host pipeline) + `Harbor.Plugins.Host` (out-of-process MCP plugin server exe)
- 4 sample CS-source plugins: `samples/plugins-cs/`; 4 legacy DLL samples: `samples/plugins/Harbor.Plugin.{WebSearch,TodoWrite,GitTools,FileTree}`
- **R30 bug fix**: Roslyn now sees `Harbor.Abstractions.Models.*` (types physically in Harbor.Domain.dll at the time; since renamed to `Harbor.Abstractions.Contracts`, see Decision Log) via explicit `typeof(Session).Assembly` reference

### ✅ Completed — UI Component Decomposition (R28-R31)

- **Reusable components** (`StatusBadge`, `ChatBubble`, `SessionRow`) implemented in 3 platforms (Avalonia / Blazor / WPF) with identical prop names + shared `StatusMappers` helpers
- **Platform-agnostic `ToolCallViewModel`** in `Harbor.Ui.Framework` (replaced `IBrush` with `string StatusBrushKey`)
- **StatusMappers** in `Harbor.Ui.App.ViewModels` — status→brush-key / status→label / time-ago. `TokensToCompact` and `CostToUsd` are thin adapters onto `StatusBarText` (`Harbor.Ui.App.State`, #488), and status→label has one recorded duplicate in `SubagentsModel` — see ARCHITECTURE_LAYERS.md section 5.7
- **`ChatLineViewModel`** extended with `TimestampUtc` + `TimestampText` + `Preview` (80-char truncation)
- **`StatusBarViewModel`** extracted from `MainViewModel`

### ✅ Completed — Business Logic Extraction (R30-R31)

Moved platform-agnostic logic out of `Harbor.App.Avalonia` into `Harbor.Ui.Framework`:

| File | Old location (Avalonia) | New location (Ui.Framework) |
|---|---|---|
| ChatMessageRenderer | Services/ | Rendering/ |
| ChatStreamingPresenter | Services/ | Rendering/ |
| SessionContext | Services/ | Sessions/ |
| SessionFactory | Services/ | Sessions/ |
| SessionSwitcher | Services/ | Sessions/ |
| SessionGitTracker | Services/ | Sessions/ |
| `ICommonConfigModelRefReader` | — | Configuration/ (new abstraction; renamed from `ICommonConfigReader` by #453) |

### ✅ Completed — God-Object Decomposition (R31)

- **MarkdownRenderer**: 487 → 110 lines (control) + 4 specialized classes (`MarkdownBlockRenderer`, `MarkdownInlineRenderer`, `MarkdownTextExtractor`, `MarkdownResourceResolver`)
- **JsonlSessionStore**: 688 → 528 lines + new `JsonlMessageCodec` (215 lines, stateless)
- **SessionManager**: 495 → 492 lines but 2 fewer concerns via new `IChatViewBinder` interface + `AvaloniaChatViewBinder` adapter

### ✅ Completed — Concurrent Agents (R25-R26)

- Per-session `UiStore` in `SessionContext`
- `SessionManager._contexts` Dictionary<string, SessionContext>
- `AppHost` EventBus subscriber routes agent events by `SessionId`
- `ChatViewModel.RebindToStore` swaps dispatcher binding on session switch
- Background agents keep running when user switches sessions (no abort)

### ✅ Completed — Onboarding Wizard + Provider Picker

- 5-step wizard (welcome → provider → API key → model → working dir)
- `ProviderModelPicker` with search + auth-status indicators + pricing
- Persisted `CommonConfig.ApiKeys` with `CommonConfigAuthResolver` fallback to env vars

### ✅ Completed — Tests

- 46 test and benchmark projects in `tests/` (re-counted 2026-12-20 at
  `efcf1b95` with `rg --files tests -g '*.csproj'`). Pass counts are not quoted here: they come
  from CI runs, not from a tree count. See [TESTING.md](./TESTING.md).
- E2E, PTY, and headless suites run in CI shards; the August 2026 pass counts
  that stood here were removed because they no longer describe the tree.
- TUnit framework (source-generated, fastest .NET test runner)
- 7 analyzer packages, 0 warnings, 0 errors

---

## 📋 Roadmap — by version

### v0.5.0 — Plugin System & Sub-agents (original plan; superseded as a release label)

> **Status (updated 2026-12-20):** this section is the original v0.5.0 plan,
> kept as the historical record below. The plugin half landed early, split
> into the `Harbor.Plugins.*` projects. A sub-agent runner now exists
> (`src/Harbor.AgentRuntime/Agents/SubAgentRunner.cs`) and `TaskTool` receives
> it through `ToolsCatalog`, so the August claim that sub-agents do not run is
> stale. The checkboxes below were not re-audited line by line in this refresh.
> The release label v0.5.0 now names the Wave 7 daily-driver target at the top
> of this file, not this original plugin and sub-agent plan.

**Plugin loading** *(выполнено, механизм отличается от исходного плана)*
- [x] Plugin host: `Harbor.Plugins.Hosting` (`PluginHost`, `PluginHostBuilder`) + out-of-process host `Harbor.Plugins.Host` (exe, MCP stdio server). Исходный план «AssemblyLoadContext (JIT mode)» заменён Roslyn CS-source pipeline: `Harbor.Plugins.Runtime/CsPluginLoader.cs` компилирует `.cs` из `~/.harbor/plugins/` in-memory; DLL-based путь остался только у legacy сэмплов
- [x] Plugin discovery from `~/.harbor/plugins/*.cs` (+ embedded-resource / in-memory / composite sources) — `Harbor.Plugins.Storage/FileSystemPluginSource.cs` et al.
- [x] Plugin trust prompt for project-local plugins — `IPluginTrustPolicy` + `TrustingPluginSource` fail-closed gate, `FileTrustPolicy` persist store path+sha256 (`~/.harbor/plugins/trust.json`, re-approval after edit), interactive y/N at startup; global scope implicitly trusted
- [x] Hot-reload via `FileSystemWatcher` — `DebouncedPluginWatcher` (generational debounce, last-event-wins) → `PluginReloadService` re-runs the startup pipeline into live registries; `/plugins reload` in REPL + auto-reload gated by `tooling.autoReloadPlugins`; edited/removed plugins still need a restart to fully rebind (unregister tracking is follow-up)
- [x] `harbor plugin install/list/uninstall` CLI commands
- [x] Agent-facing plugin management with a per-change approval gate (#1738) — the `plugin_manager` tool reads the plugin inventory (one `IPluginInventory` shared with the `/plugins` panel) and PROPOSES install/uninstall/enable/disable; the change happens only after the user approves that one call, and the approval never changes the session's permission mode
- [x] Build flag default: plain `dotnet build` now defines `HarborWithPlugins=true` (root `Directory.Build.props`) — previously the whole pipeline was dead code outside orchestrator builds ("Feature flags: plugins=False")

**Sub-agent execution** *(updated 2026-12-20: `TaskTool` now receives an `ISubAgentRunner` from `ToolsCatalog`, and `Harbor.AgentRuntime` ships `SubAgentRunner`. Whether every original checkbox below is satisfied was not re-audited here.)*
- [x] Wire `TaskTool` to agent registry — Tool внедряет `IAgentRegistry`, проверяет `IsSubAgent` (G4)
- [ ] Real sub-agent runner: sub-agent runs in isolated context with own session
- [ ] Result returned to parent agent as tool output
- [ ] Support `explore`, `plan`, custom sub-agents

**TUI plugins**
- [x] `ITuiPlugin` — контракт существует, но это **закрытый шов (#564)**: `RegisterTui`
      не имеет ни одного call site в продукте, а дверь хоста `RegisterTuiPlugin` с #916
      ничего не сохраняет (её нечитаемый список `TuiPlugins` удалён)
- [x] Панельная ось (единственная живая) — `ITuiPanelPlugin` →
      `IPluginLoadHost.RegisterPanelProvider` → адаптер `Harbor.Plugins.Registration/PanelRegistryPluginAdapter.cs`
- [ ] Sample TUI plugin (e.g. token usage chart)
- [ ] Plugin views override builtin views

### v0.6.0 — MCP Integration

> **Статус (обновлено 2026-08-27):** ядро MCP-клиента реализовано раньше плана
> (собственная реализация без NuGet `ModelContextProtocol`) в `src/Harbor.Tools.Builtin/Tools/Mcp/`.
> Невыполненное оставлено как план.

- [x] MCP client — собственная реализация (не NuGet): `McpRegistry.cs`, `McpProcessClient.cs`, JSON-RPC транспорт `McpJsonRpcTransport.cs`, source-gen сериализация `McpJsonSerializerContext.cs`
- [x] Stdio transport (`McpServerStartInfo.cs`, `ProcessTree.cs`)
- [x] MCP tools → `ITool` adapter (`McpToolAdapter.cs`, surfaced via tool `mcp`; instructions aggregation — `McpRegistryInstructionsTests.cs`)
- [x] Config: loading `~/.harbor/mcp.json` (industry schema) — `McpServersConfigLoader.cs` + `McpServersConfig.cs`
- [ ] HTTP, SSE transports
- [ ] MCP resources as `read_mcp_resource` tools
- [ ] MCP prompts as slash-commands
- [x] OAuth for MCP servers (`McpOAuthConfig` auth block, PKCE browser flow with loopback redirect, refresh, file cache, `harbor mcp login/logout`, `HARBOR_MCP_OAUTH_TOKEN` static fallback)
- [ ] Lazy connect, reconnect on failure

### v0.7.0 — Skills & LSP

**Skills**
- [x] `SKILL.md` format with YAML frontmatter (`name:`/`description:`, `<name>/SKILL.md` preferred, flat `<name>.md` legacy)
- [x] Discovery from `~/.harbor/skills/` and `.harbor/skills/` (`WorkspaceContextSource`, project shadows global)
- [x] `skill` tool to load skill content (`SkillTool`: name-only lookup, scope filter, 12k cap, path-confinement)
- [x] `<available_skills>` XML in system prompt
- [x] `harbor skill install/list` CLI commands (`SkillsCommand`: list/install/uninstall, project+global scopes)

**LSP Integration**
- [x] LSP client (own stdio JSON-RPC implementation, no NuGet — `LspManager`/`LspClient`/`LspServerSession` in `src/Harbor.Lsp/`, AOT-safe source-gen wire format)
- [x] 11 builtin language servers (TypeScript, Python, Go, Rust, C#, C/C++ via clangd, Java via jdtls, HTML/CSS/JSON via vscode-*-language-server, Lua)
- [x] Auto-spawn on file open (`LspManager` lazy sessions + `read` tool opens files, `edit` pushes changes)
- [x] `diagnostics`, `references`, `definition` tools (`lsp` tool, registered when `ILspService` present; graceful degradation with explanatory results when a binary is missing)
- [x] LSP-aware `read`/`edit` (reads auto-open supported files; edits notify + append a diagnostics summary line)

### v0.8.0 — Session Management Polish

- [x] Session branching (`harbor sessions fork <message-id>`) — `SessionForkRunner` copies history inclusive of the cut point into a NEW session (lineage via `ParentSessionId`, `(fork)` title); source untouched
- [x] `/tree` slash-command for branch navigation (`SessionTreeRunner`: REPL `/tree` + `harbor sessions tree`, forest by `ParentSessionId`, marks current, orphans/cycles handled)
- [ ] Branch summaries (LLM-generated on branch switch) — DEFERRED: fork creates a NEW session with no explicit "switch" moment in code (the user just continues in the new id); generating an LLM summary at fork time would add latency+cost to a local op and `SessionForkService` is deliberately store-generic with no provider wiring. Revisit when explicit branch-switch UX lands; long histories are already covered by `CompactionService` anchored summaries
- [x] Snapshot/revert (`harbor sessions revert <message-id>`)
- [x] Session search (`harbor sessions search <query>`)
- [x] JSONL import/export (`harbor sessions export/import` via `ISessionPorter`)
- [x] Session rename (`harbor sessions rename` via `ISessionStore.UpdateAsync`)
- [x] Reactive context-overflow recovery (#1755) — the provider's "context length exceeded" is classified as `ProviderErrorKind.ContextOverflow` (from the error BODY, not the status code), the history is compacted FORCED and the SAME request is retried from the compacted view, bounded by `CompactionBehavior.MaxOverflowRetries`. A compaction that frees nothing keeps the original refusal, and the run reports why it could not continue.

### Post-release — UI demo media (after v0.8.0)

- [ ] Refresh existing demo GIFs (`hero`, `markdown`, `approval`, `plain`) and add UI-only GIFs for v0.8.0 features (queued prompts, inline diffs/compaction/`/context`, interactive `/settings`, subagent cards/transcripts); no GIFs for memory work or the Windows installer.
- [ ] Generate and verify UI showcase scenarios through `harbor ui-debug`, and fix the low-FPS/laggy GIF recording (vhs/ttyd pacing, capture rate, compression).

### Post-release — Welcome Backdrop FX (post-v0.9.2)

- [x] Add selectable Welcome `Backdrop FX` modes beyond `swirl`: cozy fireplace, Doom-style fire, Matrix rain, and confetti, sharing one palette/theme hook and the existing `WelcomeBackdropMode` setting.
- [x] Keep each backdrop deterministic and static under `HARBOR_REDUCED_MOTION=1`, disable it with `welcomeBackdrop=off`, and keep steady-state paint allocation-free. Landed in the post-v0.9.2 wave.

### Post-release — Welcome redesign W15 (post-v0.9.2)

- [x] Rebuild the Welcome screen on Harbor's own C# raster engine: six clean root scenes (Beacon Heart, Seal of the Night Tide, Transmission 01, Drowned Keeper, Bosun Night Watch, Hermit Signal) with the mascot as scene protagonist, separate HARBOR logo and strictly centered input card, compact model/hints below, and no tagline or extra copy.
- [x] Add `Harbor.Tui.CellForge.Raster` and `Harbor.Tui.CellForge.Effects`: per-scene light/water/particles/mascot layers plus one optional glitch/tear post-effect that never covers the overlay; `welcomeEffects=off|light|full`; Kitty tiled scene placement with overlay exclusions; `welcomeScene=auto` randomizes mascot+scene without immediate repeat, explicit mascot uses its scene, and a scene can be pinned; all layers freeze under `HARBOR_REDUCED_MOTION=1`.
- [x] Replace the fallback on terminals without pixel protocols with filtered truecolor half-block cells (linear-light area filtering, ordered alpha coverage and 256-color dithering), Braille linework mode, and a 135-color adaptive Sixel palette with ordered dithering.
- [x] Rework the workspace layout and handoff: full-height sidebar to the floor with mascot+bubble docked at the bottom, status row inside the main column, distinct padded composer card, and a 600–900 ms ease-in-out reveal transition with a reduced-motion static swap.

### v0.9.0 — Two-Process Architecture

> **Status (updated 2026-12-20):** the daemon half shipped early in Wave 6
> packaging (v0.4.x), in a different shape from this original plan.
> `harbor serve` runs the daemon, `harbor attach` opens the CellForge REPL
> against it over the IPC seam, and release binaries publish with NativeAOT.
> The unchecked items below that the shipped shape does not cover (multi-client
> IDE and web support, late-attach replay guarantees) stay open and are not
> claimed here.

- [ ] Core (NativeAOT) + TUI (JIT) in separate processes
- [ ] NDJSON over Unix Domain Socket wire protocol
- [ ] Late-attach with scrollback replay
- [ ] Multi-client support (terminal + IDE + web)
- [ ] `harbor serve` for headless mode
- [ ] `harbor tui` to attach to running core

### v1.0.0 — Stabilization & Polish

- [ ] API freeze for `Harbor.Abstractions`
- [ ] NuGet packages published for all `Harbor.*` libraries
- [ ] Comprehensive docs site (MdDocs / DocFX)
- [ ] Performance benchmarks vs baseline
- [ ] Security audit
- [ ] Accessibility audit (WCAG 2.1 AA for Blazor/Avalonia)
- [ ] Internationalization (i18n) for UI strings (slice 1 landed: inventory in `docs/I18N_STRING_INVENTORY.md`, catalogue home decided in ADR-015; ~1 370 occurrences pending extraction; locales + fallback tests are separate slices)

---

## 🛠 Tech Debt — Refactor backlog (post-R31)

### God-objects still pending decomposition

> **Update 2026-09-04:** all rows below are done or obsolete — `OpenAILlmClient` → `OpenAiRequestBuilder` + `OpenAiResponsesMapper` (chat parsing was already shared in `OpenAiWire`), `AnthropicLlmClient` → `AnthropicRequestBuilder` + `AnthropicEventMapper` (public ctors unchanged; Providers 48/48), `HarborConfig.cs` → `HarborConfig` + `RawConfigDto` + `ConfigNormalizer` files (sections already lived in `ConfigSections.cs`; Config 58/58). `HostBuilder` is ~130 lines of composition root via prior `AddHarbor` work — nothing left to split. `SessionManager.cs` no longer exists. `Storage.Jsonl` done in R31.

| File | Lines | Concerns mixed | Plan |
|---|---|---|---|
| `Harbor.Providers.OpenAI/OpenAILlmClient.cs` | 656 | HTTP + SSE parsing + event mapping + models endpoint | Extract `OpenAiSseParser` + `OpenAiEventMapper` |
| `Harbor.PolicyConfig/Configuration/HarborConfig.cs` | 492 | mega-record with every config field | Split into per-section records (`ProviderConfig`, `ToolConfig`, `UiConfig`, etc.) |
| `Harbor.Providers.Anthropic/AnthropicLlmClient.cs` | 562 | similar to OpenAI | Same decomposition pattern |
| `apps/Harbor.App.Cli/Hosting/HostBuilder.cs` | 644 | DI registration + config + provider/tool wiring | Decompose into per-concern registrars (mirror Avalonia `Hosting/`) |
| `apps/Harbor.App.Avalonia/Services/SessionManager.cs` | 492 | orchestration + UI dispatch + agent lifecycle | Move to `Ui.Framework` once `TokenUsageViewModel` dependency abstracted |

### Architectural debt

- [x] **The vendored SharpConsoleUI renderer is out of the product (ADR-019).**
  `Harbor.Tui.NickConsoleEx` (id `nickconsoleex`) and the vendored
  `nickprotop/ConsoleEx` submodule moved to `contrib/`: unmaintained, not
  built by CI, not published, not referenced by `src/` or `apps/`. What it
  cost is measured: issue #1921 read the Release compile timeline and found
  the vendored tree on the critical path of every build (a 28.3 s window) with
  its **Debug** output landing in the shipped CLI, because the Release build
  produced no Release build of the third-party kit. The product now ships two
  renderers, CellForge and AnsiPlain, and `HARBOR_TUI=nickconsoleex` selects
  nothing. A user who wants SharpConsoleUI clones the tree, builds the wrapper
  and wires it in by hand. This closes one of the three projects in #1921;
  `Harbor.CodeGen` and `apps/Harbor.App.Avalonia` stay open there.
- [x] **`Harbor.Application` split, variant A (ADR-018).** The
  owner decided on 2026-10-16 to decompose `Harbor.Application` (14 areas, 19.5k
  lines; Sessions 44% + Agents 27%) into **five assemblies**, the maximal plan,
  not the incremental `C → B` path the research recommended. Landed:
  `Harbor.AgentRuntime` (#1623, PR #1666), `Harbor.SessionContext` (#1624, PR
  #1714), `Harbor.ChangeTracking` (#1616, PR #1660), `Harbor.PolicyConfig`
  (#1625 — whose remaining cohort was `Configuration/*` alone, since Permissions
  and Onboarding already left under #1658 and #1701), and `Harbor.Intelligence`
  (#1626, present as `src/Harbor.Intelligence` on the December 2026 tree).
  Decision, rejected variants, sequencing DAG and the standing
  rules (guard before rewrite; a new axis must be additive and registered):
  [ADR-018](adr/ADR-018-harbor-application-split-variant-a.md).
- [x] `Harbor.Desktop.Abstractions` namespace drift: 4 files declared `namespace Harbor.App.Avalonia.ViewModels` while living in `Harbor.Desktop.Abstractions/ViewModels/`. **Verified fixed (ROP-D Z1, 25.08): every file in the project now declares `Harbor.Desktop.Abstractions.*`.**
- [x] Namespace drift `Harbor.Core.*` in Harbor.Application.dll (42 declarations) and Harbor.Registries.dll (3) — migrated to assembly-matching namespaces (ROP-D Z1). The `Harbor.Core` assembly that inherited the name was deleted in #451.
- [x] Namespace drift `Harbor.Cli.*` in Harbor.App.Cli — 18 declarations + all references migrated to `Harbor.App.Cli.*`; remaining census findings documented as intentional at migration time (compat namespaces in Contracts/Extensions/Registries; same-family sub-namespaces in Ipc/Telemetry/Ui.Framework) (ROP-D Z1, 25.08; see commit 9ec5c7b).
- [x] BannedApi.txt was dead (never wired, wrong filename for the analyzer) — renamed to `BannedSymbols.txt`, wired via AdditionalFiles in Directory.Build.props; all 9 production GetResult sites resolved or pragma-exempted with a catalogued reason (ROP-D Z2, commit be81e42).
- [x] Arch tests probed the wrong assembly for "TuiAbstractions" (typeof(UiStore) from Ui.Framework.State); retargeted to Terminal.Abstractions + new UiFrameworkState rule (ROP-D Z2, commit 9060475).
- [x] ~28 src projects outside arch enforcement → FullLayerMatrixTests covers all 50 in-solution src assemblies (51 in `Harbor.slnx` minus the `Harbor.Plugins.Host` exe; reference check + table guard + exception liveness + coverage guard); stale `dotnetarch.json` deleted in favor of the single enforcement surface (ROP-D Z2, commits 5d2df19/6566be2).
- [x] SystemPromptContext.McpInstructions hardwired null → IMcpRegistry.GetInstructions() aggregates mcp.json hints + initialize responses; WorkspaceContextSource.FormatMcpInstructions feeds the prompt via AgentLoop DI (ROP-D Z3, commit 64cbc0e).
- [x] ResultGuard survived the §4.5 deletion order and gained a new production call (ConfigStore.LoadCore) → deleted as the duplicate canon: ConfigStore load/save and TreeTool now ride CSE `Result.Try` + `ResultErrors.Message` (save path no longer masks OCE); tests ported to ResultErrorsTests (ROP-D Z3 tail, commit 9e954a5).
- [x] ROP-D final verification (25.08): `Harbor.slnx -c Release` builds with 0 errors; full cycle over all 37 `tests/Harbor.*.Tests` projects — итог 1184 tests: 1176–1178 passed, 6 skipped, 1–2 failed = the two pre-existing Avalonia headless flakes `ChatView_Inflates` / `TryGet_ReturnsNullForUnregistered` (61ee126; flake count varies per run). Re-verified in a fresh ROP-D close-out session: same numbers, both failures confined to the known-flake pair. Enforcement matrix: 50 rows under arch rules; out of scope are `Harbor.CodeGen` (build tool), `Harbor.Plugins.Host` (exe) and the `Providers.Shared` + `Storage.Shared` linked-source folders (commit b62de73).
- [x] ROP-D tail-closure re-verification (25.08, after commit 9e954a5): Release build 0 errors (only pre-existing NU1903/NU1901 NuGet-audit advisories); full cycle over all 37 `tests/Harbor.*.Tests` projects — итог 1188 tests (+4 from ResultGuard→ResultErrors test port): 1180 passed, 6 skipped, 2 failed = the same known Avalonia flake pair only.
- [x] God-object decomposition `Harbor.Application/Agents/AgentLoop.cs`: tool dispatch → `ToolDispatcher` + `IToolDispatcher` seam (parallel / sequential fan-out, permission gating, per-call timeout), transient-failure retry with capped exponential backoff + jitter → `Resilience/RetryPolicy`, usage aggregation + O(1) compaction checks → `TokenTracker`/`ITokenTracker`; streaming buffering lives in `StreamingCoalescer`. All behind DI (`CoreModule`); public `IAgentLoop.RunAsync` contract unchanged (AGENTLOOP-DECOMP, commit 31f8859).
- [x] Circular project reference workaround: resolved by the Ui.Framework split (793c998) — `ICommonConfigModelRefReader` (renamed from `ICommonConfigReader` by #453) lives in the bottom `Harbor.Ui.Framework.Abstractions/Configuration` project (narrow session-bootstrap surface only); `CommonConfigReaderAdapter` projects `ICommonConfigStore` onto it per platform. Merging Desktop.Abstractions into Ui.Framework was rejected (wrong direction); splitting Terminal.Abstractions was rejected (churn without isolation). Recorded in DECISIONS.md ADR-009. #453 closed the audit's duplicate claim: the two contracts are a read/write vs read-only capability split, not one contract twice — the reader now returns `Maybe<ModelRef>` instead of a pair of nullable strings, and `CommonConfigContractRules` is the guard.
- [ ] Pre-existing Avalonia 12 headless test failures: 3 tests (`MarkdownRenderer_SetMarkdown_DoesNotThrow`, `CodeBlock_Default_Code_IsEmpty`, `TypewriterStreamingText_CanSet_Text`) fail with "Stack empty" in `SetInheritanceParent`. Needs investigation — likely an Avalonia.Headless bug.
- [ ] IPC tests: 8/35 failing — timing issues with named-pipe disposal on Linux.
- [ ] **Two live file log sinks, deliberately NOT unified (#558).** `apps/Harbor.App.Cli/Logging/` (hand-rolled `ILoggerProvider`) and `src/Harbor.Logging/LoggerSetup.cs` (Serilog, used by Avalonia) both write `harbor-*.log` into `~/.harbor/logs/`. The issue proposed folding the CLI onto Serilog; that is **refused as out of scope in its own right** — unifying the two survivors is a behaviour change to two log formats, not a duplicate to collapse — and they are two different requirements sharing a goal, not two copies of one behaviour: different level model (`LogLevel` Trace..None vs `LogEventLevel` Verbose..Fatal), different line format, different exception rendering (Serilog writes the full `{Exception}` chain; the hand-rolled provider writes one `Exception:` line plus a single `Inner:` line, so a third-level inner exception is dropped), different retention owner. They are also **app-disjoint** — no process loads both, so no line is ever written twice. What #558 did fix is the third instance: a 474-line copy in `apps/Harbor.App.Avalonia/Logging/` with **zero callers**, deleted, with `FileLogSinkOwnershipRule` in `tests/Harbor.Architecture.Tests/` as the guard. Unifying the two survivors, if ever wanted, is a behaviour change to both log formats and needs its own decision.
- [ ] **Both log sinks sweep the same `harbor-*.log` glob** over `~/.harbor/logs` (`LoggerSetup.CleanupOldLogs` and the CLI's `RollingLogCleaner`), so either can delete the other's files — and Serilog additionally self-trims via `retainedFileCountLimit: 50`, so files can be deleted twice over. Pre-existing, unchanged by #558, recorded rather than fixed silently. Needs one retention owner per directory, or a per-prefix glob.
- [x] **The four legacy flat UI-state records are deleted (#597, closing the #594 item).** #594 deleted the `Harbor.Ui.Framework.Reducers` branch and left these four records behind with no writer in `src/` or `apps/`, deliberately, recording the per-record decision as an open item. #597 took the decision: all four are deleted rather than given a producer, because the live `HarborUiState` already carries every field they had (`ChatDomainState` + `HarborWorkspaceState` + `FrameworkUiState` replace the flat shape field-for-field) — a producer would have been a second way to say the same thing. Two of the four were not the "just delete the file" shape the item assumed:
  - **`SessionsViewState.cs` also declared `SessionInfo`, which is LIVE** — 9 production sites including a `new SessionInfo(...)` in the CLI's `SessionSwitchManager` and `ChatDomainState.Sessions`. The record was deleted and `SessionInfo` moved to its own file; deleting by path would have taken a live type with it, with every pre-existing gate green.
  - **`ChatViewState.cs` also declared `ChatLineViewModel` and `ToolCallViewModel` in the `State` namespace** — same simple names as the LIVE `Harbor.Ui.Framework.ViewModels` pair that all 20 consumer sites bind to, via aliases or full qualification. Zero sites bound to the State copies. Deleting them removes a duplicate-name collision, which is the #558 failure mode; `LegacyFlatTeaBranchRule` now matches them by (name, namespace) so the live pair can never be condemned with them.
  - `AppState` had two **benchmark** readers (`StateDiffingBenchmark`, `SelectorMemoizationBenchmark`). Both measure real shapes, so both were repointed at `HarborUiState` rather than deleted — the numbers now price the state every renderer actually reads.
  - `ChromeViewState`'s one live reader was a `<see cref>` from `Harbor.Desktop.Abstractions`, rewritten to describe the seam instead of naming a deleted type.

### Testing debt

- [ ] E2E test coverage: only 12 E2E tests across 4 apps. Need: 33+ component tests with VLM content verification.
- [ ] No integration tests for plugin compilation against real-world plugin sources (only the hello-world sample).
- [ ] No load tests for concurrent multi-session scenarios.
- [ ] No screenshot-diff tests for UI components.

### Documentation debt

- [ ] API docs not published yet. Decided: DocFX ([ADR-017](adr/ADR-017-docs-site-docfx.md));
  metadata lane for `Harbor.Abstractions` + `Harbor.Abstractions.Contracts` wired and
  CI-validated, static assembly publishes to Pages on `master` behind the
  `HARBOR_PAGES_ENABLED` opt-in (Pages not enabled yet). Full `docfx build` with
  generated member pages is CI-proven by `.github/workflows/docs-site.yml` (#431 D4);
  XML-doc coverage gate landed (D3, 494 members / 97.0%). Still open: README link
  after the live URL (needs the first green Pages deploy).
- [x] Per-project READMEs: **55/55 `src/` projects** have a README, enforced by
  `ReadmeCoverageTests` in `tests/Harbor.Architecture.Tests/` (fails the Release
  build via the `HarborArchitectureGate` target). Measured 2026-09-28 on
  `de2358f` (#430): coverage was **48/54** before the slice — 6 projects had no
  README (`Harbor.Lsp`, `Harbor.Terminal.Pty`, `Harbor.Tui.AnsiPlain`,
  `Harbor.Tui.CellForge.Engine`, `Harbor.Tui.NickConsoleEx`,
  `Harbor.Ui.Framework.Rendering`), all of them the newest subsystems. The
  earlier "32/51" figure was stale by two revisions and is replaced here by a
  check rather than a number. Template:
  [`standards/README-template.md`](./standards/README-template.md).
- [ ] README section conformance: 35 packable projects predate the template and
  are recorded in `LegacyNonConformantReadmes` (`ReadmeCoverageTests.cs`), each
  mapped to its missing sections. The list is a ratchet — a test fails if an
  entry overstates what is missing, so it can only shrink. Fix a listed README
  and drop its entry in the same PR. Audit trail and false-positive list:
  [`standards/README-AUDIT.md`](./standards/README-AUDIT.md).
- [x] Architecture decision records exist: [`docs/adr/`](adr/): `DECISIONS.md` is the log
  (ADR-001…ADR-019: production stabilization, ROP rails, ConsoleEx, sub-agent `task`,
  plugin hosting split, MCP adapter, ProviderPresets catalog, F1 Abstractions.Contracts
  decoupling, config-model-ref reader, token notation, doc-example gate, vendored HTML
  pair, CellForge widget axis, `Sessions` staying in Ui.Framework, i18n catalogue home,
  Roslyn plugin-host split, DocFX docs site, the `Harbor.Application` split
  (variant A), and the vendored SharpConsoleUI renderer leaving the product).
  The long-form records are the `ADR-0NN-*.md` files beside the log.

---

## 🎯 Killer Features (from competitor audit `docs/KILLER_FEATURES.md`)

> Historical snapshot from the August 2026 competitor audit. Paths below name
> the Avalonia desktop controls as they stood then. The desktop app has since
> moved to `contrib/desktop-avalonia/`, so those paths no longer describe the
> product build. Treat this section as dated context, not current status.

### ✅ Implemented

- Animated streaming text with typewriter cursor (`TypewriterStreamingText` control — `apps/Harbor.App.Avalonia/Views/Controls/`)
- Collapsible tool-call cards with status + duration (`ToolCallCardView`)
- Token-usage sparkline in status bar (`Sparkline` control)
- Toast notifications with slide-in + auto-dismiss (`ToastService` + `ToastNotificationsView`)
- Provider/model picker with search + auth status (`ProviderModelPickerViewModel`, `/model` rebind + provider health check from PROD-UI-0)
- Onboarding wizard with stepper dots (`OnboardingWindow.axaml`: "Progress stepper: 5 dots")
- Command palette with fuzzy filter + command/session/file sources (`CommandPaletteViewModelBase.FuzzyScore`, re-verified 2026-08-27)
- Intra-line word-diff highlighting (`DiffBlock` + dependency-free `WordDiff` LCS: word-level emphasis for 1:1 delete→add pairs; replace/insert/delete covered by `WordDiffTests` + paint-level `DiffBlockTests`)

### ⚠️ Partial

- Markdown rich editor (basic rendering, no TipTap-class editor)

### ❌ Not started

- Tab-strip with drag-reorder + close-gesture
- Worktree jump palette (Cmd-J / Ctrl+J)
- Agent pet mascot that reacts to agent state
- Image preview inline in chat
- Skill freshness pill
- Setup-guide progress ring + checklist
- Dictation / speech-to-text input
- Browser/markup overlay for screenshots

---

## 📊 Metrics

> Counts re-measured 2026-12-20 on `dev` at `efcf1b95` — see the measuring
> commands in the footnote. Re-measure before quoting. Rows that need a CI run
> to count (passing tests, warnings) are not quoted here.

| Metric | Value |
|---|---|
| .NET SDK pin (`global.json`) | 11.0.101, rollForward `latestPatch` |
| Source projects (`src/`) | 62 csproj files |
| Contrib projects (`contrib/`) | 34 csproj files, outside the product build |
| Product apps (`apps/`) | 1 (`Harbor.App.Cli`) |
| Test projects (`tests/`, csproj dirs) | 47 (incl. benchmarks + E2E harnesses) |
| Sample plugins | 2 CS-source files in `samples/plugins-cs/`; 6 sample projects in `samples/plugins/` |
| TUI projects in `src/` | 10 (Terminal.Abstractions, Tui.AnsiPlain, Tui.CellForge, Tui.CellForge.Engine, Tui.CellForge.Primitives, Tui.CellForge.Syntax, Tui.CellForge.Prompts, Tui.CellForge.CodeGen, Tui.CellForge.Effects, Tui.CellForge.Raster); product backends `plain`, `ansi`, `cellforge` (alias `consoleex`) |
| Desktop platforms | Avalonia in `contrib/desktop-avalonia/`; WPF / MAUI in `contrib/apps/` |
| Web platforms | Blazor Server (`contrib/apps/`) |
| Native LLM providers | 4 (Anthropic, OpenAI, Ollama, OpenAiCompatible) |
| JSON-config providers | 13 files in `providers/` |
| Storage backends | 3 (Jsonl, Memory, Sqlite) |

<details>
<summary>How these were measured</summary>

```bash
rg --files src -g '*.csproj' | wc -l        # 62
rg --files contrib -g '*.csproj' | wc -l    # 34
rg --files apps -g '*.csproj' | wc -l       # 1
rg --files tests -g '*.csproj' | wc -l      # 47
rg --files providers -g '*.json' | wc -l    # 13
ls samples/plugins samples/plugins-cs       # 6 projects; 2 CS-source files
```

Builtin tool and test pass counts are not in this table. They need a build or
a CI run to count honestly, and this refresh ran neither locally. Benchmark
numbers are **not** in this table either; they live only in
[BENCHMARKS.md](./BENCHMARKS.md).

</details>

---

## 🧭 Decision Log (high-level)

| Decision | Rationale | Date |
|---|---|---|
| Split `Harbor.Abstractions.Models` types into `Harbor.Domain.dll` | Domain layer should hold value objects + entities; Abstractions is just interfaces | v0.3 |
| **Reverse the split**: `Harbor.Domain.dll` renamed to `Harbor.Abstractions.Contracts` (F1 decoupling) | Full decoupling of Abstractions from external callers; see ADR-008 in [`docs/adr/DECISIONS.md`](./adr/DECISIONS.md) and commit fa8d3ae (2026-08-24). Namespace stays `Harbor.Abstractions.Models` | 2026-08-24 |
| Extract `Harbor.Ui.Framework` from `Harbor.Tui.Abstractions` | TEA + Panel system is shared by TUI and desktop GUIs; terminal-specific stuff stays separate | v0.4 (R6) |
| Per-session `UiStore` instead of singleton | User wanted concurrent agents: "agents don't stop when I switch sessions" | v0.4 (R25) |
| Move `ToolCallViewModel` to `Harbor.Ui.Framework.ViewModels` | Same VM reusable by Avalonia / WPF / MAUI / Blazor; replace `IBrush` with `string StatusBrushKey` | v0.4 (R28) |
| Create `ICommonConfigModelRefReader` in Ui.Framework | Circular dep: Desktop.Abstractions → Ui.Framework directly (plus five more `Ui.Framework.*` edges), so Ui.Framework cannot reference it back; a narrow read-only interface avoids the cycle. Named `ICommonConfigReader` until #453 corrected the stated edge and the carrier | v0.4 (R30) |
| Create `IChatViewBinder` interface | Lets `SessionManager` depend on an interface instead of `ChatViewModel` + `Dispatcher.UIThread` (Avalonia-specifics) | v0.4 (R31) |
| Decompose `MarkdownRenderer` into 4 classes | God-object (487 lines, 4 concerns) — easier to test + evolve each concern | v0.4 (R31) |
| Extract `JsonlMessageCodec` from `JsonlSessionStore` | (De)serialization is orthogonal to file I/O; codec is stateless and testable | v0.4 (R31) |

---

## 🤝 Contributing

See [AGENTS.md](../AGENTS.md) and [CLAUDE.md](../CLAUDE.md) for the working agreement.
See [docs/DEVELOPMENT.md](./DEVELOPMENT.md) for local setup.
See [docs/ARCHITECTURE_LAYERS.md](./ARCHITECTURE_LAYERS.md) for the canonical layering rules.
