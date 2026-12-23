# Brand preview

Logo systems for the README header. The selected Harbor Beacon Pulse mark is in the root [README.md](../README.md), with transparent PNG exports in [assets/brand](../assets/brand/README.md). The other four systems stay available as alternatives.

## Candidate 1: harbor-seal

The favourite. A hexagonal harbor porthole stamp holds a friendly side-profile seal with an amber harness strap and ring.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="../assets/brand/harbor-seal-hero-dark.svg">
  <source media="(prefers-color-scheme: light)" srcset="../assets/brand/harbor-seal-hero-light.svg">
  <img src="../assets/brand/harbor-seal-hero-light.svg" alt="Harbor Seal hero banner with the HARBOR wordmark">
</picture>

<img src="../assets/brand/harbor-seal-icon.svg" alt="Harbor Seal icon" width="128">

The white seal body and the amber strap stay visible at small sizes. The eye, nose, smile, and rivets only show at larger sizes.

## Candidate 2: portopus

A porthole helmet with a geometric H stands over four angular tentacles. An amber prompt sits in a dark chip between the lower tentacles.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="../assets/brand/portopus-hero-dark.svg">
  <source media="(prefers-color-scheme: light)" srcset="../assets/brand/portopus-hero-light.svg">
  <img src="../assets/brand/portopus-hero-light.svg" alt="Portopus hero banner with the HARBOR wordmark">
</picture>

<img src="../assets/brand/portopus-icon.svg" alt="Portopus icon" width="128">

The cyan ring and the white H carry the mark at favicon size. The tentacles and the prompt read at larger sizes.

## Candidate 3: harbor-shackle-h

An industrial H formed as a harbor shackle arch. The white crossbar forms the H bar, the amber prompt sits inside the arch, and an amber pin ties the legs at the bottom.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="../assets/brand/harbor-shackle-h-hero-dark.svg">
  <source media="(prefers-color-scheme: light)" srcset="../assets/brand/harbor-shackle-h-hero-light.svg">
  <img src="../assets/brand/harbor-shackle-h-hero-light.svg" alt="Harbor Shackle H hero banner with the HARBOR wordmark">
</picture>

<img src="../assets/brand/harbor-shackle-h-icon.svg" alt="Harbor Shackle H icon" width="128">

The cyan arch, the white bar, and the amber base pin give three strong shapes at small sizes.

## Candidate 4: harbor-beacon-pulse (selected)

A lighthouse with a tapered striped tower, an amber lantern room, and a beam carrying a pulse chevron, standing on waves. The selected PNG exports are [harbor-beacon-pulse-hero-dark.png](../assets/brand/harbor-beacon-pulse-hero-dark.png) and [harbor-beacon-pulse-icon.png](../assets/brand/harbor-beacon-pulse-icon.png).

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="../assets/brand/harbor-beacon-pulse-hero-dark.svg">
  <source media="(prefers-color-scheme: light)" srcset="../assets/brand/harbor-beacon-pulse-hero-light.svg">
  <img src="../assets/brand/harbor-beacon-pulse-hero-light.svg" alt="Harbor Beacon Pulse hero banner with the HARBOR wordmark">
</picture>

<img src="../assets/brand/harbor-beacon-pulse-icon.svg" alt="Harbor Beacon Pulse icon" width="128">

The cyan striped tower, amber lantern beam, and dark gallery stay distinct at small sizes.

## Candidate 5: harbor-anchor-shackle

A monolithic cyan anchor and bollard with an amber harness ring and a recessed obsidian terminal prompt.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="../assets/brand/harbor-anchor-shackle-hero-dark.svg">
  <source media="(prefers-color-scheme: light)" srcset="../assets/brand/harbor-anchor-shackle-hero-light.svg">
  <img src="../assets/brand/harbor-anchor-shackle-hero-light.svg" alt="Harbor Anchor Shackle hero banner with the HARBOR wordmark">
</picture>

<img src="../assets/brand/harbor-anchor-shackle-icon.svg" alt="Harbor Anchor Shackle icon" width="128">

The cyan anchor mass, amber harness ring, and amber prompt read the same on dark and light backgrounds.

## README header

The root README selects the transparent Harbor Beacon Pulse hero PNG from `prefers-color-scheme`:

```html
<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/brand/harbor-beacon-pulse-hero-dark.png">
    <source media="(prefers-color-scheme: light)" srcset="assets/brand/harbor-beacon-pulse-hero-light.png">
    <img src="assets/brand/harbor-beacon-pulse-hero-dark.png" alt="Harbor Beacon Pulse logo" width="520">
  </picture>
</p>
```

## Files and colours

All five systems live in [assets/brand](../assets/brand/README.md). Each system has a square icon plus dark and light hero banners. The palette is obsidian `#070B12`, cyan `#38BDF8`, amber `#F59E0B`, and white `#E2E8F0`. The wordmark in the heroes is drawn with paths. No SVG here uses a text element, a script, an embedded raster, or an external resource.

## Validation

Run the SVG checks from the repository root.

```bash
sh assets/brand/check-svg.sh
```

The script needs `xmllint`. It checks XML well-formedness, viewBox and size, titles, forbidden markup, internal-only references, and the palette across all fifteen SVG files.

## Limits

The Beacon Pulse PNGs are rendered from the SVG sources and committed under `assets/brand/`. Other PNG concept renders come from CI artifacts in the Ghostty gallery. The 16 pixel favicon check runs in that gallery.
