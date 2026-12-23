# Harbor.Tui.CellForge.Raster

## What it is

The software 2D raster package for the CellForge welcome stage, a
Presentation-layer sibling of `Harbor.Tui.CellForge`. It owns the ARGB canvas,
welcome scene contracts and frame data, mascot layer, logo contracts and PNG
output over the engine PNG encoder. Scene catalogue, selection and UI widgets
stay in `Harbor.Tui.CellForge`.

## Layer

**Presentation** - a sibling package that references only the BCL-only
`Harbor.Tui.CellForge.Engine` leaf.

## Public API

- `Canvas` - reusable ARGB pixel canvas with fixed maximum dimensions.
- `WelcomeSceneId`, `WelcomeSceneFrame`, `IWelcomeScene` and
  `IWelcomeSceneRenderer` - shared welcome scene contract and frame data.
- `MascotLayer` - adapts the engine high-resolution mascot renderer into a
  scene layer.
- `PngOutput` - encodes ARGB canvas pixels through `MascotPngEncoder`.
- `Logo/IHarborLogo` - vector logo draw contract for Harbor Plate and Beam Mark.

## Wiring

`Harbor.Tui.CellForge` references this package directly for the welcome scene
catalogue and stage integration. `Harbor.Tui.CellForge.Tests` references it for
the raster tests. No DI module and no `HARBOR_*` variable live here.

## Usage

```csharp
using Harbor.Tui.CellForge.Raster;

var canvas = new Canvas(640, 360);
```

## Dependencies

| Reference | Why |
|-----------|-----|
| `Harbor.Tui.CellForge.Engine` | provides `Rect`, `MascotPngEncoder`, `MascotHiResRenderer` and mascot types |

## Known limitations

- T0 lands the contracts and minimal stubs only; drawing primitives, logos and
  scene painters land in T2 and T3.
- AOT-compatible: no reflection, no dynamic code, no new packages.
