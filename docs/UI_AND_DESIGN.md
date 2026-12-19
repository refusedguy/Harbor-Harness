# UI and design

One design system behind every surface, two shipped terminal renderers,
and a quarantined desktop tree. This file is the map. The normative
details live with the code and the preserved records it links.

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
  CLI by default. Its deep dive is summarized in
  [Measurements](./MEASUREMENTS.md).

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
[Roadmap](./ROADMAP.md) and [Project status](./PROJECT_STATUS.md).
