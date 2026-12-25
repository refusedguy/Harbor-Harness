# Harbor.Tui.CellForge.Effects

## What it is

The pre-diff cell-buffer effect package for CellForge, a Presentation-layer
sibling of `Harbor.Tui.CellForge`. It owns effect timers, easing, cell filters,
patterns, effect composition, a fixed-capacity effect batch and deterministic
RNG over the engine `ScreenBuffer`. `Harbor.Tui.CellForge.Engine` stays free of
effect, scene and I/O code.

## Layer

**Presentation** - a sibling package that references only the BCL-only
`Harbor.Tui.CellForge.Engine` leaf.

## Public API

- `Ease` - effect curve enum.
- `EffectTimer` - total and remaining milliseconds, alpha, done state and
  reversed/mirrored helpers.
- `EffectKey` - readonly handle for cancelling or removing a batched effect.
- `Effect` - abstract effect with area, filter, done state and process hook.
- `EffectBatch` - fixed-capacity manager with `Add`, `AddUnique`, `Cancel`,
  `Remove`, `Process`, `IsRunning`, `Clear` and `ActiveCount`.
- `CellFilter` - precomputed filter value covering all, area, inner, outer,
  text, non-empty, foreground, background and boolean combinations.
- `Pattern` - radial, diagonal, sweep, dissolve, wave, combined and inverted
  pattern vocabulary.
- `EffectRng` - deterministic xorshift generator seeded per effect.
- Effects: `FadeTo`, `FadeFrom`, `FadeToFg`, `FadeFromFg`, `PaintBg`,
  `Dissolve`, `Coalesce`, `SweepIn`, `SweepOut`, `SlideIn`, `SlideOut`,
  `Expand`, `Stretch`, `GlitchEffect`, `SnapshotCrossfade` and the
  `WideCellGuard` pair-repair helper.

## Wiring

`Harbor.Tui.CellForge` references this package directly and exposes
`ScreenSession.PreDiffEffects`; the session runs the batch on the engine back
buffer after paint copy and before the diff. `Harbor.Tui.CellForge.Tests`
references it for the effect tests. No DI module and no `HARBOR_*` variable live
here.

## Usage

```csharp
using Harbor.Tui.CellForge.Effects;

var timer = new EffectTimer(300f, Ease.QuadOut);
var batch = new EffectBatch(capacity: 8);
```

## Dependencies

| Reference | Why |
|-----------|-----|
| `Harbor.Tui.CellForge.Engine` | provides `Cell`, `ScreenBuffer` and `Rect` |

## Known limitations

- AOT-compatible: no reflection, no dynamic code, no per-frame closures.
