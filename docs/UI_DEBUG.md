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
  scratch buffers and renderer statistics; `UiDebugSnapshotCapturer` and
  `UiDebugTreeBuilder` capture snapshots, panels, damage and the ownership
  tree; `UiDebugCaptureHelpers` holds shared text matching and geometry
  helpers.
- `UiDebugCopyTracker` owns copy hit regions and clipboard state;
  `UiDebugHostSupport` holds the deterministic clock, recording backends,
  null event bus and palette overlay layer; `UiDebugKeybindings` holds the
  shared keybinding reference rows.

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
| `welcome` | legacy welcome splash and full welcome stage across every welcome scene, backdrop, effect setting, mascot candidate, reduced motion, narrow and wide sizes, plus legacy quip/mascot overlap checks |
| `mascot` | all 21 mascot visual states, all art styles, footer mode and disabled mode |
| `workspace` | empty, conversation, streaming, thinking, tool running/done/error, approval and decision, agent error, high context, cache jackpot, compacting, reconnecting, info/success/warning/error toasts, copy toast, markdown table, inline diff, code block, long scrolled history, system notices, dialog, narrow and ultrawide layouts |
| `settings` | every `SettingsCatalog.CategoryTitles` category (General, Appearance, Panels, Models, Providers, Keys, Advanced), search, editing, panels page preview, full-page narrow layout and live sidebar preset change flow |
| `palette` | Ctrl+P launcher, default catalog, grouped root catalog (Panels/Workspace/App), search, no matches, panels picker and filter, keybindings and filter, narrow |
| `panels` | every registered builtin panel in the right dock and as a full page, with data-driven panel setup; scenarios are generated from `CellForgePanelRegistry.CreateDefault()` so a panel added or removed (the sessions panel was removed in #4381) follows the registry without leaving a stale assertion |
| `overlays` | model picker (ready, loading, error, empty, search, narrow), sessions picker (ready, loading, error, empty, all projects, preview, rename flow, narrow), provider auth (entry, saved, error, local, unavailable, save flow, narrow), context breakdown, file picker, dialog |
| `layout` | all five shell presets (left, right, top, rail, off) at 140x40, 108x34 and 80x24; context sidebar expanded and collapsed; panel dock and full page; tabs multi/dirty/pinned/error/many/narrow; legacy split layout |
| `themes` | harbor-dark, harbor-light, harbor-warm, harbor-cool, plus reduced-motion workspace |
| `sizes` | 80x24, 108x34, 140x40 and 180x48 |
| `interactions` | welcome to workspace, Ctrl+P search and commit, panel open/resize/close, panel page open/close, todo filter, logs filter/detail, diff detail, file tree navigation, diagnostics filter/detail, tools detail/filter, subagents transcript, sessions panel, tabs open/switch/close and pin/activate, subagent card transcript, context open/close, dialog open/close, copy toast expiry, panel close/reopen |
| `regression` | owner-reported states: mascot/welcome overlap (wide and narrow), sidebars squeezing the welcome stage, panel dock/page layouts, settings category naming, narrow layout presets |

Panel scenarios are data-driven from the panel registry: each scenario sets up
session history, tool calls, diagnostics, file tree data, logs, stats or demo
sessions as needed, then opens the panel through the real panel dock.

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

New scripted ops include `openpanel`, `closepanel`, `resizepanel`,
`paneldir`, `demosessions`, `diagnostics`, `settingscategory`, `settingssearch`,
`openmodelpicker`/`modelpicker`, `opensessionpicker`/`sessionpicker`,
`openproviderauth`/`providerauth`, `opencontext`/`contextbreakdown`,
`openfilepicker`/`filepicker`, `closeoverlay`/`closemodal`, `redraw`
(alias `damageall`, forces a full-scan frame so synthetic animation and
wall-clock present mode cannot hide changes behind stale damage hints), and
palette variants via `palette`/`openpalette` with `name` (`launcher`,
`default`, `panels`, `keybindings`) or structured `paletteItems`. Existing ops
such as `frame`, `key`, `text`, `mouse`, `resize`, `history`, `toolstart`,
`toolend`, `approval`, `stats`, `subagent*`, `mascot*`, `settings` and tabs
remain.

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
   `welcome-scene`, `welcome-backdrop`, `welcome-effects`,
   `mascot-candidate`, `mascot-state`, `palette`, `overlay`, `panels-placement`,
   `regression`, `flow`, ...). New dimensions must be added to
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
