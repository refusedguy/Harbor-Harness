# UI debug and gallery

The headless CellForge UI debug tool renders the real screen stack without an
LLM, API key, terminal, or display. It drives `ChatScreen`, `LayoutTree`,
`ScreenSession`, `UiStore`, the panel registry, overlays, settings, the shell
layout model and the welcome stage directly, then writes deterministic JSONL
snapshots, plain and ANSI frames, PNG screenshots, grouped contact sheets, an
HTML gallery and a manifest.

Use it to inspect every screen and state visually, reproduce layout or paint
bugs, and review extreme states before touching the interactive TUI by hand.
For real Ghostty window captures and the PR sticky-comment contract, see
[UI_ARTIFACTS.md](./UI_ARTIFACTS.md).

## One-command usage

The installed binary (or a CI-built `Harbor.App.Cli` binary) exposes the same
tool as `harbor ui-debug`, `harbor ui`, and the historical spelling
`harbor ui debug`:

```bash
# list every built-in scenario, group and matrix summary
harbor ui-debug --list

# render the full matrix to a browsable bundle (default out: ./harbor-ui-debug)
harbor ui-debug --all --out /tmp/harbor-ui-debug

# render one scenario, a glob, or one group
harbor ui-debug --scenario welcome-legacy-140x40 --out /tmp/ui-one
harbor ui-debug --scenario 'panel-*' --out /tmp/ui-panels
harbor ui-debug --group panels --out /tmp/ui-panels

# execute the matrix and fail on matrix gaps or scenario failures, write nothing
harbor ui-debug --validate
harbor ui-debug --validate --scenario 'panel-*'

# compatibility aliases
harbor ui --all --out /tmp/harbor-ui-debug
harbor ui debug --group regression --out /tmp/ui-regressions
```

`tools/ui-artifacts/ui-gallery.sh` wraps the same command when a specific
binary must be passed:

```bash
tools/ui-artifacts/ui-gallery.sh \
  --cli /path/to/Harbor.App.Cli \
  --out /tmp/harbor-ui-debug
```

JSON scenario files keep the original contract:

```bash
harbor ui-debug scenario.json --output snapshots.jsonl
harbor ui-debug scenario.json --present --hold 600 --linger 8000
harbor ui-debug scenario.json --out /tmp/ui-one
```

`--output FILE` writes the legacy JSONL stream; `--present` paints through the
CellForge terminal backend; `--out DIR` writes the full deterministic artifact
bundle. An external editor or test can still call `CafUiDebugCommands.Run`.

## Internal owners

The harness lives in the non-packable `Harbor.Tui.CellForge.UiDebug` project
(ADR-088 Phase 1). `Harbor.Tui.CellForge` does not reference it; the renderer
grants the harness `InternalsVisibleTo` as the explicit seam, and
`Harbor.App.Cli` references it only in developer builds (the AOT and shipping
publish set `HarborWithUiDebug=false`).

`UiDebugSession` is the composition entrypoint used by the gallery and CLI
commands; its collaborators own the harness state:

- `UiDebugHost` wires the real screen/session stack, overlays, panel services,
  settings and mascot pack updates, and owns theme/motion/mascot overrides and
  resize/context/session state.
- `UiDebugStepExecutor` (with `UiDebugStepExecutor.Panels`) applies scenario
  steps and owns stream ids and sub-agent sequence state; `UiDebugInputRouter`
  routes keys, text, mouse and scroll; `UiDebugStepParser` parses and
  normalizes the scenario DSL.
- `UiDebugFrameRenderer` owns the frame counter, damage tracker, viewport
  scratch buffers and renderer statistics; `UiDebugSnapshotCapturer`,
  `UiDebugTreeBuilder` and `UiDebugTimelineCapture` capture snapshots, panels,
  damage, timeline and the ownership tree; `UiDebugCaptureHelpers` holds shared
  text matching and geometry helpers.
- `UiDebugCopyTracker` owns copy hit regions and clipboard state;
  `UiDebugHostSupport` holds the deterministic clock, recording backends,
  null event bus and palette overlay layer. The shared keybinding reference
  rows live in `Harbor.Ui.App/Palette/KeybindingsCatalog.cs` (used by both the Ctrl+P
  command and the debug palette).

## Output bundle

The output directory contains:

| Path | What it is |
|---|---|
| `manifest.json` | machine-readable index: scenario metadata, tags, frame dimensions, SHA-256 fingerprint of the rendered text, frame image paths, group counts, contact sheet pages, coverage tag values, validation status and errors |
| `index.html` | self-contained HTML gallery grouped by scenario group, with clickable screenshots, contact sheets, tags, descriptions and links to frame files |
| `frames/<id>.jsonl` | one `UiDebugSnapshot` JSON object per rendered frame, same shape as the legacy `ui-debug` stream |
| `frames/<id>.txt` | plain text frame dumps with frame and geometry headers |
| `frames/<id>.ansi` | ANSI truecolor/256-color frame dumps from the cell grid |
| `screenshots/<id>-fNN.png` | deterministic PNG per rendered frame from the painted cell grid |
| `contact-sheets/<group>-NN.png` | deterministic contact sheet pages, up to six scenarios per page, tiling each scenario's final frame with its id |

No wall-clock timestamp or random id is written into the manifest, HTML, PNG
pixels or frame text, so two runs of the same scenario produce byte-identical
artifacts. The manifest fingerprints the text rendering of each frame.

## Diffing two galleries

`tools/ui-artifacts/gallery_diff.py` compares a baseline and a candidate
`harbor ui-debug --all --out ...` directory without a browser or display:

```bash
python3 tools/ui-artifacts/gallery_diff.py \
  --baseline /home/nbook/Projects/tmp/ui-before \
  --candidate /home/nbook/Projects/tmp/ui-after
python3 tools/ui-artifacts/gallery_diff.py --baseline A --candidate B --json --max 50
python3 tools/ui-artifacts/gallery_diff.py --self-test
```

It compares `manifest.json` semantically (fields, counts, scenario frame
fingerprints), SHA-256 sets for `screenshots/*.png` and
`contact-sheets/*.png`, and frame `.txt`/`.ansi` dumps. Frame `.jsonl` dumps
are skipped because they contain non-deterministic renderer `frameMs` timings.
The text output prints compact counts plus the first `--max N` differences
(default 20); `--json` emits the same data with totals and
`differencesTruncated`. Exit codes: 0 equal, 1 differences, 2 invalid or
missing directory/manifest. The self-test builds synthetic bundles covering
equal, changed screenshot, missing/extra files, manifest mismatch, frame diff,
and invalid directories. Two real galleries can share identical screenshots and
contact sheets yet still report a manifest/frame difference, for example when
a rendered text fingerprint or animation-dependent state differs.

## Scenario matrix

The built-in catalog is code-defined in
`apps/Harbor.App.Cli/Commands/UiDebugGallery.cs`. Tags carry the matrix
dimensions, and `--validate` and `--all` fail if a required dimension, panel,
settings category or regression state is missing. Current coverage:

| Group | What it renders |
|---|---|
| `welcome` | legacy welcome splash and full welcome stage across every welcome scene, backdrop, effect setting, mascot candidate, reduced motion, narrow/108/140/180 sizes, legacy and stage Kitty scenarios, plus legacy quip/mascot overlap checks; shell welcome frames hide the left sessions sidebar and context sidebar until the first prompt |
| `mascot` | all 21 mascot visual states docked in the expanded context sidebar, all art styles, footer, compact, disabled and Kitty workspace modes |
| `workspace` | empty, conversation, streaming, thinking, tool running/done/error, approval and decision, agent error, high context, cache jackpot, compacting/compacted, reconnecting, info/success/warning/error toasts, copy toast, GFM markdown tables (regular, wide aligned, long collapsed and expand-all expanded), markdown inline formatting, headings/lists, code block, collapsed and expanded inline edit diff, long scrolled history, system notices, confirm/select/approval dialogs, narrow and ultrawide layouts |
| `settings` | every `SettingsCatalog.CategoryTitles` category (General, Appearance, Panels, Models, Providers, Keys, Advanced), search and no-match, editing (value and number), theme preview, reset confirmation, shortcut capture, panels dock and page preview, full-page narrow layout and live sidebar preset change flow |
| `palette` | Ctrl+P launcher, default catalog, grouped root catalog (Panels/Workspace/App), search, no matches, panels picker and filter, keybindings and filter, narrow |
| `panels` | every registered builtin panel in the right dock, as a full page, and as a narrow 80x24 page, with data-driven panel setup; scenarios are generated from `HarborPanelCatalog.CreateDefault()` so a panel added or removed (the sessions panel was removed in #4381) follows the registry without leaving a stale assertion; Diff Preview detail covers dock/full-page/split widths |
| `overlays` | model picker (ready, loading, error, empty, search, narrow), sessions picker (ready, loading, error, empty, all projects, preview, rename flow, narrow), provider auth (entry, saved, error, local, unavailable, save flow, narrow), context breakdown, file picker, confirm/select/alert/prompt/approval dialogs and narrow dialog |
| `layout` | all five shell presets (left, right, top, rail, off) at 140x40, 108x34 and 80x24; context sidebar expanded, collapsed rail, rail preset combinations and hidden narrow; panel dock and full page; tabs multi/dirty/pinned/error/many/narrow; legacy split layout |
| `themes` | harbor-dark, harbor-light, harbor-warm, harbor-cool, plus reduced-motion workspace |
| `sizes` | 80x24, 108x34, 140x40 and 180x48 |
| `interactions` | welcome to workspace, Ctrl+P search and commit, panel open/resize/close, panel page open/close, todo filter, logs filter/detail, diff detail and inline expand, file tree navigation, diagnostics filter/detail, tools detail/filter, subagents transcript, sessions panel, tabs open/switch/close and pin/activate, subagent card transcript, context open/close, dialog open/close, copy toast expiry, panel close/reopen, settings layered Esc back flow |
| `regression` | owner-reported states: mascot/welcome overlap (wide and narrow), welcome hiding sessions and context sidebars, sidebars squeezing the welcome stage, panel dock/page layouts, settings category naming, narrow layout presets |

The gallery prepends deterministic demo sessions and an active session tab to
fixtures unless a scenario tests tab behavior itself, so ordinary workspace,
panel, settings and overlay frames show realistic session rows instead of the
empty `(no sessions)` shell. Mascot fixtures default to the 3D product default
(with explicit footer/compact/off/Kitty variants). Shell welcome frames hide
both the left sessions sidebar and the right context sidebar until the first
prompt; `panel-diagnostics-page` and other shell scenarios keep the context
sidebar mascot dock visible at sizes where the sidebar fits.

Panel scenarios are data-driven from the panel registry: each scenario sets up
session history, tool calls, diagnostics, file tree data, logs, stats or demo
sessions as needed, then opens the panel through the real panel dock.

## Kitty / hi-res debug capture

A scenario with `"kitty": true` (and normally `"mascot": "kitty"`) enables the
real Kitty inline-image protocol in the headless host instead of the probed
environment fallback. The host wraps `ScreenSession.Images` in a deterministic
debug sink that records the raw PNG bytes from every Kitty placement and the
placement cell rectangle. Legacy welcome mascots, workspace mascot docks and
full welcome-stage Kitty tiles all use this path. Snapshots carry the captured
placements (`images[].pngBase64`) and the PNG rasterizer decodes and composites
them into `screenshots/<id>-fNN.png` and contact sheets over the painted cell
grid, so a Kitty scenario is visibly hi-res rather than cell fallback labeled
Kitty. The path is deterministic (same scenario produces byte-identical
placements and PNGs).

tmux blocks Kitty graphics passthrough, so the real-terminal Kitty evidence
does not go through tmux. The CI `kitty-gallery` job runs
`harbor ui-debug --scenario <id> --present` directly in Ghostty under Xvfb
for every gallery scenario (four shards), screenshots the real window, and
uploads `kitty-gallery-shard-<n>-<run_id>` artifacts with deterministic
`screenshots/<id>.png` names. Use `--scenario ID|GLOB --present` or
`--all --present` for manual Ghostty checks; see
[UI_ARTIFACTS.md](./UI_ARTIFACTS.md) for the capture tooling. The headless
`kitty: true` scenarios remain the deterministic internal compositor tests,
not real-terminal Kitty captures.

## Scenario JSON extensions

Scenario files accept the original fields plus:

| Field | Purpose |
|---|---|
| `shellPreset` | W16 shell preset: `left`, `right`, `top`, `rail`, `off` |
| `sidebarWidth` | expanded sidebar width (22..40) |
| `contextWidth` | right context sidebar width |
| `contextCollapsed` | fold the right context sidebar to its rail |
| `panelsPlacement` | `dock` or `page` |
| `panel` | open and focus a registered panel id at startup |
| `overlay` | open an overlay at startup: `settings`, `modelpicker`, `sessionpicker`, `providerauth`, `context`, `filepicker`, `palette` |
| `welcomeStage` | paint the full W15/W16 welcome stage instead of the legacy splash |
| `kitty` | force the real Kitty inline-image protocol with deterministic PNG capture/compositing for kitty scenarios (headless compositor evidence; real Ghostty captures come from the CI `kitty-gallery` job) |

New scripted ops include `openpanel`, `closepanel`, `resizepanel`,
`paneldir`, `demosessions`, `diagnostics`, `settingscategory`, `settingssearch`,
`openmodelpicker`/`modelpicker`, `opensessionpicker`/`sessionpicker`,
`openproviderauth`/`providerauth`, `opencontext`/`contextbreakdown`,
`openfilepicker`/`filepicker`, `closeoverlay`/`closemodal`, `redraw`
(alias `damageall`, forces a full-scan frame so synthetic animation and
wall-clock present mode cannot hide changes behind stale damage hints), and
palette variants via `palette`/`openpalette` with `name` (`launcher`,
`default`, `panels`, `keybindings`) or structured `paletteItems`. `opendialog`
defaults to a confirm dialog (`OK`/`Cancel`, no duplicate option row); pass
`options` for a real select list, or `kind` (`alert`, `prompt`, `multiline`,
`select`, `approval`) with `tool`, `args` (file path), `message` and `output`
(unified diff) for the approval modal. Existing ops such as
`frame`, `key`, `text`, `mouse`, `resize`, `history`, `toolstart`, `toolend`,
`approval`, `stats`, `subagent*`, `mascot*`, `settings` and tabs remain.

Settings keyboard behavior is layered: `Esc` first cancels an inline edit,
search, reset confirmation, shortcut capture or staged theme preview; then it
returns focus from controls to the category list; a further `Esc` from the
category list closes the Settings window. `Tab` and `Backspace` keep toggling
/ returning to categories, and the header shows a `SETTINGS › <category>`
breadcrumb with control/category footer hints.
Gallery scenarios also prepend deterministic demo sessions and an active
session tab unless a scenario tests tab behavior itself, seed the default 3D
mascot unless a mode variant overrides it, and hide shell/context sidebars on
empty welcome frames.

`ui-debug <scenario> --present` paints the scenario live into the terminal.
A `frame` step may carry `ms` to override its wall-clock hold for that frame
(the README storyboards use it for the first-frame reveal hold, full-screen
motion frames and small-diff frames); `--linger` keeps the final frame on
screen. The headless host applies the real W16 shell layout at the scenario
viewport and projects session rows and open tabs into the sidebar/header, so
presented frames match the interactive shell rather than an empty debug
scaffold. `demo/storyboards.py` + `demo/prepare-storyboards.sh` build the
README GIF scenes on this path.

## Add scenarios and tests

1. Add or extend a scenario builder in
   `apps/Harbor.App.Cli/Commands/UiDebugGallery.cs`. Every gallery scenario is
   forced to `Grid: true` and `CellGrid: true` by the `Add` helper and must
   contain at least one `frame` step.
2. Tag each scenario with the matrix dimensions it covers, using
   `<dimension>:<value>` tags (`theme`, `size`, `shell`, `panel`, `settings`,
   `welcome-scene`, `welcome-backdrop`, `welcome-effects`, `welcome-stage`,
   `mascot-candidate`, `mascot-state`, `mascot-mode`, `kitty`, `context`,
   `markdown`, `diff`, `dialog`, `palette`, `overlay`, `panels-placement`,
   `panel-size`, `regression`, `flow`, ...). New dimensions must be added to
   `UiDebugGallery.Validate` with their required values.
3. Run `harbor ui-debug --validate` (or let CI run the gallery tests) and
   inspect `manifest.json` plus `index.html`; never accept a scenario that
   renders zero frames or skips silently.
4. Add or update tests in `tests/Harbor.App.Cli.Tests/UiDebugGalleryTests.cs`
   for catalog coverage and artifact generation, and in
   `tests/Harbor.Tui.CellForge.Tests/UiDebug*.cs` for screen-level behavior.
5. For a new UI screen or panel, add a built-in entry and keep deterministic
   data in the scenario: no wall clock, random ids, environment CWD or network.

## Real terminal screenshots and CI

The headless gallery is the fast, deterministic matrix path. The real-terminal
path remains `tools/ui-artifacts/capture.sh` and the CI `ui-artifacts` job
(display name `ui artifacts`): it launches the built `Harbor.App.Cli` inside
Ghostty under Xvfb and tmux on UI-changing pull requests, runs scripted
interactive scenarios, asserts the visible tmux grid, captures PNG screenshots,
writes `index.html`/`results.json` and posts the sticky PR comment with the
`UI artifacts: <run-url> (present | missing: reason)` line. That job validates
the actual Ghostty artifacts and is required by the gate when UI paths change.
Use both: the headless gallery to inspect every state and extreme, and the Ghostty
job and its artifact gallery as the real-terminal evidence for the PR.

## Limitations

- The PNG rasterizer uses a compact 5x7 ASCII glyph fallback and simplified
  box-drawing glyphs, so non-ASCII text can render as placeholders in PNGs;
  `frames/*.txt`, `frames/*.ansi`, JSONL snapshots and the HTML text links
  carry the exact Unicode content.
- The headless session uses synthetic, deterministic panel data (fake file
  tree, session store, logs, diagnostics, pickers and auth rows) so no disk,
  network or LLM is touched. Use real-terminal scenarios or a JSON scenario
  with an explicit `mascotPackFile` for custom mascot packs.
- `--present` paints through the terminal backend and is meant for manual or
  Ghostty/Xvfb runs; artifact generation uses the in-memory cell grid.
- Kitty hi-res rendering is captured deterministically only when a scenario
  sets `"kitty": true`; otherwise the host probes the environment as a real
  run would and may fall back to cells. The PNG composite scales the decoded
  Kitty PNG into the placement cell rectangle over the painted cells; it is
  a truthful file-level capture, not a live terminal screenshot.
- Compaction markers in the session picker/preview/header are not part of the
  persisted `SessionMetadata` (only `TimeCompacting` is stored, not the last
  compaction time or tokens saved); the transcript compaction notice is
  covered by `workspace-compacted` and the live event line, and picker header
  metadata would need a separate persistence field.
