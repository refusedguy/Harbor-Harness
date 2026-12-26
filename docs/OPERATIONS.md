# Operations

Install, configure, run, and fix Harbor. Build and publish lanes live in
[Development](./DEVELOPMENT.md). The design reasons live at the end of
this file.

## Five-minute start

```bash
# 1. .NET 11 SDK and a clone with the one vendored submodule
git clone --recurse-submodules https://github.com/refusedguy/Harbor-Harness.git
cd Harbor-Harness

# 2. A provider key. Kilocode offers free models with no credit card.
export KILO_API_KEY=klo_xxxxxxxxxxxxxxxxxxxxxx
export HARBOR_MODEL=kilocode/tencent/hy3:free
export HARBOR_TUI=plain

# 3. One-shot prompt, or the interactive REPL with no arguments
dotnet run --project apps/Harbor.App.Cli -c Release -- ask "Print hello world in 3 languages"
dotnet run --project apps/Harbor.App.Cli -c Release
```

The vendored submodule under `contrib/external/` is unmaintained reference
material. The product build does not need it. A normal clone without
submodules builds the CLI fine.

Common first tasks: list providers with `harbor providers`, list models
for one provider with `harbor models <provider>`, set a key with
`harbor auth set <provider> <key>`, and read the last log with
`harbor logs --last`. The interactive shell opens the first-run wizard
unless onboarding is skipped. Set `HARBOR_SKIP_ONBOARDING=1` for scripted
runs.

## Configuration: two layers

Harbor's apps share one config root and keep app-specific preferences
apart.

1. Common: `~/.harbor/config.json`. API keys, default provider, model and
   agent, storage backend, logging, permissions, plugins, network, and
   compaction. Every app reads it. A key set in the CLI is visible to the
   desktop app on its next launch.
2. App-specific: `~/.harbor/<app>.json`, one file per app. UX preferences
   only: renderer, theme, layout. The CLI reads `cli.json`. The desktop
   app reads its own file.

Environment variables override selected fields per run and never rewrite
either file. Code reads config through the config record and writes it
back through the same record. Legacy single-file config migrates on read:
fields outside the two layers move to their layer, and the old keys stop
winning silently.

Example common config:

```json
{
  "defaultProvider": "kilocode",
  "defaultModel": "kilocode/tencent/hy3:free",
  "defaultAgent": "code",
  "storageBackend": "jsonl",
  "logLevel": "Information"
}
```

## Environment variables

Defaults are what the read site uses when the variable is unset. "Config"
means the config value wins, then the built-in default. A switch is on
when set to `1` or `true`, unless the purpose says otherwise.

Provider credentials. Each provider declares its own variable in
`providers/<id>.json`. Those JSON files are the source of truth.

| Variable | Purpose |
|---|---|
| `KILO_API_KEY` | Kilocode key. Free models need no card. Not `KILOCODE_API_KEY`. |
| `ANTHROPIC_API_KEY`, `OPENAI_API_KEY`, `OPENROUTER_API_KEY` | Hosted provider keys |
| `DEEPSEEK_API_KEY`, `GROQ_API_KEY`, `MISTRAL_API_KEY`, `XAI_API_KEY` | Hosted provider keys |
| `TOGETHER_API_KEY`, `FIREWORKS_API_KEY`, `CEREBRAS_API_KEY` | Hosted provider keys |
| `OLLAMA_HOST` | Local Ollama base URL. Default `http://localhost:11434`. Ollama and vLLM need no key. |

Paths and home.

| Variable | Purpose | Default |
|---|---|---|
| `HARBOR_HOME` | Root for config, sessions, spill, traces, and plugins. Must be absolute. | `~/.harbor` |
| `HARBOR_THEMES_DIR` | Directory the theme picker scans for extra palettes | `~/.harbor/themes` |
| `HARBOR_THEME_FILE` | Theme JSON that overrides the stored theme path | `~/.harbor/theme.json` when present |
| `HARBOR_PLUGINS_DIR` | Directory the CS plugin loader reads and writes | `$HARBOR_HOME/plugins` |
| `HARBOR_MCP_CONFIG` | Explicit MCP config path | unset |

Core wiring.

| Variable | Purpose | Default |
|---|---|---|
| `HARBOR_STORAGE` | Session store: `jsonl`, `memory`, `sqlite` | config |
| `HARBOR_SESSION_TIER` | `local`, or `keyless` which scrubs provider credentials from the log | `local` |
| `HARBOR_MODE` | Host composition: `inprocess`, `ipc-server`, `ipc-client` | `inprocess` |
| `HARBOR_MODEL` | Model id in `provider/model` form | config |
| `HARBOR_TUI` | Renderer id: `plain`, `ansi`, `cellforge`. `consoleex` is a legacy alias for `cellforge`. | config |
| `HARBOR_LOGLEVEL` | Minimum console level | config |
| `HARBOR_SKIP_ONBOARDING` | Skip the first-run wizard | unset |
| `HARBOR_LAZY_TOOLS` | `0`/`off` restores the full static tool table; unset keeps lazy baseline plus ranked specialized tools | on |
| `HARBOR_LAZY_TOOL_TOP_N` | Maximum specialized tools promoted into the API tool table | `8` |
| `HARBOR_LAZY_LOAD_TOOLS` | Comma-separated deferred tool names always promoted for the session | unset |
| `HARBOR_TOOL_REPAIR` | Opt into deterministic pre-call normalization and bounded tool retries (`1`, `true`, `yes`, `on`) | off |

IPC and daemon: `HARBOR_IPC_PIPE` names the pipe or socket (default
`harbor-ipc`). `HARBOR_LISTEN` opts into a TCP listener (`uds`,
`loopback`, `tailscale0`, `all`) and `HARBOR_PORT` sets its port (default
48710). `HARBOR_MCP_OAUTH_TOKEN` carries a bearer token for remote MCP
servers and bypasses the OAuth cache.

Desktop and TUI switches: `HARBOR_SHELL`, `HARBOR_THEME`, `HARBOR_LOCALE`,
`HARBOR_TUI_RUNTIME_SWAP`, `HARBOR_NO_APPROVER`, `HARBOR_NO_AUTOTITLE`,
`HARBOR_INLINE_IMAGE`, `HARBOR_MASCOT`. Debug-only switches (demos, eval
runs, golden updates, perf reports) are off when unset and are not needed
for normal use. The full per-variable table with defaults was folded here
from the env-var reference. Read the code for the canonical spelling of
every `HARBOR_*` name: grep the source tree, not old guides.

Telemetry exports: `HARBOR_TELEMETRY_EXPORT` selects `none`, `console`,
or `file`. `HARBOR_TELEMETRY_EXPORT_PATH` sets the file sink path.

## CLI and desktop settings parity

Both clients read the same common layer. Shared settings behave the same
on both: provider, model, storage, permissions, plugins, network. App
files carry only what differs: the CLI's renderer and REPL preferences,
the desktop app's shell, theme mode, and window state. Environment
overrides apply on both clients with the same names. Parity does not mean
identical controls. A setting with no control on one client still applies
from config and environment on that client.

## Interactive shell (CellForge)

The default interactive renderer is the CellForge shell. It keeps chat in the
main column and moves sessions, panels, pickers, settings, and provider auth
into a consistent chrome with one focus model.

### Layout presets

Set `Sidebar position` and `Sidebar side` under Settings (`Ctrl+,` then
Appearance) or the `settings` keys in `~/.harbor/config.json`. Changes redraw
the shell live.

| Preset | Layout |
|---|---|
| `Left` (default) | 28-column left sidebar with `+ New session`, session search, pinned-first session rows (active marker, status glyph, relative time), and per-row actions (`Enter` open, `p` pin, `r` inline rename, `d` twice to delete with active-session guard; sessions only, panels are not listed here). It uses the same panel surface, title rule, and dot section headings as the context sidebar. Drag the sidebar border to resize between 22 and 40 columns; drag below 22 or press `Ctrl+B` to fold it into the 5-column icon rail; drag right, double-click the border, or press `Ctrl+B` to expand it. There is no permanent footer hint; the sidebar shows its focus hint only while focused. |
| `Right` | The same 28-column session sidebar docked on the right edge; `Sidebar side` switches between `Left` and `Right` without changing the other settings. Drag its chat-facing border to resize; `Ctrl+B` folds it to the right icon rail and back. |
| `Top` | One-line top strip with HARBOR, `+ New`, session search, open session tabs, and an overflow menu for the sessions picker. Each tab carries a `×` close affordance; right-clicking a tab opens `Close` / `Close others` / `Close all`. Panels follow the global placement setting. |
| `Rail` | 5-column icon rail with Harbor's custom sharp-cell icon set (3-by-2 block glyphs for Harbor, sessions, new session, search, panels, and settings) on accent tiles with an active indicator and accent focus border; no Nerd Font is required. The sessions icon opens the sessions picker, the plus starts a session, the lens searches, the panes icon toggles the last panel, and the sliders icon opens Settings. `Ctrl+B` expands it to the full sidebar. |
| `Off` | No permanent sidebar. Header buttons (`☰ Sessions`, `+ New`, `⌕`) and the sessions picker replace it. `Off` is an explicit preset; loading a hidden `showSidebar` config surfaces as `Off` instead of a silent state. |

The responsive rules: below 100 columns the sidebar folds into the header;
at 108×34 an expanded Left or Right sidebar stays beside chat; at 140×40 the
28-column sidebar and chat leave room for a 40-column side dock. Placement is
explicit and stable: the default dock is used at every width (36 columns
below 140, 40 columns at 140+), so resizing never jumps a panel between dock
and page. Full page always replaces the main area. The layout keeps at least
40 chat columns beside an open dock; a wider explicit dock or sidebar clamps
so the chat column (and the welcome card) never collapses. Long session lists
stay scrollable; the sidebar reserves no rows for panels.

Panel placement is one global setting under Settings → Panels: `Panel side`
(`Left` or `Right`), `Placement` (`Side dock` / `Full page`), and `Panel width`
(22..80 columns, `0` = auto). Placement is explicit and stable across viewport
changes; a resize changes the dock width but never switches placement. Drag the
dock's chat-facing border to resize it live between 22 and 80 columns while
keeping the 40-column chat floor; the width persists as `panelDockWidth` and is
also editable inline in Settings → Panels. The wire values for placement are
`dock` and `page`; legacy `auto` and `sidebar` configs read as `dock`.
`panelSide` is `left` or `right`. Shell presets do not overwrite the global
placement choice.

### Right context sidebar

The W16 shell also keeps the right context sidebar (session/project info,
directory, model and agent, tokens/cost/context, modified files, LSP/MCP
health, plugin slots). It spans the full main height below the header and
docks the mascot at its bottom in 3D/panel/kitty modes.

- **Width and collapse**: The expanded sidebar is 36 columns by default and
  drags between 22 and 40 columns. Drag its left border below 22 or
  double-click the border or title-row `›` handle, or press `Ctrl+Shift+B`, to
  fold it into the 5-column rail (`‹ CTX NN%`). Click the rail or double-click
  the rail border, drag left, or press `Ctrl+Shift+B` again to expand it.
  Width and collapsed state persist as `contextSidebarWidth` and
  `contextSidebarCollapsed` in `settings` and are editable under Settings →
  Appearance → Sidebar as `Context width` and `Context collapsed`.
- **Breakpoints**: the expanded sidebar stays visible only when the main
  column keeps at least 60 columns and the viewport is at least 30 rows high.
  With the default 36-column width: at 140×40 Left expanded shows it
  (28 + 76 chat + 36), and 140×40 Right shows 76 chat + 36 context + 28 right
  sidebar. At 108×34 Left or Right expanded hides it (28 + 36 leaves 44 chat),
  while 108×34 with the icon rail, Top, or Off shows it (5 + 67 + 36 or
  72 + 36), and 80×24 hides it while expanded. The collapsed 5-column rail
  fits at 108 and even at 80×24 (80 - 5 = 75 chat). The sidebar hides while a
  side panel dock is open on either edge and returns when the dock closes; a
  main-area panel page keeps it when the remaining page column still fits (for
  example 108×34 Rail).
- **Mascot fallback**: the docked mascot hides with the sidebar (including the
  collapsed rail) and the status footer takes over; `mascot: off` still
  removes both. `hints: false` hides shell hints as before.

```json
{
  "settings": {
    "sidebarMode": "always",
    "sidebarSide": "left",
    "sidebarWidth": 28,
    "contextSidebarWidth": 36,
    "contextSidebarCollapsed": false,
    "sessionsStyle": "list",
    "panelsPlacement": "dock",
    "panelSide": "right",
    "panelDockWidth": 0,
    "disabledPanels": [],
    "panelShortcuts": {},
    "mascot": "auto",
    "hints": true
  }
}
```

`sidebarMode` accepts `always`, `top`, `rail`, or `hidden` (legacy `auto`
keeps the pre-W16 layout); `sidebarSide` is `left` or `right` and applies to
the shell sidebar; `sidebarWidth` clamps to 22..40; `contextSidebarWidth`
clamps to 22..40; `contextSidebarCollapsed` folds the right context sidebar
to its rail. `sessionsStyle` is derived from `sidebarMode` (`list` for
`always`/`rail`, `strip` for `top`, `overlay` for `hidden`) so stale values
cannot silently switch layouts; `panelsPlacement` is `dock` or `page` (legacy
`auto` and `sidebar` map to `dock`) and `panelSide` is `left` or `right`;
`panelDockWidth` is `0` (responsive 36/40 default) or 22..80, clamped to leave
at least 40 chat columns. `disabledPanels` lists panel ids hidden from `Ctrl+P`, the
`/panels` picker, components, and hotkeys; unknown well-formed ids are
ignored. `panelShortcuts` maps panel ids to chord overrides such as `Alt+3`
or `Ctrl+Shift+P` (defaults are stable per panel; malformed chords and
duplicate chords fail validation). Set `mascot` to `off` to hide the mascot
and `hints` to `false` to hide keyboard hints in the shell, pickers, and
overlays. The expanded left sidebar has no permanent footer strip; its focus
hint appears only while the sidebar has keyboard focus. Keybinding help lives
in `Ctrl+P` then `Keybindings`.

### Slash commands and the Ctrl+P palette

The two surfaces are strict and disjoint:

- **Slash** (`/` at the start of the composer, or the compact popup) owns
  Prompt and Session commands only: `/model`, `/providers`, `/sessions`,
  `/agent`, `/new`, `/undo`, `/clear`, `/tree`, `/fork`, `/cd`, `/jump`,
  `/cost-alert`, `/editor`, `/auth`, `/attach`, `/queue`, `/context`, `/copy`,
  `/expand-all`, `/collapse-all`, `/skills`, `/boop`, and
  `/close-other-tabs`. `Tab` inserts the highlighted name, `Enter` runs an
  exact match or the selected row, and `Esc` closes the popup with the draft
  intact.
- **Ctrl+P** opens the centered grouped palette. An empty query shows one
  section per category: `Panels` (enabled registry panels with `● open` only
  for the painted active panel and `○ closed` otherwise, plus the effective
  shortcut), `Workspace` (`Panels`, `Toggle sidebar` (`Ctrl+B`),
  `Diagnostics view`, `Plugins`, `Permissions`), and `App` (`Settings`
  (`Ctrl+,`), `Theme`, `Keybindings`, `Help`, `Config`, `Setup`, `Renderer`,
  `TUI`, `Storage`, `Vim`, `Quit` (`Ctrl+C` twice)). Rows are compact title,
  detail, and right-aligned shortcut columns; the category is shown only as
  the section header. Typing fuzzy-filters rows and keeps matching sections
  with one header per category and no per-row category prefix. `Space`
  toggles a selected panel row without closing the palette; `Enter` opens and
  focuses it. Typing a palette-only command as an explicit slash redirects to
  `Ctrl+P`. `Ctrl+P` then `Keybindings` opens a grouped key/action reference
  by task (`Navigation`, `Panels`, `Sessions`, `Models & Auth`, `Settings &
  App`); `Ctrl+P` then `Help` opens the slash-command reference.

### Pickers, auth, and panels

- **`/model` (or `Ctrl+M`)** opens the unified model picker. It starts on the
  global `All providers` view with provider, context, `$in / $out` price per
  1M tokens, and `FREE` / `paid` columns. `←→` or a click switches the provider
  rail (`Recent`, `Favorites`, or one provider), `F` or the header toggle
  turns on `Free only`, typing searches across model/provider names, and
  `PgUp`/`PgDn`/`Home`/`End` navigate. Empty, loading, error, and no-key
  states name the next step (`/providers`).
- **`/providers`** opens the master-detail auth modal: provider list with
  status and search on the left; masked API key field on the right. Key paste
  is captured by the modal (newlines stripped, trimmed) and never reaches the
  composer; the field shows bullets only. `Tab` or a click focuses the action
  row `[↗ Open key page] [copy URL]`; `Ctrl+O` or its button opens the key page
  in the system browser, and the URL stays visible for SSH/headless use. `Enter`
  saves directly through `AuthStore` into `~/.harbor/config.json` under
  `apiKeys.<provider>`; saved state shows the bullet fingerprint, storage path,
  optional non-blocking health check, and `Done` / `Replace key` / `Remove key`
  (replace and remove ask for confirmation). Save errors keep the masked field
  and focus, show the concrete reason, and offer `Retry save` / `Copy error` /
  `Cancel`.
- **`/sessions` (or `Ctrl+S`)** opens the sessions picker: search matches title
  and metadata, `Current project` / `All projects` scope (`Ctrl+A`), groups
  `Pinned` / `Today` / `Earlier`, status gutter, relative age, `Space` preview,
  `Ctrl+R` inline rename, `Del` twice to delete, `Ctrl+P` pin, `Ctrl+N` new
  session, and busy-session guards. It has loading, empty, no-match, and error
  states with retry.
- **Panels** come from the live `IPanelRegistry`: the 10 builtins (Help, Todo
  List, Diff Preview, File Tree, Token Breakdown, Diagnostics, Logs,
  Subagents, Tools, Terminal), the opt-in skill freshness panel, and plugin
  panels. Sessions are not a panel: they live in the left sidebar or the
  sessions picker, and the sidebar owns pin/rename/delete. One panel is active
  at a time: opening or focusing another panel closes the previous one, and
  only the painted panel reports `open`. Panels open from `Ctrl+P`, the
  `/panels` picker (`Enter` opens/focuses, `Space` toggles without closing),
  `Ctrl+Shift+D`, the Rail panels icon, or their stable default shortcuts
  (`Alt+1..8` by panel id, Tools `Alt+T`, Terminal `Ctrl+backtick`). Shortcuts
  are remappable in Settings → Panels; a disabled panel
  has no active shortcut and is absent from `Ctrl+P` and `/panels`. All
  panels start closed on every launch. Placement follows the explicit global
  `Panel side`/`Placement` setting (`Side dock` or `Full page`) and never jumps
  on resize; the dock's chat-facing border resizes it live and persists
  `panelDockWidth`. Opening a panel
  from any entry point gives it key focus; the header carries a clickable
  `[x] close` affordance, and clicking outside the panel returns focus to the
  composer without closing it. `Tab` cycles composer → sidebar → active panel
  → composer; `Esc` (or `q`) closes the focused panel and returns focus to
  the composer, while an unfocused dock stays open under composer cancel
  priority. The shell pushes kitty keyboard disambiguation on entry so
  `Ctrl+Shift+D`, `Alt+1..8`, `Alt+T`, and Terminal `Ctrl+backtick` reach the
  app in Ghostty and other kitty-capable terminals, and falls back to legacy
  escape decoding elsewhere. There is no keyboard resize binding; drag the
  dock or sidebar border, or edit `Panel width` in Settings → Panels.
- **Panel content and keys**: every builtin panel paints on the sidebar `Panel` surface with accent section headings, muted hints, and a `▌` selection bar. Panels with lists keep their selection and scroll state and expose real actions:
  - **Help** selects keymap, panel, and slash rows with j/k/PgUp/PgDn/Home/End; Enter opens the selected panel or pre-fills the selected slash command; `?` closes.
  - **Todo List** selects rows, cycles the status filter with `f`, and shows done/active/pending counts.
  - **Diff Preview** selects recent changes, Enter opens a scrollable full-diff view, Esc returns to the list.
  - **File Tree** loads from the host `IFileTreeLoader` (loading, error, empty, and truncated states), keeps the full root listing visible (directories then files, dot entries after normal names), loads children lazily for expanded directories, expands/collapses in place with Enter, attaches a file to the composer as `@path`, goes to the parent with `h`, and refreshes with `r`.
  - **Token Breakdown** shows input/output bars, cache read/write with hit rate, unpriced-cost wording, and context tokens.
  - **Diagnostics** selects issues with j/k/PgUp/PgDn, filters errors with `f`, and expands origin/producer/message details with Enter.
  - **Logs** shows the shared `IDiagnosticsPanel` buffer with arrival-order scrolling, `f` level filter, `c` clear, Enter details, and `F12` toggle. Rows style muted timestamps, colored level tags (DEBUG/INFO/WARN/ERROR), level-colored messages, a colored filter legend, and a highlighted selected row.
  - **Subagents** windows its list around the cursor and opens a read-only, scrollable transcript; `r` refreshes.
  - **Tools** selects structured tool calls, filters all/active/errors with `f`, and shows arguments, result, and diff metadata with Enter.
  - **Terminal** mirrors the floating terminal scrollback with j/k/PgUp/PgDn/End and names the `Ctrl+X t` attach chord.
  The interactive shell wires the file-tree loader and diagnostics buffer into `PanelServices`; a host without either sees an explicit unavailable state rather than a fake empty list.
- **Settings (`Ctrl+,` or palette `Settings`)** uses the shared modal frame
  with categories General, Appearance, Panels, Models, Providers, Keys, and
  Advanced, header search (`/`), inline controls, immediate autosave, `*` on
  modified rows, `r` reset with confirmation, and `Esc` to close while keeping
  changes. Theme arrows preview and `Enter` commits; model and provider rows
  open the shared pickers and return to the same row; sidebar and Panels
  changes apply live behind the modal. Settings → Panels holds the global
  placement choice, `Panel side` (Left/Right), `Panel width` (22..80, `0` =
  auto), per-panel enable toggles, shortcut rows (Enter captures a chord,
  conflicts and reserved shell chords are refused with the reason, `r` resets
  the default), and an inline ASCII layout preview for 80×24, 108×34, and
  140×40 that updates on every edit.

Session tabs also close directly: click the `×` on a top-strip tab or an
expanded sidebar session row, middle-click a legacy tab, or right-click any
session tab for `Close`, `Close others` (pinned tabs survive), and `Close all`.
Closing the active tab focuses its neighbour and returns to chat when the last
tab closes.

Other useful shortcuts: `Ctrl+N` new session, `Ctrl+B` toggle left sidebar/rail,
`Ctrl+Shift+B` toggle right context sidebar/rail, `Ctrl+M` model picker,
`Ctrl+S` sessions picker, `Ctrl+Shift+D` panel toggle, `Ctrl+,` settings, and
`Ctrl+C` (aborts a running turn; two idle presses inside the quit window
exit).

## Session files

One session is one file, `<sessionId>.jsonl`, under the store directory.
Line 1 is the header. The lines after it are records in write order.

```json
{"type":"session","version":1,"formatVersion":1,"id":"…","projectId":"…","directory":"…","title":"…","agent":"…","model":"…","providerId":"…","createdAt":"…","updatedAt":"…","parentSessionId":null,"status":0,"gitBranch":null,"gitIsDirty":false,"kind":0}
{"type":"message","id":"…","parentId":null,"role":"user","createdAt":"…","payload":{…}}
{"type":"checkpoint","id":"…","messageId":"…","messageIndex":0,"createdAt":"…","label":null,"rewindOf":null,"removed":0}
{"type":"messageRating","id":"…","messageId":"…","rating":"Helpful","category":"TaskResult","createdAt":"…","note":null}
{"type":"sessionRemark","id":"…","text":"…","createdAt":"…"}
{"type":"goal","objective":"…","phase":"Active","maxRounds":3,"roundsStarted":1,"revision":2,"createdAt":"…","updatedAt":"…","blockedReason":null,"blockedCode":null}
```

Five record kinds exist. A message is what the model reads. A checkpoint
is a rewind marker. A rating is the user's rating of one message. A
remark is free text about the session. A goal is a snapshot of the
session's durable goal. The message read path skips the other four, so
feedback never reaches the model by construction, not by filtering.

The header carries two versions. `version` is the header record shape
(always 1). `formatVersion` is the generation of the whole file contract.
Generation V0 is a legacy header with no format marker. V1 is current and
is what this build writes. The growths so far were all additive (new
record kinds, one header field, a derived reader view), which is why one
generation covers them. A reader walks the chain from the file's
generation to current, one step at a time. A missing step is an error,
never a guess. A file from a newer generation is refused everywhere it
could be read, with the version named in the message. The session listing
is the one path that cannot refuse: it skips the file and logs why, so
one unreadable file never empties the picker.

Every generation has a committed fixture in the JSONL storage tests, and
a test fails when a generation is declared without a fixture or a
migration step lacks coverage. The SQLite backend evolves on its own
schema path. Its version column holds the product version, not a format
generation. The memory backend has no file.

## Migration notes

| From | To | Action |
|---|---|---|
| DLL plugin from a sample project | Roslyn `.cs` plugin | Move the tool into `~/.harbor/plugins/*.cs` and drop the project file. The loader scans `*.cs` only. A compiled plugin must register through host code or run out-of-process under the plugin host. |
| Legacy single-file config | Two-layer config | Read once. Fields move to their layer (`config.json` common, `<app>.json` app-specific). Old keys stop winning after the migration read. |
| Older session file (no format marker) | Current generation | Automatic on read. The chain upgrades the header in memory and the writer upgrades it on disk at the next rewrite. |
| Session file from a newer build | This build | Refused with the version named. Move the file aside or upgrade the build. No partial read happens. |

## Troubleshooting by symptom

| Symptom | Check |
|---|---|
| `SDK not found`, or a version below 11 | `dotnet --version` must resolve to 11.x. `global.json` pins the band. Install the .NET 11 SDK. |
| Restore fails with NU1603 | Run `dotnet restore --force`. Compare the pinned version and the failing project file. |
| Clone misses `contrib/external/ConsoleEx` | Clone with `--recurse-submodules`. The tree is unmaintained and not needed for the product build. |
| "API key not found" | The variable must match the provider's declared auth variable. Kilocode is `KILO_API_KEY`. List loaded providers with `harbor providers`. |
| Provider request returns 404 | Check `baseUrl` and `modelsUrl` in the provider JSON. Confirm the model id with `harbor models <provider>`. A free-tier id can differ from the declared default. |
| Session or plugin state is not written | Harbor writes under `~/.harbor/`: sessions, plugins, logs, traces. The current user must create and write that tree. |
| Plugin fails with a CS error | Read the compiler line in `~/.harbor/logs/harbor-cli-*.log`. CS0103 is a missing using. CS0246 is an assembly the loader did not load. CS0161 is a missing return. CS1729 is an old signature. |
| TUI falls back to plain or paints nothing | `HARBOR_TUI` must name a registered renderer. Unknown values fall back with a warning. Unset it for the default. |

For a failure not in this table, read the most recent log with
`harbor logs --last` and check the flight recorder traces under
`~/.harbor/traces/`. The recorder design is in
[Development](./DEVELOPMENT.md).

## FAQ by printed message

Search this table by the exact text Harbor printed. A variable part is
written `<name>`.

- "API key not found. Set $NAME or pass --provider-api-key." The provider
  has no credential at request time. Set the named variable, or store the
  key with `harbor auth set <provider> <key>`. Kilocode's variable is
  `KILO_API_KEY`, not `KILOCODE_API_KEY`. That spelling is the most common
  cause.
- "No API key for 'provider'." The auth store has no key for that id.
  Run `harbor auth set`, or set one of the listed variables. Confirm the
  id with `harbor providers`. A typo looks identical to a missing key.
- "Unknown tool: 'name'." The model called an unregistered tool. Check
  the spelling. For an MCP tool, confirm the server started and listed
  its tools. For a plugin tool, confirm the plugin compiled. The
  structured code is `TOOL_NOT_FOUND`. See [Reference](./REFERENCE.md).
- "Model 'model' not found in provider 'provider'." The configured id is
  not in the provider catalog. List real ids with
  `harbor models <provider>`. A 404 from the models endpoint means the
  base URL in the provider config is wrong.
- "Unknown HARBOR_TUI 'value'; falling back to 'backend'." The value is
  not a registered renderer. Use `cellforge` or `plain`. An unknown value
  warns and falls back. It does not stop Harbor.
- "Unknown renderer backend 'id'." A renderer swap asked for an unknown
  id and was not applied. Retry with a registered id, or unset the
  override.
- "TOOL_PERMISSION_DENIED: Permission denied." A permission rule refused
  the call. The tool never ran and no state changed. Read the rule name
  in the trace record for the decision. See [Examples](./EXAMPLES.md).
- CS0103, CS0246, CS0161, CS1729 in a plugin. A missing using, an
  unloaded assembly, a missing return, or an old constructor signature.
  The full compile log is under `~/.harbor/logs/`. A CS-source plugin can
  only use assemblies Harbor already loaded. For anything else, ship a
  DLL plugin. See [Plugins](./PLUGINS.md).
- "SDK not found." The resolved SDK is older than the pinned 11 band.
  Run `dotnet --version` and install the 11 SDK.
- NU1603. NuGet resolved a different version than the project asked for.
  Force a restore, then compare the pin and the project file.

## Getting help

GitHub Issues is the support channel. Read the troubleshooting table
above first, then the FAQ by printed message. A useful bug report
carries: the Harbor version, the provider and model, the exact error
text, the relevant config (keys removed), the last log lines, and about
five trace lines from `~/.harbor/traces/<session-id>.jsonl`. A report
with a repro shape ("this prompt, this provider, this file") gets an
answer in one round. A report that only says "it broke" gets a request
for the same data, which wastes the round. Response expectations are
best effort. Maintainers triage by reproducibility first.

## Sandbox and permission model in brief

Harbor runs tools in-process with permission rules in front of them. The
defense is the ruleset, not a sandbox: path rules confine file tools,
command rules deny destructive shapes, and every tool declares a safety
profile the policies derive from. A competitor comparison of sandboxing
approaches (runtimes that jail the whole process, OS-level sandboxes,
network registries) concluded Harbor should keep the ruleset model and
record decisions, rather than bolt on a second execution boundary it
cannot inspect. The flight recorder now records each decision with the
exact rule that fired. The decisions are recorded in
[SECURITY.md](../SECURITY.md).

## Design FAQ

Why .NET 11 and NativeAOT, not a Node or Bun harness. The Node-based
comparison measured about 1 GB of idle memory, mostly runtime, grammars,
and SDKs. NativeAOT removes the JIT and its code cache. The core is
AOT-ready. Interactive renderers and the Roslyn plugin loader stay JIT
because they need it.

Why storage is JSONL-first when SQLite exists. A session log is
append-only, human-readable, and diffs in git. SQLite is one of three
selectable stores behind the same interface, chosen explicitly with
`HARBOR_STORAGE`. The default path stays portable and inspectable.

Why operations return results instead of throwing. A missing file, a bad
argument, and a denied permission are normal agent-loop outcomes. The
result type keeps them in the contract and composes without try/catch.
Masking an error as null and unwrapping without checking are both crash
paths the type removes.

Why plugins compile from `.cs` source, and why that fails under AOT. A
dropped-in source file is the lowest-friction extension path: no
project, no build step. Roslyn needs a JIT, so the path is JIT-only.
Under NativeAOT the supported paths are DLL plugins and the
out-of-process host.

Why the old TUI plugin seam is closed. The host collects registrations
and never paints through that seam, so a view registered there never
appears. Keeping a dead extension point alive teaches authors a path
that cannot work. Panels use the panel plugin seam. Cell-level widgets
are built in-tree by the renderer that owns the layout.

Why only two renderers ship. One fullscreen cell-diff renderer and one
streaming shape cover the product. A vendored renderer with its own
maintenance story moved to contrib, where CI neither compiles nor
publishes it. Its old id falls back to plain.

Why TUI code avoids application services. Agent state reaches a renderer
only as events. A view that called application services directly would
force a second code path at the two-process split. TUI assemblies
subscribe to typed events and keep their own view models.

Why Newtonsoft.Json, EF Core, and xUnit are banned. The first two defeat
the AOT publish. System.Text.Json with source-generated contexts and raw
data access replace them. One test framework keeps discovery and CI
uniform. See [Quality and guards](./QUALITY_AND_GUARDS.md).

Why docs changes have their own workflow. The main workflow ignores
markdown, so a docs-only change would otherwise get no signal. The docs
lane checks links, anchors, shape, and stale facts in seconds. Removing
the ignore would make a typo wait behind a full build.

## Release checklist

A release is a `v*` tag plus a GitHub Release. One manual dispatch builds
the five archives, creates the annotated tag, and publishes the Release
from those archives. This section covers what a human checks before the
dispatch and verifies after it.

Before the dispatch:

- `dev` is green at the release commit: zero-warning Release build,
  passing test shards, passing docs gates. Gate names and floors are in
  [CI gates](./CI_GATES.md).
- The AOT publish still works. The publish job runs the release recipe
  and executes the published binary.
- The NuGet library set still packs and validates. Publishing to
  nuget.org is not wired, so this is a build check only.
- The changelog section for the version exists, or release notes fall
  back to a bare commit list. Add one fragment under
  `changelog/fragments/` per user-visible change.
- `Directory.Build.props` carries the version the dry run should print.

Dry run the matrix first. A dispatch without `tag` never creates a tag or
a Release. It publishes and smokes every RID, then keeps the archives as
the `harbor-release-dryrun` artifact with `SHA256SUMS.txt` and a
`version.txt`.

```bash
gh workflow run release.yml --ref dev
gh run list --workflow release.yml --limit 1
gh run view <run-id>
```

The matrix ships `linux-x64`, `win-x64`, `win-arm64`, `osx-arm64`, and
`osx-x64`. `linux-arm64` and `linux-musl-x64` are deliberately excluded.
Every archive carries `providers/*.json` beside the binary, because
provider registration reads those files from disk.

Publish the release with a tagged dispatch on the commit to release:

```bash
gh workflow run release.yml --ref dev -f tag=vX.Y.Z
```

The dispatch validates the tag, builds and smokes the five RIDs once,
creates the annotated tag at the dispatched commit, and creates the
GitHub Release from those archives plus `SHA256SUMS.txt`. It refuses a
tag or Release that already exists. Review the run log and the Release
after it completes.

A manually pushed `v*` tag does not rebuild binaries. When the Release
does not exist yet, the tag push reuses the validated
`harbor-release-dryrun` artifact from a successful dispatch on the same
commit whose `version.txt` matches the tag version, re-checks every
archive hash, and creates the Release from those bytes. A tag without
that evidence fails before the Release is created. When the Release
already exists, the tag push is a no-op.

After release: the Release carries one archive per RID plus
`SHA256SUMS.txt`. An extracted archive runs from a fresh directory and
resolves providers from the files beside the binary. The release notes
contain the version section, not just the commit list. If the heading
does not match, the workflow extracts nothing, so fix the
`## [version]` heading in `CHANGELOG.md` and edit the Release notes.

Ownership: green `dev` and gates belong to the maintainer on duty. The
changelog section belongs to each change author. The dry run, the tagged
dispatch, and verification belong to the release owner.
