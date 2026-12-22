---
name: mascot-maker
description: Create or customize a Harbor 3D SDF or pixel-art mascot from a prompt. Use for "сделай мне маскота", "make me a mascot", "custom mascot", "mascot pack".
---

# Mascot maker

Turn a user's mascot request into a validated pack under `~/.harbor/mascots/<slug>.json`.
No rebuild and no restart are needed: the REPL watches the directory and hot-reloads the active pack.

## Steps

1. Pick a short kebab-case `slug` (for example `otter-engineer`).
2. Choose the representation:
   - 3D SDF for a custom character: `sdfPrimitives` (1-24 primitives: `sphere`, `capsule`, `ellipsoid`, `box`, `torus`, `cone`) plus optional `scene`.
   - Pixel art: top-level `palette` symbols plus `states.<state>.frames[].grid`.
   - A preset override: `preset` in `seal | portopus | beacon | bosun-cat | hermit-shell`.
3. Write `~/.harbor/mascots/<slug>.json` with `schemaVersion: 1`, `name`, `footerGlyphs` (at most 4) and optional `quips` per locale (`en`, `ru`, `ru-memes`, `de`, `es`).
4. Validate it:
   ```bash
   harbor mascot validate ~/.harbor/mascots/<slug>.json
   ```
   Fix every reported limit, color, kind or bounds error and rerun until it prints `valid mascot pack`.
5. Select it in `~/.harbor/config.json` under `settings`:
   ```json
   {
     "settings": {
       "mascot": "auto",
       "mascotCandidate": "custom:<slug>",
       "mascotPack": "<slug>",
       "quips": "ru-memes",
       "quipLocale": "ru"
     }
   }
   ```
   If the user only wants a built-in character, use `mascotCandidate` one of
   `portopus`, `beacon`, `bosun-cat`, `hermit-shell`, `seal` and keep `mascotPack` at `builtin`.
6. Do not restart Harbor. The running session hot-reloads on the next poll (about one second).
   Tell the user to press `/boop` to check the new mascot and quips.

## Schema limits

- File size <= 128 KiB; at most 32 frames per state, 192 frames total.
- Frames are at most 16 rows x 40 columns.
- SDF: at most 24 primitives; coordinates within [-4, 4]; radii in [0.01, 2];
  `smoothK` in [0, 1]; `gloss` in [1, 128]; `pulse` in [0, 0.5];
  `scale` in [0.25, 3]; `offsetY` in [-2, 2].
- Primitive color is either `color: "#RRGGBB"` or separate `r`, `g`, `b` in [0, 1].
- `visibleInState` accepts `idle`, `thinking`, `working`, `approval`, `subagents`,
  `reconnecting`, `error`, `success`, `sleep`, `boop`, `usertyping`, `streaming`,
  `toolread`, `tooledit`, `toolbash`, `cachejackpot`, `highcontext`, `compacting`,
  `restored`, `undo`, `abort`.
- Pixel palette keys `primary`, `accent`, `body` are theme colors; every other
  key is a single-rune sprite symbol mapped to `#RRGGBB` (at most 16 symbols).
  In `grid` frames every non-space symbol must exist in the palette unless it is
  `.` or a space (transparent).
- Quip phrases: 1-2 lines, <= 140 characters. Placeholders: `{n}`, `{name}`,
  `{cache}`, `{ctx}`, `{tool}`.

## Example SDF snippet

```json
{
  "schemaVersion": 1,
  "name": "Otter Engineer",
  "footerGlyphs": ["(^•ᴥ•^)"],
  "sdfPrimitives": [
    { "kind": "ellipsoid", "x": 0, "y": -0.1, "z": 0, "r1": 0.52, "r2": 0.62, "r3": 0.36, "color": "#6B4F3A" },
    { "kind": "sphere", "x": 0, "y": 0.55, "z": 0.05, "r1": 0.40, "color": "#8B6B4F" }
  ],
  "scene": { "water": true, "particles": true, "scale": 1, "offsetY": 0 }
}
```
