# Brand preview

Draft logo systems for the new README header. The root [README.md](../README.md) is unchanged in this proposal. The owner picks the winner from the Batch 2 gallery before any header change lands.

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

## Candidate 4: harbor-beacon-pulse

A lighthouse with a tapered striped tower, an amber lantern room, and a beam carrying a pulse chevron, standing on waves.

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

## Draft README header

This block shows how the header would assemble with the favourite candidate. Copy it into the root README only after the owner makes a choice.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="../assets/brand/harbor-seal-hero-dark.svg">
  <source media="(prefers-color-scheme: light)" srcset="../assets/brand/harbor-seal-hero-light.svg">
  <img src="../assets/brand/harbor-seal-hero-light.svg" alt="Harbor Seal hero banner with the HARBOR wordmark">
</picture>

> Safe Harbor for agents. Tight Harness for your terminal.

[![.NET](https://img.shields.io/badge/.NET-11.0-blue)]()
[![License](https://img.shields.io/badge/license-MIT-green)]()
[![Providers](https://img.shields.io/badge/providers-13%20JSON%20configs-blue)]()
[![Plugins](https://img.shields.io/badge/plugins-4%20samples-orange)]()

<p align="center">
  <img src="../assets/demo/hero-compressed.gif" alt="Harbor main demo GIF placeholder" width="100%">
</p>

The main demo GIF keeps the slot directly under the header.

```bash
curl -fsSL https://raw.githubusercontent.com/refusedguy/Harbor-Harness/dev/dist/install.sh | sh
```

```powershell
irm https://raw.githubusercontent.com/refusedguy/Harbor-Harness/dev/dist/install.ps1 | iex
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

PNG renders belong to Batch 2. They come from CI artifacts in the Ghostty gallery, not from a local render. The 16 pixel favicon check also waits for Batch 2. Until then, small-size readability rests on the bold shapes in each icon.
