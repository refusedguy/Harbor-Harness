# Harbor brand assets

Draft brand assets for the logo selection in [docs/BRAND_PREVIEW.md](../../docs/BRAND_PREVIEW.md). The root README still uses the old header. Nothing here replaces it until the owner picks a winner from the Batch 2 gallery.

## Palette

Only these four colours appear in the SVG files.

| Role | Colour |
|---|---|
| Obsidian | `#070B12` |
| Cyan | `#38BDF8` |
| Amber | `#F59E0B` |
| White | `#E2E8F0` |

## Files

Each system has a square icon and a wide hero banner in dark and light versions.

| System | Icon | Hero, dark | Hero, light |
|---|---|---|---|
| Harbor Seal | [harbor-seal-icon.svg](./harbor-seal-icon.svg) | [harbor-seal-hero-dark.svg](./harbor-seal-hero-dark.svg) | [harbor-seal-hero-light.svg](./harbor-seal-hero-light.svg) |
| Portopus | [portopus-icon.svg](./portopus-icon.svg) | [portopus-hero-dark.svg](./portopus-hero-dark.svg) | [portopus-hero-light.svg](./portopus-hero-light.svg) |
| Harbor Shackle H | [harbor-shackle-h-icon.svg](./harbor-shackle-h-icon.svg) | [harbor-shackle-h-hero-dark.svg](./harbor-shackle-h-hero-dark.svg) | [harbor-shackle-h-hero-light.svg](./harbor-shackle-h-hero-light.svg) |
| Harbor Beacon Pulse | [harbor-beacon-pulse-icon.svg](./harbor-beacon-pulse-icon.svg) | [harbor-beacon-pulse-hero-dark.svg](./harbor-beacon-pulse-hero-dark.svg) | [harbor-beacon-pulse-hero-light.svg](./harbor-beacon-pulse-hero-light.svg) |
| Harbor Anchor Shackle | [harbor-anchor-shackle-icon.svg](./harbor-anchor-shackle-icon.svg) | [harbor-anchor-shackle-hero-dark.svg](./harbor-anchor-shackle-hero-dark.svg) | [harbor-anchor-shackle-hero-light.svg](./harbor-anchor-shackle-hero-light.svg) |

The icons carry their own obsidian field, so one icon file works on dark and light backgrounds. The hero banners set their own background and wordmark colour per theme.

## Usage in markdown

GitHub selects the hero version from the reader colour scheme.

```html
<picture>
  <source media="(prefers-color-scheme: dark)" srcset="assets/brand/harbor-seal-hero-dark.svg">
  <source media="(prefers-color-scheme: light)" srcset="assets/brand/harbor-seal-hero-light.svg">
  <img src="assets/brand/harbor-seal-hero-light.svg" alt="Harbor Seal hero banner">
</picture>
```

## Rules these files follow

- Icons use a `256` by `256` viewBox and heroes use `1200` by `360`.
- No text elements. The HARBOR wordmark is drawn with path strokes, so rendering does not depend on a font.
- No scripts, embedded raster images, external files, or external fonts. The only references are internal fragments in the hero files.
- Every file carries a title and a description for accessibility.
- Shapes stay bold and simple so the marks still read at favicon size. Small details such as rivets and facial features are for the large sizes only.

## Validation

Run the checks from the repository root. The script needs `xmllint`.

```bash
sh assets/brand/check-svg.sh
```

The script checks XML well-formedness, the expected viewBox and size for each of the fifteen files, a title element in each file, forbidden markup, internal-only references, and the four-colour palette.

## Limits

PNG renders and a 16 pixel favicon check belong to Batch 2. They run from CI artifacts in the Ghostty gallery, not locally. Until then, favicon readability rests on the bold silhouette design only.
