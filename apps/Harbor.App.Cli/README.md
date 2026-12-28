# Harbor.App.Cli

The canonical CLI app for **Harbor** — the modular .NET 11 AI coding agent harness. Boots a `Microsoft.Extensions.Hosting` host, wires up every Harbor service via DI, and runs an interactive REPL or one-shot subcommands.

This was previously `src/Harbor.Cli/`. Moved to `apps/` to make the solution layout explicit: `src/` holds libraries, `apps/` holds runnable applications. The CLI is just one possible app — the sibling desktop app is `apps/Harbor.App.Avalonia`, and further terminal renderers (Spectre family, Terminal.Gui, Termina, RazorConsole) live in `contrib/tui/` and compile into this CLI when enabled.

## Layer

Composition Root — depends on every Harbor library (Domain, Application, Infrastructure, Presentation) and wires them into a runnable process.

## Install

### Prerequisite: .NET 11 SDK

```bash
# Linux/macOS
wget https://dot.net/v1/dotnet-install.sh -O dotnet-install.sh
chmod +x dotnet-install.sh && ./dotnet-install.sh --channel 11.0
export PATH="$HOME/.dotnet:$PATH"
```

### Install as a .NET tool (recommended)

```bash
dotnet tool install --global Harbor.App.Cli
harbor --version
```

### Or run from source

```bash
git clone <repo>
cd harbor
export PATH="$HOME/.dotnet:$PATH"
dotnet run --project apps/Harbor.App.Cli -- --help
```

## Configure providers and API keys

Harbor ships JSON provider presets (13+ configs under `providers/`) and resolves each provider's API key through `AuthStore`
(`src/Harbor.PolicyConfig/Configuration/AuthStore.cs:33-38`). Resolution order:

1. `~/.harbor/config.json` → `ApiKeys` dictionary (written by `harbor auth` or `/auth`)
2. The provider preset's env var (e.g. `KILO_API_KEY`, `ANTHROPIC_API_KEY`, `OPENAI_API_KEY`)
3. Conventional env var (`<PROVIDER>_API_KEY`)

The onboarding wizard (`harbor setup`) stores the key for you.

Local Ollama needs no key (`HARBOR_PROVIDER=ollama`, `OLLAMA_HOST=http://localhost:11434`).

## Run

```bash
harbor [ask <prompt>|run|demo|setup|auth|config|providers|models|sessions|mcp|serve|tui|events|storage|logs|daemon|plugins|skills|headless|help|version|ipc-smoke] [--script <path>] [--loglevel <lvl>]
```

| Command          | Description                                                                  |
|------------------|------------------------------------------------------------------------------|
| *(none)*         | Interactive REPL with the selected TUI renderer (default).                   |
| `ask <prompt>`   | One-shot: run the prompt through the agent loop and exit.                    |
| `run`            | Verified-change chain (`task`/`change`/`accept`/`reject`/`list`).            |
| `demo`           | Scripted demo with an in-process mock LLM — no API keys (`--scene hero\|markdown\|approval\|all`, `--tui ansi\|plain\|cellforge`). |
| `headless`       | Full agent host + IPC server, no UI — blocks until SIGINT/SIGTERM (pairing QR printed). |
| `setup`          | Onboarding wizard (pick provider/model interactively).                       |
| `auth`           | Set/list stored API keys in `~/.harbor/config.json`.                         |
| `config`         | Inspect/update Harbor config.                                                |
| `providers`      | List registered providers with client-health status.                         |
| `models [prov]`  | List live models for a provider (or all).                                    |
| `sessions`       | List saved sessions.                                                         |
| `mcp`            | MCP login helper.                                                            |
| `serve`          | Start the HTTP/remote server.                                                |
| `events`         | Watch the agent event stream.                                                |
| `daemon`         | Start/stop the background headless daemon (`start\|stop\|status`).           |
| `status`         | Show daemon/host status (daemon builds only).                                |
| `ipc-smoke`      | Internal headless IPC round-trip smoke for published binaries (CI/release only). |
| `logs`           | Manage per-run log files (`--list`, `--last`, `--follow`, `--clean`).        |
| `plugins`        | List loaded plugins.                                                         |
| `skills`         | List available skills.                                                       |
| `tui` / `storage`| Print available TUI renderers / storage backends.                            |

`--script <path>` runs a `.js`/`.ts` script at startup (registers tools via `Harbor.registerTool` — see `docs/SCRIPTING.md`).

Log verbosity: `--loglevel <lvl>` (or `-ll` / `HARBOR_LOGLEVEL`). Console defaults to Information; the file log under `~/.harbor/logs/` always captures Debug.

### Interactive REPL (default)

```bash
harbor
# or
dotnet run --project apps/Harbor.App.Cli
```

`harbor attach` drives the same CellForge shell against a running daemon:
`HostBuilder.BuildClient` composes the shared `Registration.AddHarborClient`
recipe (`IpcHarborClient` + `ReconnectingHarborClient` when no client is
supplied) into the renderer-neutral `HarborClientHost` in `Harbor.Ui.App`,
which owns the connection lifecycle, event subscription/resume, store
projection and run/session/interaction controllers. Local interactive mode
uses the same helper over the full host's `InProcessHarborClient`; the TUI
host consumes `HarborClientHost` through its explicit ports and the full slash
catalog, with no `IAgent`/`ISessionStore` adapter layer.

Overlay state (toast queue, context breakdown, file picker, setup checklist,
which-key/leader chords, image viewer and the single overlay seat registry) lives
in `Harbor.Ui.App/Overlays`; `ReplFilePickerController`, `ReplContextBreakdownController`
and `SetupChecklistController` are thin CLI adapters that keep detection, file I/O,
damage/nudge effects and the CellForge paint/key forwarding.

Type messages, hit Enter to send. The default CellForge shell starts on the L1 Left layout: `Ctrl+B` collapses the sidebar to the 5-column custom Harbor icon rail (drag its border 22..40 columns, or double-click to toggle), and Settings (`Ctrl+,`) switches between Left, Right, Top, Rail, and Off presets and sets the sidebar side. Session tabs and sidebar session rows close with `×` and open a right-click `Close` / `Close others` / `Close all` menu; Settings → Panels picks the panel side (left/right), dock or full page, and panel width, and the dock border drags to resize live. `/` opens the compact Prompt/Session slash popup; `Ctrl+P` opens the grouped Workspace/App palette with `Panels`, `Workspace`, and `App` sections (panels, settings, theme, help, keybindings, quit). `/model`, `/providers`, and `/sessions` open the unified model picker, masked provider auth modal, and sessions picker. A palette-only command typed as slash redirects to `Ctrl+P`. Onboarding wizard runs on first launch if not completed yet. See [docs/OPERATIONS.md](../../docs/OPERATIONS.md#interactive-shell-cellforge) for the shell map and keybindings.

### Pick a TUI renderer

Resolved from `HARBOR_TUI` or `~/.harbor/cli.json` `defaultTuiRenderer`; the CLI-side
fallback is `spectre-tui` (or `plain` in minimal builds without Spectre — `TuiMode.cs:74-97`),
but an id that was not compiled in falls back to `plain` with a warning at runtime.

```bash
HARBOR_TUI=ansi        harbor     # streaming renderer (always compiled in)
HARBOR_TUI=plain       harbor     # no colors, pipe-safe (always compiled in)
HARBOR_TUI=cellforge   harbor     # cell-diff renderer, own input pipeline (kitty/mouse/paste)
HARBOR_TUI=spectre-tui harbor     # official Spectre widget framework (full builds only, see below)
HARBOR_TUI=spectre     harbor     # rich panels (full builds only)
HARBOR_TUI=fullscreen  harbor     # spectre fullscreen mode (full builds only)
HARBOR_TUI=terminal-gui harbor    # mature widget set, menus, dialogs, mouse (full builds only)
HARBOR_TUI=termina     harbor     # ANSI precision, 24-bit color, reactive MVVM (full builds only)
HARBOR_TUI=razor       harbor     # .razor components, hot reload (full builds only)
```

`spectre*`, `terminal-gui`, `termina`, `razor` are compiled from `contrib/tui/*` only
when `Harbor.Hosting` is built with `HarborWithSpectreTui=true` (distro builds or
`-p:HarborWithSpectreTui=true`; plain `dotnet build` / `dotnet run` does NOT include
them — those ids fall back to `plain`). `sixel`, `wpf`, `avalonia`, `maui`, `blazor`
and `notifications` are never compiled into the CLI.
One-shot commands (`ask`, `providers`, …) are always non-interactive regardless of `HARBOR_TUI`.

> **There is no `nickconsoleex` any more.** The SharpConsoleUI backend left the
> product and moved to `contrib/` (ADR-019): unmaintained, not built by CI, not
> published. `HARBOR_TUI=nickconsoleex` now resolves to the fallback backend
> with a warning naming the id it did not recognise. See
> [docs/adr/ADR-019](../../docs/adr/ADR-019-vendored-sharpconsoleui-renderer-leaves-the-product.md).

#### Interactive renderer notes

Interactive renderers own the alt-screen buffer; console logging is routed into the in-TUI
diagnostics panel (F12) instead of stdout. `cellforge` is the canonical interactive renderer:
event-driven frame loop, virtualized timeline, streaming markdown with frozen tail,
responsive shell chrome (sidebar presets, slash/Ctrl+P split, model/auth/sessions pickers,
panel dock/page), and Ctrl+C aborts the current agent turn and repeats to exit — see its
README ([../../src/Harbor.Tui.CellForge/README.md](../../src/Harbor.Tui.CellForge/README.md))
and the [interactive shell map](../../docs/OPERATIONS.md#interactive-shell-cellforge).
Enable it persistently with `"tui": "cellforge"` in `~/.harbor/config.json` or
`{ "defaultTuiRenderer": "cellforge" }` in `~/.harbor/cli.json`. The pre-rename id
`consoleex` is still accepted as an alias for all three.

See [../../docs/UI_AND_DESIGN.md](../../docs/UI_AND_DESIGN.md) for the full comparison matrix.

## Common commands (inside REPL)

CellForge keeps the two command surfaces disjoint through the single
`Harbor.Ui.App.Commands.SlashCommandCatalog`: slash (`/` at the start of the
composer) carries Prompt and Session commands; `Ctrl+P` carries Workspace and App
commands. Palette-only commands typed as a slash line redirect to `Ctrl+P`.
Renderer-neutral command handlers live in `Harbor.Ui.App.Commands.Handlers`;
TUI-only commands register through the CLI's TUI adapter seam
(`ITuiCommandSurface`/`TuiCommandContext`), while `SlashCommandDispatcher` keeps
the non-CellForge line fallback for the classic verbs. Catalog entries carry
`Availability = InteractiveOnly` for commands the plain/ANSI line loop can only
stub; its `/help` lists those separately from the runnable commands. `/model` dispatches to the
app handler; `ReplModelPickerController` is the CLI host port over the shared
store and `IHarborCatalogClient`, and `TuiModelPalette` keeps the fallback
palette path for hosts without the unified picker.
Composer/prompt state (draft buffer, history, queue, vim flags, dictation,
submit classification and session prompt-history binding) lives in
`Harbor.Ui.App.Composer` (ADR-088 S7); the CellForge `ComposerController` is
the TUI key-routing adapter and `apps/Harbor.App.Cli/Repl` keeps only the
spoken-backend/infrastructure adapters (`SessionPromptHistory`,
`PromptPipeline`). Dialog/approval state and
controllers live in `Harbor.Ui.App` (`ApprovalUiState`/`DialogUiState`/
`InteractionUiState`); `CellForgePermissionAsker` and `PlainPermissionAsker`
are thin adapters over the shared `PermissionAskFlow` mapping/description and
keep the interactive card and fail-closed plain `y/a/n` semantics.
Welcome scene choice, catalog resolution, splash lifecycle, input-card
projection and transition timing live in `Harbor.Ui.App/Welcome` (ADR-088 S12);
`ReplSettingsFlow`/`ReplWelcomePresenter` fold settings and resolve the launch
scene through `WelcomeController`, while the CellForge welcome widgets paint
and run the transition/Kitty effects.

Command-palette state, filtering, catalog projection and commit/input actions live in
`Harbor.Ui.App/Palette`; `TuiPaletteActionPort` and the `ITuiCommandSurface`
adapters connect semantic palette actions to the host, while the CellForge
`CommandPaletteView` paints and forwards keys only.

| Surface / key       | Command                         | Description                                                       |
|---------------------|---------------------------------|-------------------------------------------------------------------|
| Slash               | `/model` (`Ctrl+M`)             | Open the unified model picker (global/provider views, `$in/$out` prices, `FREE`/`paid`, `F` free-only; state/controller in `Harbor.Ui.App/ModelPicker`, CellForge `ModelPickerOverlay` paints/hit-tests/forwards keys only). |
| Slash               | `/providers`                    | Open the master-detail provider auth modal (masked key field, key-page action row, saved/error states). |
| Slash               | `/sessions` (`Ctrl+S`)          | Open the sessions picker (search, scope, groups, preview, rename, delete ×2, busy guard). |
| Slash               | `/agent <name>` (alias `/mode`) | Switch the active agent/mode.                                     |
| Slash               | `/new`, `/clear`, `/undo`, `/tree`, `/fork`, `/cd`, `/jump`, `/cost-alert`, `/editor`, `/auth`, `/attach`, `/queue`, `/context`, `/copy`, `/expand-all`, `/collapse-all`, `/skills`, `/boop`, `/close-other-tabs` | Session and prompt commands. |
| Ctrl+P palette      | `Panels` section: enabled registry panels (one active; `● open` only for the painted panel, `○ closed` otherwise, plus the effective shortcut); `Workspace` section: Panels, Toggle sidebar (`Ctrl+B`), Diagnostics view, Plugins, Permissions; `App` section: Settings (`Ctrl+,`), Theme, Keybindings, Help, Config, Setup, Renderer, TUI, Storage, Vim, Quit | `Enter` opens/focuses, `Space` toggles without closing; `/panels` picker matches this. |
| Settings → Panels   | Panel side, placement, width, enable toggles, shortcuts | Global explicit `Panel side` Left/Right, `Side dock` / `Full page` (no resize jump), `Panel width` 22..80 or `0` = auto; disable panels; capture/remap/reset shortcuts; inline layout preview, applied live. The dock border also drags to resize and persists `panelDockWidth`. |
| Direct keys         | `Ctrl+N`, `Ctrl+Shift+D`, `Tab`, `Esc` | New session, toggle active panel (opens focused), cycle composer → sidebar → active panel → composer, close the focused panel or top layer and return focus to the composer. Panel headers carry a clickable `[x] close`; session tabs carry `×` and a right-click `Close` / `Close others` / `Close all` menu; kitty-capable terminals receive keyboard disambiguation so `Ctrl+Shift+D`, `Alt+1..8`, Tools `Alt+T` and Terminal `Ctrl+backtick` work in Ghostty. |

Panel shortcuts use stable per-panel defaults (`Alt+1..8`, Tools `Alt+T`,
Terminal `Ctrl+backtick`) and can be remapped in Settings → Panels. Disabled panels
are removed from `Ctrl+P`, `/panels`, and hotkeys. All panels start closed on
launch; no keyboard resize binding exists because the dock and sidebar borders
drag directly, with widths persisted. Inside a focused panel, lists share
`j/k` or arrows, `PgUp/PgDn`, and `Home/End`; each panel shows its own Enter,
filter, refresh, and detail keys in its footer hint. Panels paint on the
sidebar `Panel` surface with accent section headings, muted hints, status
colors, and a `▌` selection bar. Panel rows come from
`Harbor.Ui.App.Panels.PanelRowCatalog`; `/jump` worktree rows and panel data
cross the `IHarborPanelDataClient` role through `HarborClientHost.PanelData`.

The `Ctrl+P` palette shows one section header per category (`Panels`,
`Workspace`, `App`) with compact title, detail, and right-aligned shortcut
columns. An empty query lists every section; typing filters the rows and keeps
matching sections in the same order without repeating the category on each row.
`Keybindings` in `Ctrl+P` opens a concise task-grouped key/action reference
(`Navigation`, `Panels`, `Sessions`, `Models & Auth`, `Settings & App`); `Help`
opens the slash-command reference. Messages are persisted to the session store as the
conversation runs (`DefaultAgent.AppendMessageAsync`), so nothing is lost on
exit; compaction runs automatically when the context grows (see
`CompactionService`).

## Troubleshooting

### Missing API key error names every tried source

You didn't set a key for that provider. Run `harbor auth` (or `harbor setup`),
set the preset env var listed in the provider's JSON config (e.g. `KILO_API_KEY`), or
write it into `ApiKeys` in `~/.harbor/config.json`.

### `Error: 401 Unauthorized`

API key is wrong, expired, or doesn't have access to the requested model. Verify with `curl`:

```bash
curl https://api.anthropic.com/v1/messages \
  -H "x-api-key: $ANTHROPIC_API_KEY" \
  -H "anthropic-version: 2023-06-01" \
  -H "content-type: application/json" \
  -d '{"model":"claude-sonnet-4-5","max_tokens":16,"messages":[{"role":"user","content":"hi"}]}'
```

### TUI looks broken on Windows cmd.exe

Use Windows Terminal. Legacy conhost doesn't render ANSI escapes correctly.
CellForge additionally requires VT input/raw-mode bring-up on Windows (falls back to legacy automatically).

### Plugin load failed with Roslyn error

Check the compile error in the log (`HARBOR_LOGLEVEL=Debug`, or `harbor logs --follow`). Most common: missing `using` directive, or plugin references a type from an assembly the host doesn't expose.

### Session history piling up

Sessions accumulate in storage. Use `/sessions` to see them; start fresh or adjust
compaction settings — long context is folded into anchored summaries automatically.

## Project structure

```
apps/Harbor.App.Cli/
├── Program.cs                  # Entry point: thin dispatcher over subcommands + ReplRunner
├── Hosting/
│   ├── HostBuilder.cs          # Microsoft.Extensions.Hosting bootstrap, DI registration (+ partials CliConfig/Logging)
│   ├── TuiMode.cs              # Renderer id resolution, interactive vs non-interactive classification
│   ├── CellForgeModule.cs      # DI wiring for the CellForge renderer frame owner
│   └── Adapters.cs             # Renderer writer/reader adapters for commands & wizard
├── Repl/
│   ├── ReplRunner.cs           # Interactive + ask driver (delegates rendering to the active TUI)
│   ├── CellForgeReplRunner.cs  # Event-driven frame-loop runner when CellForge is active
│   ├── ReplSessionPickerController.cs # Thin picker adapter over Ui.App SessionPickerController
│   ├── SessionStoreHarborSessionClient.cs # Local ISessionStore -> IHarborSessionClient adapter
│   └── SlashCommandDispatcher.cs # /help, /model, /agent, ... dispatch
├── Commands/                   # Top-level ICommand impls: daemon, status, logs, config, auth
├── Configuration/
│   ├── CliConfig.cs            # ~/.harbor/cli.json (default renderer, disabled tools, ...)
│   └── ConfigValueSetter.cs    # /config set key table
├── Logging/                    # File + console logging managers
└── Harbor.App.Cli.csproj
```

## Dependencies

Composition root — references every Harbor library, grouped per build flavor
(`Harbor.App.Cli.csproj:145-224`):

- Always: `Harbor.Abstractions`, `Harbor.Application`, `Harbor.Registries`, `Harbor.Hosting` (+ transitively Domain/Application layers), `Harbor.Desktop.Abstractions`, `Harbor.Tools.Builtin`
- Always: storage `Jsonl` + `Memory`; providers `Ollama`; renderers `Tui.AnsiPlain`, `Tui.CellForge` (+`CellForge.Engine`)
- Always: IPC quartet `Harbor.Ipc.{Abstractions,InProcess,Server,Client}` (mode via `HARBOR_MODE`: `inprocess` | `ipc-server` | `ipc-client`)
- `HarborWithPlugins=true`: `Harbor.Plugins.{Runtime,Storage,Compilation,Instantiation,Registration,Hosting}`
- `HarborWithAllProviders=true`: `Harbor.Storage.Sqlite`, `Harbor.Providers.{OpenAiCompatible,Anthropic,OpenAI}`
- `HarborWithSpectreTui=true` (default): contrib renderers `contrib/tui/Harbor.Tui.{Spectre,Spectre.Fullscreen,SpectreTui,TerminalGui,Termina,RazorConsole}`
- `Microsoft.Extensions.Hosting`, `Microsoft.Extensions.Http`

Scripting was moved out of the main CLI: `--script` lives in `contrib/scripting` and reports as unsupported here.

## See also

- [../../docs/OPERATIONS.md](../../docs/OPERATIONS.md)
- [../../docs/DEVELOPMENT.md](../../docs/DEVELOPMENT.md)
- [../../docs/UI_AND_DESIGN.md](../../docs/UI_AND_DESIGN.md) — sibling GUI apps
- [../../docs/PLUGIN_DEVELOPMENT.md](../../docs/PLUGINS.md)
- [../../docs/REFERENCE.md](../../docs/REFERENCE.md)
