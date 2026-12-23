# Custom mascot samples

Each JSON file is a schema-version 1 mascot pack for `~/.harbor/mascots/`. Validate a file and render a contact sheet before installing it:

```bash
harbor mascot validate samples/mascots/coral-crab.json
harbor mascot render samples/mascots/coral-crab.json --style mix --out /tmp/mascot-render
cp samples/mascots/coral-crab.json ~/.harbor/mascots/
```

Select the pack in `/settings` under Appearance or set `settings.mascotPack` and `settings.mascotCandidate` to `custom:<file-stem>`.

| File | Kind | Art direction |
|---|---|---|
| `custom-demo.json` | SDF 3D | Harbor Otter Engineer in an amber hard hat |
| `lantern-owl.json` | SDF 3D | Night-watch owl with lantern and amber keeper hat |
| `coral-crab.json` | SDF 3D | Wide coral crab with blue cap and glowing badge |
| `custom-pixel-demo.json` | Pixel canvas | Captain Whale Pixel sprite frames |

SDF packs use up to 24 bounded primitives (`sphere`, `capsule`, `ellipsoid`, `box`, `torus`, `cone`) and render through the same hybrid, Kitty, and art-style profiles as the five built-in candidates. Pixel packs declare per-state frames with `grid` or `lines` and can include localized quips.
