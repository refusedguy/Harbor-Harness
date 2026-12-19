# Harbor.Tui.CellForge.Primitives

## What it is

Wave 4 Step 0 skeleton for the chat-agnostic CellForge primitive layer, a
Presentation-layer sibling of `Harbor.Tui.CellForge`. It carries no extracted
code yet; it declares the reviewed boundary edges so the layering matrix and
the capability rules enforce the target shape before any moves.

## Public API

No public types yet. The project holds one internal marker,
`PrimitivesSkeletonMarker`, which binds a type from each reviewed reference so
the matrix sees the three edges as real IL references. The public surface stays
empty until the extraction lands.

## Wiring

No activation of any kind. There is no DI module, no `HARBOR_*` variable and no
`HARBOR_TUI` value here, and no production consumer references the assembly yet.
`Harbor.Tui.CellForge` will bind it only when the extraction begins; for now
`tests/Harbor.Architecture.Tests` references it so the matrix loads and grades
its row.

## Usage

There is no callable surface yet. The skeleton exists to prove the dependency
boundary; extraction waits for dogfooding per the Wave 4 blueprint. Once real
types move here, this section gains concrete examples.

## Dependencies

| Reference | Why |
|-----------|-----|
| `Harbor.Tui.CellForge.Engine` | the BCL-only engine leaf the primitive layer sits over |
| `Harbor.Ui.Framework.Rendering` | the shared presentation vocabulary for cells, input and animation |
| `Harbor.DesignSystem` | the HDS v1 token catalog and theme records |

No reference to `Harbor.Abstractions`, `Harbor.Application`,
`Harbor.Registries`, `Harbor.AgentRuntime`, `Harbor.SessionContext`,
`Harbor.Permissions`, `Harbor.Plugins.*` or the `Harbor.Tui.CellForge` chat
shell. `Harbor.Ui.Framework.Rendering` brings `Harbor.Abstractions.Contracts`
transitively, but this project binds no type from it.

Referenced by `tests/Harbor.Architecture.Tests` only; the edge set is pinned in
`FullLayerMatrixTests.Matrix`, `CellForgeGraphRules` and the reference-trimmer
baseline.

## Known limitations

- **Skeleton only.** No code moved here yet; the Generic and generic Chat files
  are still in `Harbor.Tui.CellForge`.
- **Empty public surface.** Consumers cannot call anything here until the
  extraction adds real types.
- `IsAotCompatible` is load-bearing: the trim analyzer stays at zero IL2xxx
  warnings, so reflection or serializer use needs a source-generated context.

## See also

- [`../Harbor.Tui.CellForge.Engine/README.md`](../Harbor.Tui.CellForge.Engine/README.md) — the BCL-only leaf beneath this project
- [`../Harbor.Tui.CellForge/README.md`](../Harbor.Tui.CellForge/README.md) — the chat shell that still owns the generic files
- [`../../docs/ARCHITECTURE_LAYERS.md`](../../docs/ARCHITECTURE_LAYERS.md) — layering rules and the presentation matrix
