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
- `Drawing/*` - blend modes, shapes, gradients, glow blur and bloom, grain,
  Bayer and dissolve dithering, and scalable block vector text.
- `WelcomeSceneId`, `WelcomeSceneFrame`, `IWelcomeScene` and
  `IWelcomeSceneRenderer` - shared welcome scene contract and frame data.
- `MascotLayer` - adapts the engine high-resolution mascot renderer into a
  scene layer, with keep-out rectangles and reduced-motion handling.
- `PngOutput` - encodes ARGB canvas pixels through `MascotPngEncoder`, with a
  hash-gated encode that skips steady frames.
- `Logo/IHarborLogo`, `Logo/HarborPlate`, `Logo/BeamMark` - vector logo assets
  with full, one-row sidebar and one-cell monogram cuts.
- `SceneCellAdapter` and `ICellFallbackRenderer` - truecolor half-block and
  Braille downsampling into cells for terminals without a pixel protocol.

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

- Scene painters land in T3 and the welcome stage in T4. The cell fallback
  contract lands here; deeper filtering and Sixel work stays in T2b.
- AOT-compatible: no reflection, no dynamic code, no new packages.
