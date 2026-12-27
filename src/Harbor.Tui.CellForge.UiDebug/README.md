# Harbor.Tui.CellForge.UiDebug

The headless CellForge UI debug harness, extracted from the shipping
`Harbor.Tui.CellForge` renderer by ADR-088 Phase 1. It drives the real screen
stack without an LLM, API key, terminal or display and produces deterministic
snapshots, frames, PNGs and gallery bundles.

## Layer

**Presentation** - the dev/test harness row of the CellForge family. It is
non-packable and references the CellForge renderer plus its existing
Presentation and Domain dependencies.

## Public API

- `UiDebugSession` - composition entry point (`Apply`, `Run`, `Dispose`).
- `UiDebugScenario`, `UiDebugStep`, `UiDebugMessage`, `UiDebugPaletteItem` and
  `UiDebugScenarioParser` - the scenario DSL and AOT-safe JSON parser.
- `UiDebugSnapshot` and `UiDebugSnapshotJson` - snapshot records and JSON writer.
- `UiDebugArtifacts` - deterministic text, ANSI, PNG and contact-sheet output.

Internal collaborators (`UiDebugHost`, `UiDebugStepExecutor`,
`UiDebugInputRouter`, `UiDebugFrameRenderer`, `UiDebugSnapshotCapturer`,
`UiDebugTreeBuilder`, `UiDebugCopyTracker`, `UiDebugStepParser`,
`UiDebugCaptureHelpers`, `UiDebugHostSupport` and `UiDebugTimelineCapture`)
own the host wiring, capture and frame state. `Harbor.Tui.CellForge` grants
this assembly `InternalsVisibleTo`; the reverse reference does not exist.

## Wiring

`Harbor.App.Cli` references this project for the `ui-debug` / `ui` /
`ui debug` verbs in normal developer builds. The CLI property
`HarborWithUiDebug` disables the project reference and the verb registrations
when `HarborWithAot=true` or `HARBOR_MINIMAL=true`, and the shipping publish
recipe passes `-p:HarborWithUiDebug=false`, so the AOT and shipping closure
never include this assembly. `tests/Harbor.Tui.CellForge.Tests` references it
for the screen-level and gallery tests.

## Usage

```csharp
using Harbor.Tui.CellForge.UiDebug;

var scenario = new UiDebugScenario(
    Name: "workspace",
    Cols: 140,
    Rows: 40,
    Steps: [new UiDebugStep("frame")]);

using var session = new UiDebugSession(scenario);
var result = session.Run();
```

The CLI wraps the same harness:

```bash
harbor ui-debug --list
harbor ui-debug --all --out /tmp/harbor-ui-debug
harbor ui-debug scenario.json --present
```

## Dependencies

| Reference | Why |
|-----------|-----|
| `Harbor.Tui.CellForge` | real screen, widget, panel, overlay and settings stack |
| `Harbor.Tui.CellForge.Engine` | engine input, rendering and capability types |
| `Harbor.Tui.CellForge.Primitives` | shared `Scrollbar` geometry for timeline capture |
| `Harbor.Tui.CellForge.Raster` | PNG output and welcome scene contracts |
| `Harbor.Terminal.Abstractions` | TUI renderer contract vocabulary surfaced by the renderer stack |
| `Harbor.Ui.Framework.Rendering` / `.State` / `.Services` / `.Abstractions` | shared rendering, state, services and diagnostics vocabulary |
| `Harbor.Ui.App` | Harbor projection layer moved from `Harbor.Ui.Framework.Projection` (ADR-088 F3) |
| `Harbor.Abstractions`, `Harbor.DesignSystem` | domain models, theme and palette types |

Referenced by: `Harbor.App.Cli`, `Harbor.App.Cli.Tests`,
`Harbor.Tui.CellForge.Tests` and `Harbor.Architecture.Tests`. Not referenced by
`Harbor.Tui.CellForge`.

## Known limitations

- Not a shipped package or runtime dependency. Conditional CLI builds exclude it
  from the AOT and shipping publish closure.
- The seam is an explicit `InternalsVisibleTo` allowlist (frozen by
  `UiRendererOwnershipRules`); a narrow probe contract is a later ADR-088 step.
- See [`docs/UI_DEBUG.md`](../../docs/UI_DEBUG.md) for the scenario matrix,
  artifact contract and gallery diffing.
