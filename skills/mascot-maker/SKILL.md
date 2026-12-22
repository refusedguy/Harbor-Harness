---
name: mascot-maker
description: Custom mascot pack. Triggers: "сделай се маскота бро", "сделай мне маскота", "make me a mascot", "custom mascot", "mascot pack".
---

# Mascot maker: 3 steps, no scan/build/restart

Copy a skeleton, write one JSON, validate, select. Hot reload ~1s.

## Step 1: pick a skeleton, tweak name/colors only

No headless egg: head above body (neck overlap), eyes on +Z front
(`x` ±0.15), nose below eyes, tail/arm accessory. Keep ≥15% margin
(auto-framing exists). Cel flat `#RRGGBB`, gloss 8-25 (eyes 64-128).
`visibleInState`: `working|boop|approval|error|sleep`. ≤24 primitives.

### 1a. Cyber frog + dark sunglasses (`cyber-frog`)

```json
{"schemaVersion":1,"name":"Cyber Frog","footerGlyphs":["(o_o)"],
"sdfPrimitives":[
{"kind":"ellipsoid","x":0,"y":-0.15,"z":0,"r1":0.5,"r2":0.55,"r3":0.34,"color":"#3FA34D"},
{"kind":"ellipsoid","x":0,"y":-0.2,"z":0.2,"r1":0.32,"r2":0.4,"r3":0.17,"color":"#D9EAD3"},
{"kind":"sphere","x":0,"y":0.5,"z":0.05,"r1":0.4,"color":"#43AA5B"},
{"kind":"sphere","x":-0.16,"y":0.62,"z":0.38,"r1":0.06,"color":"#FFD23F"},
{"kind":"sphere","x":0.16,"y":0.62,"z":0.38,"r1":0.06,"color":"#FFD23F"},
{"kind":"box","x":-0.17,"y":0.62,"z":0.47,"r1":0.16,"r2":0.09,"r3":0.03,"color":"#111827","gloss":80},
{"kind":"box","x":0.17,"y":0.62,"z":0.47,"r1":0.16,"r2":0.09,"r3":0.03,"color":"#111827","gloss":80},
{"kind":"box","x":0,"y":0.65,"z":0.47,"r1":0.07,"r2":0.03,"r3":0.03,"color":"#111827"},
{"kind":"capsule","x":-0.42,"y":-0.1,"z":0.18,"x2":-0.55,"y2":0.15,"z2":0.24,"r1":0.06,"color":"#43AA5B"},
{"kind":"capsule","x":0.42,"y":-0.1,"z":0.18,"x2":0.55,"y2":0.15,"z2":0.24,"r1":0.06,"color":"#43AA5B"},
{"kind":"sphere","x":-0.4,"y":0.55,"z":0.1,"r1":0.07,"color":"#38BDF8","emissive":true},
{"kind":"sphere","x":0.4,"y":0.55,"z":0.1,"r1":0.07,"color":"#38BDF8","emissive":true},
{"kind":"sphere","x":0,"y":1.02,"z":0.1,"r1":0.07,"color":"#F43F5E","emissive":true,"visibleInState":"boop"}],
"scene":{"water":true,"particles":true,"scale":1,"offsetY":0},
"quips":{"en":{"welcome":["Cyber frog aboard. Shades on, code out."],"boop":["Boop! Frog approved."]},
"ru-memes":{"welcome":["Кибер-лягушка в очках на борту. Погнали."],"boop":["Буп! Лягушка одобряет."]}}}
```

### 1b. Otter engineer (`otter-engineer`)

```json
{"schemaVersion":1,"name":"Otter Engineer","footerGlyphs":["(^•ᴥ•^)"],
"sdfPrimitives":[
{"kind":"ellipsoid","x":0,"y":-0.14,"z":0,"r1":0.5,"r2":0.58,"r3":0.34,"color":"#6B4F3A"},
{"kind":"ellipsoid","x":0,"y":-0.2,"z":0.2,"r1":0.32,"r2":0.4,"r3":0.17,"color":"#D9B38C"},
{"kind":"sphere","x":0,"y":0.52,"z":0.04,"r1":0.4,"color":"#8B6B4F"},
{"kind":"ellipsoid","x":0,"y":0.38,"z":0.34,"r1":0.26,"r2":0.15,"r3":0.19,"color":"#E8C9A0"},
{"kind":"ellipsoid","x":0,"y":0.46,"z":0.53,"r1":0.075,"r2":0.05,"r3":0.055,"color":"#2A211C"},
{"kind":"sphere","x":-0.16,"y":0.62,"z":0.38,"r1":0.055,"color":"#090D14","gloss":96},
{"kind":"sphere","x":0.16,"y":0.62,"z":0.38,"r1":0.055,"color":"#090D14","gloss":96},
{"kind":"sphere","x":-0.32,"y":0.86,"z":0.02,"r1":0.09,"color":"#6B4F3A"},
{"kind":"sphere","x":0.32,"y":0.86,"z":0.02,"r1":0.09,"color":"#6B4F3A"},
{"kind":"capsule","x":-0.08,"y":-0.44,"z":-0.28,"x2":0.6,"y2":-0.08,"z2":-0.26,"r1":0.125,"color":"#6B4F3A"},
{"kind":"ellipsoid","x":0,"y":0.9,"z":0.04,"r1":0.42,"r2":0.16,"r3":0.39,"color":"#F59E0B"},
{"kind":"capsule","x":-0.4,"y":-0.08,"z":0.2,"x2":-0.54,"y2":0.24,"z2":0.3,"r1":0.055,"color":"#38BDF8","visibleInState":"working"}],
"scene":{"water":true,"particles":true,"scale":1,"offsetY":0},
"quips":{"en":{"welcome":["Otter engineer aboard."],"boop":["Boop! Otter approved."]},
"ru-memes":{"welcome":["Выдра-инженер на борту."],"boop":["Буп! Выдра одобряет."]}}}
```

### 1c. Cat courier (`cat-courier`, cap + satchel)

```json
{"schemaVersion":1,"name":"Cat Courier","footerGlyphs":["(=•ω•=)"],
"sdfPrimitives":[
{"kind":"ellipsoid","x":0,"y":-0.15,"z":0,"r1":0.48,"r2":0.55,"r3":0.33,"color":"#F59E0B"},
{"kind":"ellipsoid","x":0,"y":-0.2,"z":0.19,"r1":0.3,"r2":0.38,"r3":0.16,"color":"#FEF3C7"},
{"kind":"sphere","x":0,"y":0.5,"z":0.05,"r1":0.39,"color":"#FBBF24"},
{"kind":"ellipsoid","x":0,"y":0.37,"z":0.33,"r1":0.24,"r2":0.14,"r3":0.17,"color":"#FEF3C7"},
{"kind":"ellipsoid","x":0,"y":0.44,"z":0.5,"r1":0.07,"r2":0.045,"r3":0.05,"color":"#F472B6"},
{"kind":"sphere","x":-0.16,"y":0.6,"z":0.37,"r1":0.055,"color":"#111827","gloss":96},
{"kind":"sphere","x":0.16,"y":0.6,"z":0.37,"r1":0.055,"color":"#111827","gloss":96},
{"kind":"ellipsoid","x":-0.27,"y":0.86,"z":0.02,"r1":0.11,"r2":0.14,"r3":0.06,"color":"#F59E0B"},
{"kind":"ellipsoid","x":0.27,"y":0.86,"z":0.02,"r1":0.11,"r2":0.14,"r3":0.06,"color":"#F59E0B"},
{"kind":"capsule","x":0.3,"y":-0.35,"z":-0.2,"x2":0.55,"y2":0.1,"z2":-0.25,"r1":0.06,"color":"#F59E0B","pulse":0.05},
{"kind":"box","x":0.34,"y":-0.18,"z":0.28,"r1":0.17,"r2":0.15,"r3":0.07,"color":"#92400E"},
{"kind":"box","x":0,"y":0.86,"z":0.08,"r1":0.3,"r2":0.05,"r3":0.26,"color":"#38BDF8"}],
"scene":{"water":true,"particles":true,"scale":1,"offsetY":0},
"quips":{"en":{"welcome":["Courier cat on the route."],"boop":["Boop! Cat delivered."]},
"ru-memes":{"welcome":["Кот-курьер на маршруте. Мур."],"boop":["Буп! Кот доставил."]}}}
```

### 1d. Beacon robot drone (`beacon-drone`)

```json
{"schemaVersion":1,"name":"Beacon Drone","footerGlyphs":["[(•_•)]"],
"sdfPrimitives":[
{"kind":"box","x":0,"y":-0.2,"z":0,"r1":0.42,"r2":0.5,"r3":0.3,"color":"#94A3B8"},
{"kind":"sphere","x":0,"y":0.48,"z":0.03,"r1":0.36,"color":"#CBD5E1"},
{"kind":"box","x":0,"y":0.5,"z":0.32,"r1":0.24,"r2":0.1,"r3":0.05,"color":"#0B1220","gloss":64},
{"kind":"sphere","x":-0.1,"y":0.5,"z":0.38,"r1":0.045,"color":"#22D3EE","emissive":true},
{"kind":"sphere","x":0.1,"y":0.5,"z":0.38,"r1":0.045,"color":"#22D3EE","emissive":true},
{"kind":"capsule","x":0,"y":0.8,"z":0,"x2":0,"y2":1.05,"z2":0,"r1":0.035,"color":"#64748B"},
{"kind":"sphere","x":0,"y":1.1,"z":0,"r1":0.07,"color":"#F59E0B","emissive":true,"visibleInState":"approval"},
{"kind":"capsule","x":-0.45,"y":-0.1,"z":0.1,"x2":-0.62,"y2":-0.35,"z2":0.15,"r1":0.055,"color":"#64748B"},
{"kind":"capsule","x":0.45,"y":-0.1,"z":0.1,"x2":0.62,"y2":-0.35,"z2":0.15,"r1":0.055,"color":"#64748B"},
{"kind":"box","x":0,"y":-0.78,"z":0,"r1":0.34,"r2":0.08,"r3":0.26,"color":"#475569"},
{"kind":"sphere","x":0,"y":-0.15,"z":0.31,"r1":0.06,"color":"#34D399","emissive":true},
{"kind":"torus","x":0,"y":0.95,"z":0,"r1":0.3,"r2":0.045,"color":"#94A3B8"}],
"scene":{"water":false,"particles":true,"scale":1,"offsetY":0},
"quips":{"en":{"welcome":["Beacon drone scanning."],"boop":["Boop! Signal received."]},
"ru-memes":{"welcome":["Дрон-маяк сканирует гавань."],"boop":["Буп! Сигнал принят."]}}}
```

### 1e. Ghost bird (`ghost-bird`)

```json
{"schemaVersion":1,"name":"Ghost Bird","footerGlyphs":["(^•ᴥ•^)"],
"sdfPrimitives":[
{"kind":"capsule","x":0,"y":-0.25,"z":0,"x2":0,"y2":0.3,"z2":0,"r1":0.42,"color":"#F1F5F9"},
{"kind":"sphere","x":0,"y":0.55,"z":0.04,"r1":0.34,"color":"#F8FAFC"},
{"kind":"cone","x":0,"y":0.5,"z":0.36,"x2":0,"y2":0.5,"z2":0.62,"r1":0.09,"r3":0.01,"color":"#F59E0B"},
{"kind":"sphere","x":-0.14,"y":0.62,"z":0.35,"r1":0.05,"color":"#0F172A","gloss":96},
{"kind":"sphere","x":0.14,"y":0.62,"z":0.35,"r1":0.05,"color":"#0F172A","gloss":96},
{"kind":"sphere","x":-0.12,"y":0.64,"z":0.39,"r1":0.017,"color":"#FFFFFF","emissive":true},
{"kind":"sphere","x":0.16,"y":0.64,"z":0.39,"r1":0.017,"color":"#FFFFFF","emissive":true},
{"kind":"ellipsoid","x":-0.48,"y":0.05,"z":0,"r1":0.12,"r2":0.3,"r3":0.2,"color":"#E2E8F0"},
{"kind":"ellipsoid","x":0.48,"y":0.05,"z":0,"r1":0.12,"r2":0.3,"r3":0.2,"color":"#E2E8F0"},
{"kind":"cone","x":0,"y":-0.55,"z":-0.25,"x2":0,"y2":-0.85,"z2":-0.45,"r1":0.16,"r3":0.02,"color":"#E2E8F0"},
{"kind":"sphere","x":0,"y":0.92,"z":0.02,"r1":0.09,"color":"#F8FAFC"}],
"scene":{"water":true,"particles":true,"scale":1,"offsetY":0},
"quips":{"en":{"welcome":["Ghost bird drifting in."],"boop":["Boop! Bird chirps."]},
"ru-memes":{"welcome":["Птица-призрак вплывает в гавань."],"boop":["Буп! Птица чирикает."]}}}
```

Limits: `schemaVersion`=1, `name`≤64, `footerGlyphs`≤4, quips≤140 chars,
tokens `{n} {name} {cache} {ctx} {tool}`, plural `{n:one|few|many}`.

## Step 2: write, validate, self-check render

Write to `~/.harbor/mascots/<slug>.json`:

```bash
harbor mascot validate ~/.harbor/mascots/<slug>.json
harbor mascot render ~/.harbor/mascots/<slug>.json --states all --mode kitty --style all --out /tmp/mascot-check
```

Fix errors until `valid mascot pack`. Check render metrics `clipped=false`,
`alphaFringe=0`, small `maxJitterPx`; eyeball the contact-sheet PNG.

## Step 3: select it in `~/.harbor/config.json`

```json
{
  "settings": {
    "mascot": "auto",
    "mascotCandidate": "custom:cyber-frog",
    "mascotPack": "cyber-frog",
    "quips": "ru-memes",
    "quipLocale": "ru",
    "mascotStyle": "cel"
  }
}
```

Wait ~1s (hot reload), then press `/boop` to verify. Swap the slug;
`mascotStyle` is optional.
