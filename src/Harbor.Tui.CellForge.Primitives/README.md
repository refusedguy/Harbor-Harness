# Harbor.Tui.CellForge.Primitives

## What it is

The chat-agnostic CellForge primitive layer, a Presentation-layer sibling of
`Harbor.Tui.CellForge`. It carries the generic widgets, declarative forms,
layout/chrome/input primitives and the neutral `GenericPalette` that the chat
shell composes. Namespaces stay `Harbor.Tui.CellForge.*` so consumers did not
change their usings when the files moved here in Wave 5.

## Public API

- **Generic widgets and forms** under `Generic/Widgets/` and `Generic/Forms/`:
  `GenericForm`, `GenericTable`, `GenericTextField`, `GenericTreeView`,
  `SortableTable`, `Questionnaire`, `Rating`, `Accordion`, `ActionButton`,
  `SettingsPanel`, `DatePicker`, `CopyMode`, `AttachmentCard`, `DocumentModel`,
  `LogView`, text inputs and supporting state records.
- **Generic screens and composition** under `Generic/`: `GenericScreen`,
  `GenericLayoutPlan`, `GenericGallery`, `PanelNodeAdapter`.
- **Layout, rendering and chrome** under `Chat/Rendering/` and `Chat/Widgets/`:
  `LayoutTree`/`Panel`, `OverlayStack`, `ScreenBuilder`, `BorderPanel`,
  `ChildContainer`, `PanelChrome`, `GaugeBar`, `CalendarView`, `Scrollbar`,
  `SelectionEngine`, `ImageBlock`/`PngProbe`, `RuleView`, `BreakdownStrip`,
  `CellChart`, `SheetOverlay`/`SheetOverlayLayer`, `OverlayLayerBase`.
- **Neutral palette**: public `GenericPalette` with the HDS v1 token
  projections and the panel/surface slots the generic widgets paint from.

## Wiring

`Harbor.Tui.CellForge` references this project directly (`Harbor.App.Cli` and
`tests/Harbor.Tui.CellForge.Tests` also take a direct edge for the types they
bind). `tests/Harbor.Architecture.Tests` references it so the layer matrix
loads and grades its row. There is no DI module, no `HARBOR_*` variable and no
`HARBOR_TUI` value here.

## Usage

```csharp
using Harbor.Tui.CellForge.Generic;
using Harbor.Tui.CellForge.Generic.Widgets;

var form = new GenericForm();
form.AddField("name", "Name");
```

`LayoutTree` composition goes through the allowed builders
(`GenericScreen.Build`, `ScreenBuilder.Build`) recorded in
`CellForgeWidgetAxisRules`.

## Dependencies

| Reference | Why |
|-----------|-----|
| `Harbor.Tui.CellForge.Engine` | the BCL-only engine leaf the primitive layer sits over |
| `Harbor.Ui.Framework.Rendering` | the shared presentation vocabulary for cells, input and animation |
| `Harbor.DesignSystem` | the HDS v1 token catalog and theme records |

No reference to `Harbor.Abstractions`, `Harbor.Application`,
`Harbor.Registries`, `Harbor.AgentRuntime`, `Harbor.SessionContext`,
`Harbor.Permissions`, `Harbor.Plugins.*`, `Harbor.Ui.Framework.State/Services/ViewModels`
or the `Harbor.Tui.CellForge` chat shell. `Harbor.Ui.Framework.Rendering`
became a BCL/DesignSystem/Extensions leaf in ADR-088 F6 and no longer carries
`Harbor.Abstractions.Contracts`; this project binds no type from it either.

## Known limitations

-s+**No chat shell.** Chat-only widgets, `Generic/ChatLeaves/`, the host
  projector/renderer adapters, the `DocumentView`/`DocumentAdapters`
  Syntax-backed adapter, and the UI-key-driven `Slider`/`SequenceNav` widgets
  remain in `Harbor.Tui.CellForge`.
- **Host-side projection adapter.** Mapping `FileTreeSnapshot` to
  `GenericTreeView` lives in `GenericTreeSnapshotAdapter` in the chat shell so
  this project stays free of `Harbor.Ui.Framework.State`.
- **Two reviewed presentation edges remain.** Extraction into a separate
  repository also needs the shared cell/input vocabulary from
  `Harbor.Ui.Framework.Rendering` and the HDS tokens from `Harbor.DesignSystem`.
- `IsAotCompatible` is load-bearing: the trim analyzer stays at zero IL2xxx
  warnings, so reflection or serializer use needs a source-generated context.

## See also

- [`../Harbor.Tui.CellForge.Engine/README.md`](../Harbor.Tui.CellForge.Engine/README.md) — the BCL-only leaf beneath this project
- [`../Harbor.Tui.CellForge/README.md`](../Harbor.Tui.CellForge/README.md) — the chat shell over this layer
- [`../../docs/ARCHITECTURE_LAYERS.md`](../../docs/ARCHITECTURE_LAYERS.md) — layering rules and the presentation matrix
