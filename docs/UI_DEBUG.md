# Headless UI debug tree

`harbor ui-debug` runs a declarative scenario through the real CellForge stack
and writes one JSONL snapshot per rendered frame. The snapshot is the canonical
debug surface for the terminal: every visible element is a node in one tree,
and an optional cell-grid dump exposes every painted cell with its style and
node owner.

## Command

```bash
harbor ui-debug path/to/scenario.json --output frames.jsonl
```

Without `--output`, JSONL goes to stdout. A missing or invalid scenario exits
with status `1` and a readable error on stderr. When the scenario omits
`provider` or `model`, the CLI resolves them from `IdentityConfig` and the
provider preset catalogue; the TUI package does not spell default model ids.

## Scenario file

```json
{
  "name": "streaming-approval",
  "cols": 140,
  "rows": 40,
  "theme": "harbor-dark",
  "reducedMotion": false,
  "chrome": true,
  "sidebar": true,
  "tabs": true,
  "mascot": "off",
  "grid": false,
  "cellGrid": true,
  "steps": [
    { "op": "history", "contextWindow": 10000, "messages": [
      { "role": "user", "text": "inspect the parser", "id": "u1" },
      { "role": "assistant", "text": "checking", "id": "a1" }
    ] },
    { "op": "openTab", "id": "s1", "title": "parser", "active": true },
    { "op": "openTab", "id": "s2", "title": "tests" },
    { "op": "startStream" },
    { "op": "delta", "text": "streaming" },
    { "op": "endStream" },
    { "op": "toolStart", "id": "tc1", "tool": "edit", "args": "{\"path\":\"src/app.cs\"}" },
    { "op": "toolEnd", "id": "tc1", "output": "patched 3 lines" },
    { "op": "approval", "tool": "bash", "detail": "rm -rf /" },
    { "op": "frame" }
  ]
}
```

Scenario properties are `name`, `cols`, `rows`, `theme`, `reducedMotion`,
`chrome`, `sidebar`, `tabs`, `mascot`, `grid` (row text dump), `cellGrid` (cell
dump), `model`, `provider`, `agent`, `sessionId`, `sessionTitle`,
`contextWindow`, and `steps`.

Each step has an `op`. Supported operations cover input, layout, rendering
state, and timeline content:

| Op | Effect |
| --- | --- |
| `frame` | Render and emit one snapshot per frame (`count` repeats). |
| `tick` | Advance the bridge clock (`count` repeats). |
| `key` | Send a named key or modifier chord (`ctrl+p`, `escape`, `enter`, `y`, ...). |
| `text` | Type characters into the focused surface. |
| `paste` | Sanitize and insert pasted text into the composer. |
| `mouse` | Send a press, release, drag, wheel-up, or wheel-down at `x`/`y`. |
| `resize` | Resize the viewport to `cols`/`rows`. |
| `theme` | Apply a named Harbor theme. |
| `reducedMotion` | Toggle the `HARBOR_REDUCED_MOTION` motion override. |
| `history` / `reconnect` | Replay messages and update the context window. |
| `startStream`, `delta`, `endStream` | Drive the streaming markdown path. |
| `toolStart`, `toolEnd` | Drive tool cards, including error results. |
| `approval` | Queue an approval gate; answer with `key` (`y`, `n`, `a`, `escape`). |
| `agentEnd`, `agentError` | Complete or fail the run. |
| `stepFinish`, `stats` | Feed context usage, cache, tokens, and cost. |
| `collapseAll`, `expandAll`, `toggleToolCard` | Drive collapsible blocks/cards. |
| `scroll`, `scrollTop`, `scrollEnd` | Move the timeline viewport. |
| `toast`, `copy`, `toastTick` | Show and expire toasts. |
| `openDialog`, `closeDialog` | Open alerts, confirms, prompts, selects, radios, multiline, or approval dialogs via `kind` and `options`. |
| `palette`, `openPalette`, `closePalette` | Show the command palette overlay with optional `options`. |
| `openTab`, `closeTab` | Populate or close session tabs for the tab strip. |
| `focusPanel`, `panelVisible` | Focus or hide/show a named layout panel. |

## Snapshot shape

Each JSONL line carries the viewport and scenario metadata, the existing flat
projections (`panels`, `overlays`, `toasts`, `timeline`, `damage`, `composer`,
`status`, `sidebar`, `renderer`), and the canonical `tree` node.

`tree` is a recursive node with:

- `id`, `path`, `kind`, `role`
- `rect`, `clipRect`, `contentRect`
- `visible`, `focused`, `zOrder`, `modal`, `opaque`, `hitTransparent`
- `hitRegion`, `text`, `style` (theme role plus fg/bg/attrs)
- `damaged` and `children`

The tree covers the screen root, layout panels, overlay layers, toasts, tabs,
timeline blocks/cards, rows, style spans, status segments, sidebar sections,
composer caret, scrollbar thumbs, dialog buttons, and hit regions. Paths are
stable and absolute, for example `/panel/chat.timeline/block/0/row/2.0/span/0`.
The `style.role` field names theme tokens (`fg:accent`, `bg:panel`,
`attrs:bold`) so assertions do not depend on raw RGB values.

`grid` is the optional row-text dump. `cellGrid` is the optional cell list:
`x`, `y`, `rune`, `width`, `fg`, `bg`, `attrs`, `styleRole`, and `nodePath`.
The `nodePath` points at the deepest tree node covering that cell.

## Determinism and non-vacuity

Scenarios are deterministic: the session disables entrance effects, pins the
clock to frame ticks, applies the selected theme palette, and restores the
previous global theme and motion override on dispose. The test suite includes
an invariant that walks every snapshot tree, checks unique absolute paths and
clip containment, compares every node `text` against the rendered cell grid,
and proves every cell owner path resolves to a node whose rect covers the cell.
