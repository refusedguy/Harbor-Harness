# Welcome scene DSL

The welcome stage reads an optional JSON document from `~/.harbor/welcome-scenes.json`, or from the path in `HARBOR_WELCOME_SCENES`. Missing files keep the compiled six-scene defaults. A parse failure keeps the defaults and returns a path-qualified error from `WelcomeSceneTuningFile.Load`; the composition root logs nothing and drops the override.

The DSL is AOT-safe. `WelcomeSceneDslParser.Parse` uses `Utf8JsonReader` and returns `Result<WelcomeSceneDslDocument>`. It never uses reflection or `JsonDocument` on the render path. Parsed scenes reach the renderer through `WelcomeSceneDsls.Configure`; tunings reach `WelcomeSceneTunings.Configure`.

## Schema version

Versioned documents start with `"version": 1` and a `"scenes"` object keyed by scene wire name or enum name. The parser rejects other versions, unknown scene names, duplicate versioned scenes and malformed values with messages that name the JSON path.

`"unknownFields"` accepts `"error"` (default), `"warn"` or `"ignore"`. Strict mode rejects any unrecognized field. Warn mode skips it and lists a warning in `WelcomeSceneDslDocument.Warnings`. Ignore mode skips it silently.

Documents without `"version"` are the legacy tuning table. They accept only `motionScale`, `brightness`, `contrast`, `tint` and `tintStrength`, either under `"scenes"` or as a flat scene map. Legacy numbers clamp to their ranges, unknown legacy fields are ignored, and any new DSL field requires `"version": 1`.

## Scene fields

| Field | Values | Notes |
|---|---|---|
| `motionScale` | 0.05 to 8 | Scales the scene clock when motion is enabled. |
| `brightness` | 0.1 to 2 | Scene grade multiplier. |
| `contrast` | 0.1 to 2 | Scene grade multiplier. |
| `tint` | `#RGB`, `#RRGGBB` or `#AARRGGBB` | RGB channels feed the grade tint. |
| `tintStrength` | 0 to 1 | Zero leaves the scene untinted. |
| `reducedMotion` | `freeze` or `animate` | Scene default is `freeze`. |
| `palette` | object | Literal `ink`, `paper`, `accent` and named `colors`. Palette entries cannot chain tokens. |
| `cel` | object | `dither` (`bayer4` or `none`), `ditherStrength` (0 to 1), `bands` (2 to 32). |
| `keepOut` | array | Extra protected rectangles with `x`, `y`, `width`, `height` and optional `space`. |
| `background` | array | Ordered elements painted first, over the scene background outside protected regions. |
| `elements` | array | Ordered elements painted after `background`. |

Color values accept literal hex or a token: `$ink`, `$paper`, `$accent`, or `$<name>` from `palette.colors`. Reserved tokens fall back to the frame colors when the palette omits them.

Geometry `space` is `normalized` (default, canvas fractions), `pixels` or `referenceCells` (150 columns by 40 rows). Normalized values stay between 0 and 1. Stroke widths and corner radii are pixels. A circle radius is a fraction of the smaller canvas dimension for normalized space. Motion amplitudes use the element space.

## Elements

Every element takes `kind`, optional `id`, `space`, `opacity` (0 to 1), `clipToKeepOut` (default true), `reducedMotion` (`inherit`, `freeze`, `animate` or `hide`) and `motion`. Elements paint in array order. By default the compositor masks out the built-in scene keep-outs, the mascot protection rectangle and `keepOut` entries. Set `"clipToKeepOut": false` only when the artwork must cross those regions.

| Kind | Geometry | Paint |
|---|---|---|
| `rect` | `x`, `y`, `width`, `height`, optional `cornerRadius` | Filled, or stroked when `strokeWidth` is present. `cornerRadius` cannot combine with `strokeWidth`. |
| `ellipse` | `cx`, `cy`, `rx`, `ry` | Filled, or stroked with `strokeWidth`. |
| `circle` | `cx`, `cy`, `r` | Filled, or stroked with `strokeWidth`. |
| `polygon` | `points` of 3 to 64 `[x, y]` pairs | Filled, or stroked with `strokeWidth`. |
| `polyline` | `points` of 2 to 64 `[x, y]` pairs | Stroked, `strokeWidth` defaults to 1. |
| `line` | `x1`, `y1`, `x2`, `y2` | Stroked, `strokeWidth` defaults to 1. |
| `stipple` | `x`, `y`, `width`, `height`, `density` (0 to 1) | Bayer 4x4 ordered stipple. |
| `ditherBand` | `x`, `y`, `width`, `height`, `colors` or `from` + `to` | Cel bands along `vertical` or `horizontal` direction, with optional `bands`, `dither` and `ditherStrength` overrides. |

All single-color kinds require `color`. `ditherBand` uses `colors` (2 to 32 colors) or a `from`/`to` gradient with `bands` (2 to 32, defaulting to the scene `cel.bands`).

Motion accepts `kind`: `drift` (requires `amplitudeX` or `amplitudeY` and `frequencyHz`), `pulse` (requires `frequencyHz`, optional `pulseDepth` defaulting to 0.25), or `none`. `phase` is in radians. Under reduced motion, `freeze` evaluates motion at time zero, `animate` keeps the clock, `hide` skips the element, and `inherit` uses the scene policy.

## Example

[docs/welcome-scenes.example.json](welcome-scenes.example.json) shows a version 1 document with palette tokens, cel bands, keep-outs, a background band and a decorative light layer. A minimal overlay looks like this:

```json
{
  "version": 1,
  "scenes": {
    "beacon-heart": {
      "elements": [
        {
          "kind": "circle",
          "cx": 0.16,
          "cy": 0.27,
          "r": 0.05,
          "color": "$paper",
          "strokeWidth": 2,
          "motion": { "kind": "pulse", "frequencyHz": 0.25, "pulseDepth": 0.3 }
        }
      ]
    }
  }
}
```
