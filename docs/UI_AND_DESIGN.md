# UI and design

One design system behind every surface, two shipped terminal renderers,
and a quarantined desktop tree. This file is the map. The normative
details live with the code and the preserved records it links.

## Visual QA

Use the headless UI debug/gallery driver to render every screen, state, panel,
modal, settings category, layout, theme, size and interaction flow without an
LLM: `harbor ui-debug --all --out <dir>` (or `harbor ui` / `harbor ui debug`),
then open `index.html` and inspect the PNG screenshots and contact sheets. See
[UI_DEBUG.md](./UI_DEBUG.md) for the matrix and CLI; real Ghostty captures and
the PR evidence contract live in [UI_ARTIFACTS.md](./UI_ARTIFACTS.md). Do not
poke the TUI by hand for visual QA when the gallery covers the state.

## The design system

`Harbor.DesignSystem` is the standalone design-system package behind every
Harbor surface: terminal renderers, the desktop app, and the web and
mobile clients under `contrib/`. It has zero dependencies, ships MIT, and
is AOT-clean. One theme definition drives every renderer. A renderer never
invents its own palette.

- Tokens: spacing, corner radius, and font-size scales follow the
  4/8/12/16/24/32/48/64 px system the desktop apps share.
- Theme slots: the HDS v1 slot set names each semantic color role once.
  A theme JSON file fills every slot. The theme schema is
  `docs/schemas/harbor-theme.schema.json`, and one example file per
  built-in theme lives under `docs/themes/`.
- Runtime API: themes load, validate against the schema, and apply at
  runtime. Per-component overrides sit on top of the theme and never
  replace it.
- Live reload: a theme file change reloads the theme without a restart.
  The old theme stays active until the new one validates.

The API reference for this package was generated from XML doc comments
by `tools/DesignSystemDocGen` and folded here as the summary above. Do
not edit generated output by hand. Change tokens or schema, then
regenerate, per [Development](./DEVELOPMENT.md). The resource-key type
table (which XAML type each HDS key requires, and why the wrong type
throws at runtime under compiled XAML) lives in
[the HDS resource reference](./ui/HDS.md). The framework-agnostic
projection each renderer consumes is specified in
[the screen model](./ui/screen-model.md).

## Accessibility

The desktop audit ran against WCAG 2.1 AA: every interactive control
checked for an accessible name, focus visibility, contrast, and target
size. The layer that keeps it from regressing is automated, in two gates:

- The contrast gate reads the real theme dictionaries and computes the
  ratio for every pair the audit table declares. Body pairs need 4.5:1.
  Large text and UI components need 3:1. A palette edit that drops a pair
  below its floor turns the docs lane red.
- The accessible-name gate reads every view file. A focusable control
  with no content, no tooltip, and no automation name fails with file and
  line, unless it is one of the rows in the gate's ratchet baseline. The
  baseline only shrinks.

A new control without a name is a defect found in review or by the gate,
whichever comes first. Fix the name in the view. Do not add a baseline
row to silence it.

## Components

Reusable components keep identical prop names across platform flavors
where a component ships in more than one flavor. The shared mappers live
in the UI framework converters. Newer components are desktop-only until
ported, and each component's section in the catalog names its own
platforms. The core set is the status badge, the chat bubble, and the
session row. Around them sit the status dot, keyboard hint, segmented
control, empty state, tool-call card, sparkline, streaming text, code
block, markdown renderer, provider and model picker, diff view, and
status bar layout, plus the HDS style primitives and the cell-renderer
widgets that paint terminal cells directly.

This file does not duplicate the per-component prop tables. The catalog
was absorbed here as a list. A component's props and states are read from
its source and its tests, which the per-component sections in git history
pointed at. When a component changes its props, update its source docs
and tests in the same change.

## Layout on the terminal

Generic layout composition on CellForge builds arbitrary interfaces from
nodes, inside the existing assemblies. No new extension axis opened for
it, and the chat layer's own layout solver is untouched: its split-ratio
math is a read-only sample, not a dependency. The rules that matter:

- Node contract: a layout node declares its size needs and paints rows
  from state. A node never mutates shared state during layout.
- Build purity: building a layout is pure. State in, rows out. The
  render thread and the input thread never share a mutable tree.
- Forbids: no node reaches into the chat solver, no layout code allocates
  per frame on the hot path, and no component reads agent state except
  through events.
- Screen mode: the convention for full-screen surfaces versus inline
  surfaces is declared per screen, so a renderer can host both without
  guessing.

The screen model behind this is a pure projection of UI state into a
form each renderer consumes. It is specified in
[the screen model](./ui/screen-model.md).

### Interactive shell chrome

The CellForge shell wraps chat in one responsive chrome. Its pieces are
plain view state, painted by `ShellSidebarView`, `SideBarView`,
`ContextSidebarRailView`, `ChatShellLayout`, and the overlay widgets, so the
screen solver stays free of shell branches. `ShellChromeLayout` owns the pure
shell geometry math and `ChatShellLayout` owns the live per-screen geometry;
`Harbor.Ui.App/Shell` owns the shell chrome state (`ShellUiState`), cached row
projections (`ShellRowProjection`/`ShellProjectionCache`) and the context
sidebar projection (`SideBarProjection`), while `ShellSidebarLayout` and
`ShellSidebarComponent` cache the paint/hit layout for the projected rows and
`SideBarView` paints through a cached `SideBarComponent` section/slot/scrollbar
layout keyed by state, slot snapshot, theme and width. `StatusPanel` paints its
row through a cached `StatusBarComponent` layout keyed by a value-equal segment
snapshot, width, chrome/theme and mascot/hint reservation; tick-driven spinner
and mascot glyphs plus Fx crossfades remain post-paint overlays in the panel.
`WelcomeSplashPanel` paints its static banner/model and cheat-sheet footer rows
through a cached `WelcomeSplashFooterComponent` layout, while the animated
backdrop, mascot, bubble and Kitty sinks stay direct paints in the panel. `TabStripLayout` owns
the pure tab-strip fit and overflow plan while `SessionTabStripPanel` and
`SessionTabStripComponent` cache the paint/underline layout and hit regions
(plan memo and settle drain stay in the panel); `ComposerCardPainter` keeps the live prompt wrap/caret path and paints the composer/welcome card chrome through cached `ComposerCardComponent`/`ComposerCardSurfaceComponent` layouts; `Harbor.Ui.App.Palette.CommandPaletteUiState`/`CommandPaletteReducer`/`CommandPaletteController` own palette frames, filtering, policies, aliases and staged commit effects while `CommandPaletteView` paints and forwards key input to the controller.
`Harbor.Ui.App/Streaming` owns tool-call lifecycle/result state
(`ToolCallCardState`, `ToolCallInfo`, `ToolResultBody`), task child runs
(`TaskCardState`), read-group coalescing and collapse (`ReadGroupState`),
tool/task/read-group transitions (`ToolCardStream`), args shaping and diff
extraction (`ToolArgsShaper`, `ToolDiffExtractor`), sub-agent entries and feed
maps (`SubAgentCardTracker`, `SubAgentEventFeed`) plus agent-event adaptation
gates (`AgentEventAdaptationState`), published as `HarborUiState.Streaming` by
`StreamingController`. `ToolCallCardPainter` owns card paint and collapse-budget
math, `ToolCallCardPalette` maps lifecycle states to cell styles, and
`DiffRenderer` keeps the single tool-card diff blitter; `SubAgentCardBlock`
paints the card over the shared tracker and `ToolCardTracker` keeps timeline
block binding, clocks, dirty marking and key/click routing. `AgentEventVisitor`
and `AgentEventDispatcher` adapt agent events, `BridgeLlmEventVisitor` adapts LLM
deltas, `HistoryReplay` owns replay bookkeeping and `HistoryVisitor` replays
messages into the timeline, and `InlineImageAdapter` owns pending inline-image
payloads. The headless UI debug harness in
`Harbor.Tui.CellForge.UiDebug` keeps `UiDebugSession` as its composition
entrypoint: `UiDebugHost` owns the screen,
overlay, panel and settings wiring; `UiDebugStepExecutor` applies scenario
steps; `UiDebugInputRouter` routes scripted keys and mouse input;
`UiDebugFrameRenderer` renders frames and damage; `UiDebugSnapshotCapturer`
and `UiDebugTreeBuilder` capture snapshots; and `UiDebugCopyTracker`,
`UiDebugStepParser`, `UiDebugCaptureHelpers` and `UiDebugHostSupport` own the
clipboard, DSL parsing, screen matching and runtime clock state.

- **Presets**: Left (default 28-column sidebar), Right (same sidebar on the
  right edge, also selectable through `Sidebar side`), Top (single-line strip),
  Rail (5-column icon rail), and Off (header buttons only). The expanded
  sidebar shows sessions only (no permanent panel list) and uses the context
  sidebar visual language: panel surface, bordered title rule, accent dot
  section headings, and a chat-facing hairline. Sessions live in the sidebar
  or the top strip, never above the composer. Focused sidebar rows support
  `p` pin, `r` inline rename, and `d` twice to delete (active session
  guarded); active and pinned rows are marked and pinned rows sort first. The
  sidebar drags between 22 and
  40 columns; below 22 or on `Ctrl+B` it folds to the icon rail; double-click
  toggles it back. Settings edits apply live because the preset maps onto
  persisted `settings` fields; presets keep the global panel placement choice.
  `sessionsStyle` follows the preset so stale config cannot switch layouts
  silently, and a hidden `showSidebar` config surfaces as the explicit Off
  preset. The 5-column rail paints Harbor's custom 3-by-2 sharp-cell icon set
  (Harbor mark, session card, plus, lens, split panes, sliders) with one-cell
  block/box glyphs, accent tiles and a left indicator for the active item, and
  an accent border while focused; no Nerd Font is required. The expanded
  sidebar has no permanent footer hint strip; its focus hint appears only while
  focused. Each session row and top-strip tab carries a `×` close cell, and
  right-clicking one opens `Close` / `Close others` / `Close all`. When a newer
  release is available, the expanded sidebar pins a `↑ Update available vX.Y.Z`
  row at the bottom and the 5-column rail pins a centered `↑` glyph at the
  bottom-left; both stay visible with `hints: false` and open the About view on
  click or Enter.
- **Right context sidebar**: a second right-side `SideBarPanel` in Context
  mode spans the main height below the header and paints the shared
  `SideBarView` state (session/project, directory, model/agent,
  tokens/cost/context, modified files, LSP/MCP, plugin slots). It is 36
  columns by default (22..40), collapses to a 5-column `‹ CTX NN%` rail via
  its border, title-row `›` handle, rail click, or `Ctrl+Shift+B`, and
  persists width/collapsed state (`contextSidebarWidth`,
  `contextSidebarCollapsed`) with controls under Settings → Appearance →
  Sidebar. The 3D/panel/kitty mascot docks at its bottom when expanded; when
  it is hidden or collapsed the status footer carries the mascot fallback.
- **Responsive contract**: 80×24 folds the sidebar into the header and
  promotes modals to full-page; 108×34 keeps an expanded Left/Right sidebar;
  140×40 keeps room for a 40-column side dock beside chat. Panels use the
  explicit global placement (`Panel side` Left/Right and `Side dock` /
  `Full page`) at every width, so a resize never moves a panel between dock and
  page. The dock drags between 22 and 80 columns while keeping at least 40
  chat columns; the width persists as `panelDockWidth` (0 keeps the responsive
  36/40 default). The expanded right context sidebar shows only when the main
  column keeps at least 60 columns and the viewport is at least 30 rows high:
  140×40 Left expanded shows 28 + 76 + 36; 140×40 Right shows 76 chat + 36
  context + 28 right sidebar; 108×34 Left or Right expanded hides it, while
  108×34 Rail/Top/Off shows it expanded (5 + 67 + 36 or 72 + 36); 80×24 hides
  it while expanded, and its 5-column collapsed rail still fits. A side panel
  dock hides the context sidebar and restores it on close; a panel page keeps
  it when the page column still fits. The welcome card keeps a 20-column floor
  so the HARBOR wordmark stays readable beside the sidebar and an open dock.
  Every layout reserves the mascot rectangle so `mascot ∩ sidebar`,
  `mascot ∩ panel`, and `mascot ∩ modal` stay empty.
- **Surfaces**: panel providers paint styled rows on the sidebar `Panel`
  background with accent section headings, muted hints, colored status/error
  rows, and a `▌` selection bar; the dock and page share that surface with the
  right context sidebar. The `/` popup is a compact Prompt/Session list above the
  composer; `Ctrl+P` is the centered Workspace/App palette grouped by section
  headers (`Panels`, `Workspace`, `App`) with compact title, detail, and
  right-aligned shortcut columns and no repeated category prefix on rows.
  Filtering keeps the matching sections grouped and ordered. `/model`,
  `/providers`, `/sessions`, and Settings share the modal frame (full page
  below 100 columns). Panel rows come from `IPanelRegistry` and show `open`
  only for the single painted active panel and `closed` otherwise; disabled
  panels are filtered out. Panel placement is one explicit global setting
  (`Panel side` Left/Right, `Side dock` / `Full page`, `Panel width`) with an
  inline 80/108/140 layout preview in Settings → Panels. Stable per-panel
  default shortcuts live in `PanelShortcuts` and are remappable in
  Settings → Panels; Settings is still modal and the shell applies edits live
  behind it.
- **Focus and accessibility**: one panel is active at a time; opening or
  focusing another closes the previous one and transfers key focus to it. The
  panel header shows `[x] close`; clicking it closes the panel, clicking the
  body focuses it, and clicking outside returns focus to the composer without
  closing it. `Tab` cycles composer → sidebar → active panel → composer;
  `Esc` or `q` closes the focused panel, otherwise composer/modal cancel
  priority stays and the unfocused dock stays open. Closing returns focus to
  the composer. `Ctrl+B`
  toggles the left sidebar/rail and `Ctrl+Shift+B` toggles the right context
  sidebar/rail; `Ctrl+P` then `Keybindings` opens the task-grouped, compact
  key/action shortcut reference, and `Ctrl+P` → `About` (palette only) opens
  the compact app/install/update screen with Check now and Install actions.
  `mascot: off` removes the mascot panel and footer glyph, and `hints: false`
  removes keyboard hints across the shell and overlays. Reduced motion still
  freezes animations and welcome transitions.

## Renderers

Every renderer implements the same contract, reads the same UI state
reducer, and projects immutable snapshots to its output device. The
shipped set is small on purpose.

- CellForge is the canonical interactive renderer: raw-mode input,
  cell-diff output, virtualized timeline. Select it with
  `HARBOR_TUI=cellforge`.
- AnsiPlain is the streaming and pipe shape: ANSI stream output and the
  plain fallback for non-terminal stdout.
- The Avalonia desktop app is quarantined under `contrib/desktop-avalonia/`.
  It is not part of the product build and CI does not compile it. Its
  tests and themes still feed the accessibility gates above.
- The Spectre-based renderer lives in contrib and is not built into the
  CLI by default. Its shell anatomy is documented in
  [its README](../contrib/tui/Harbor.Tui.SpectreTui/README.md).

Choosing a renderer is a deployment decision, not an architecture fork.
A new renderer implements the contract and registers in the backend
registry. It does not get a second state path. Renderer state is always
a projection of agent events through the reducer. Any feature that needs
new shell behavior enters state and a reducer first, then the view that
paints it.

The wider comparison of alternative terminal stacks (their input models,
layout systems, and costs) informed the current pair. Its durable
conclusions are the ones above: one interactive renderer with a real
input loop, one streaming shape for pipes, and no renderer-specific
state. The full comparison tables are in git history.

## What competitor audits left behind

A four-way competitor audit (Orca, Pi, opencode, Kilocode) ranked the
features Harbor lacked by user impact, with recipes for each. It is a
dated research record, not a backlog. The durable findings folded here:

- Panels, palettes, and pickers are table stakes. Harbor answers with
  the panel plugin seam, the provider and model picker, and the session
  picker.
- Streaming text must never reflow what the user already read. CellForge
  diffs cells for exactly this reason.
- A feature that needs a new axis declares it in the plugin axis registry
  and wires it, or it does not ship. The audit's axis proposals mostly
  died on that rule, which is the audit working as intended.

Read the audit in git history for the per-competitor detail. Do not treat
its sprint plan as current work. Current work lives in
[Roadmap](./ROADMAP.md).
