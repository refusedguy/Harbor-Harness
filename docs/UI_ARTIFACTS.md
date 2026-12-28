# Interactive UI artifacts

The real-terminal UI evidence path for Harbor pull requests. It captures a
built `Harbor.App.Cli` inside a real Ghostty window under Xvfb, drives it with
scripted keys, asserts visible terminal state, uploads PNG screenshots and a
browsable gallery, and posts a sticky PR comment.

This is separate from the opt-in `screen-preview.yml` workflow, which renders
zero-PTY SVG/PNG previews on the `tui-preview` label. The `ui-artifacts` job
does not replace golden or screen-preview checks. It exists so panels, sidebar,
settings, palette, and shortcut changes arrive with real interactive captures
that reviewers and agents can inspect.

## Trigger and job

The job lives in `.github/workflows/ci.yml` as `ui-artifacts` with display
name `ui artifacts`. It runs automatically on `pull_request` events when the
PR changes any of these path groups (filter key `ui_artifacts` in the
`changes` job):

- `src/Harbor.Tui*/**`
- `src/Harbor.Ui.Framework*/**`
- `src/Harbor.Terminal.*/**`
- `src/Harbor.DesignSystem/**`
- `apps/Harbor.App.Cli/**` (the CLI Repl, layout, settings, and shortcut host)
- `tools/ui-artifacts/**`
- `.github/workflows/ci.yml`

Manual run on a branch:

```bash
gh workflow run ci.yml --ref <branch> -f ui_artifacts=true
```

The job depends on `build` and downloads the same `solution-binaries-ui`
artifact that the ui test shard already consumes. It does not compile the
solution again. The `gate` job requires `ui-artifacts` to succeed whenever the
filter requests it, so a capture or assertion failure is a real failure.

## Scenarios

Each scenario starts a fresh app with an isolated temporary HOME, workspace,
and loopback mock provider. No external API key is used.

| Scenario id | What it covers |
|---|---|
| `workspace-left` | Expanded left sidebar, no permanent `Drag border` / `Ctrl+B` footer hint, `Ctrl+B` rail collapse and expand |
| `palette-grouped` | `Ctrl+P` grouped section headers, shortcut column, search grouping, `Esc` closes palette and returns to composer |
| `palette-diagnostics` | `Ctrl+P` to Panels picker to Diagnostics, panel text visible, `Esc` closes focused panel without quitting |
| `palette-help` | `Ctrl+P` to Panels picker to Help, panel text visible, `Esc` closes focused panel |
| `keybindings-grouped` | Grouped compact `Keybindings` from `Ctrl+P`, `Esc` closes without quitting |
| `alt-shortcuts` | `Alt+1` Help and `Alt+2` Todo List, `Tab` focus hint, `Esc` closes and returns to composer |
| `sidebar-top` | Top session strip at 108x34 |
| `sidebar-rail` | Five-column custom Harbor sharp-cell icon rail at 108x34 |
| `sidebar-off` | Header session controls only at 108x34 |
| `context-expanded` | Right context sidebar expanded at 140x40 |
| `context-collapsed` | Right context sidebar collapsed to the `CTX` rail at 140x40 |
| `settings-panels` | Settings modal, Panels category, dock/page placement cycling with live preview, panel side/width rows, first `Esc` returns to categories and second `Esc` closes |
| `panel-dock` | Diagnostics in the right dock at 140x40, `Esc` closes it and restores the context sidebar |

Assertions read the visible tmux grid (the app runs inside tmux inside the
Ghostty PTY), check text and counts, verify the app process stays alive, and
validate each PNG. Visual taste is advisory; capture and scripted assertion
failures are real. The job does not perform pixel-perfect diffs.

## Artifacts and notification

On success or failure the job uploads an artifact named
`ui-artifacts-pr<number>-run<run_id>` (on manual dispatch the PR part is
`prdispatch`). Retention is 14 days. The artifact contains:

- `shots/*.png`: Ghostty window screenshots for every scenario and any failure
- `index.html`: self-contained gallery with status, per-scenario assertions,
  screenshot captions, and captured terminal text
- `logs/*`: tmux screen snapshots, Ghostty logs, Harbor logs, mock provider
  request log
- `results.json`: machine-readable verdict, scenario list, assertions, shots
- `comment.md` and `summary.md`: the sticky PR comment and job summary bodies

The sticky comment uses header `ui-artifacts`. The job summary repeats the
same table and links the Actions run. Both carry the contract line:

```text
UI artifacts: <run-url> (present)
UI artifacts: <run-url> (missing: <reason>)
```

A failed capture or assertion still uploads partial screenshots and logs, but
the verdict is `missing` with the failed scenario and reason. On a fork PR the
token is read-only, so the artifact and job summary are published and the
sticky PR comment is skipped.

## Real Ghostty Kitty gallery (full matrix)

The `kitty-gallery` CI job (four shards) runs every scenario from
`harbor ui-debug --list` directly in Ghostty under Xvfb, without tmux so Kitty
APC graphics are not stripped, and screenshots the real window. Each shard
uploads `kitty-gallery-shard-<n>-<run_id>` with deterministic
`screenshots/<id>.png` names, `manifest.json`, `index.html`, and
`logs/<id>-kitty.log` recording the raw Kitty transmit count. The job triggers
with the same `ui_artifacts` path filter and `workflow_dispatch` input as the
interactive capture.

Run one shard locally (or a single scenario) with a built CLI:

```bash
tools/ui-artifacts/kitty-gallery.sh \
  --cli /path/to/Harbor.App.Cli \
  --out /tmp/harbor-kitty-gallery \
  --shard-index 0 --shard-count 4
tools/ui-artifacts/kitty-gallery.sh --cli /path/to/Harbor.App.Cli \
  --out /tmp/harbor-kitty-one --scenario welcome-kitty-stage
```

This is the real-terminal evidence for the Kitty-capable welcome mascot,
welcome stage tiles, workspace mascot and every other gallery scenario. The
headless `harbor ui-debug --all --out ...` bundle remains the fast deterministic
text/PNG matrix.

## Headless scenario gallery

Before or alongside the Ghostty capture, render the comprehensive deterministic
screen/state matrix without a display or LLM:

```bash
harbor ui-debug --list
harbor ui-debug --all --out /tmp/harbor-ui-debug
harbor ui-debug --validate
tools/ui-artifacts/ui-gallery.sh --cli /path/to/Harbor.App.Cli --out /tmp/harbor-ui-debug
```

It writes `manifest.json`, `index.html`, JSONL/text/ANSI frames, per-frame PNGs
and grouped contact sheets for welcome, workspace, settings categories,
panels, overlays, palette, layout presets, themes, sizes, interaction flows and
owner-reported regression states. See [UI_DEBUG.md](./UI_DEBUG.md) for the
matrix, scenario fields and adding scenarios. The Ghostty job below remains
the required real-terminal artifact and sticky-comment path.

## Agent contract for UI changes

For every UI change, the agent's final answer and the PR conversation must
carry this line:

```text
UI artifacts: <url> (present | missing: reason)
```

Use the Actions run URL or the artifact link as `<url>`. The workflow's
sticky comment supplies the line automatically; copy it into the final answer
and keep it in the PR record. A UI change without a `present` artifact is not
done. Do not hide render, layout, key handling, palette, sidebar, settings, or
panel changes as a refactor to skip this path.

## Reproduce locally

Capture does not need a local Harbor build if a built binary or `.dll` exists
from CI or an installed release:

```bash
tools/ui-artifacts/capture.sh \
  --cli /path/to/Harbor.App.Cli \
  --out /tmp/harbor-ui-artifacts
```

Or pass a built `apps/Harbor.App.Cli/bin/Release/net11.0/Harbor.App.Cli.dll`.
The wrapper starts Xvfb when needed and requires `python3`, `ghostty`,
`xvfb-run`, `xdotool`, `tmux`, and ImageMagick `import`. Report/gallery logic
can be checked without a display:

```bash
python3 tools/ui-artifacts/ui_artifacts.py --self-test
```

CI installs its toolchain with `tools/ui-artifacts/install-ci-deps.sh`: Xvfb,
xdotool, ImageMagick, tmux, fonts, and a sha256-verified pinned Ghostty
package from `mkasberg/ghostty-ubuntu` for Ubuntu 24.04 or 26.04 on amd64 or
arm64. The pins match the manual `acceptance.yml` UI job. That script is for
the Ubuntu CI runner; locally install or use your existing terminal tooling.

## Limitations and fallback

Ghostty is required for the capture. If the pinned package cannot install or
Ghostty fails to start, the job fails with the install or Ghostty log and the
`missing` notification; it does not silently substitute a pipeline capture.
The VHS/ttyd toolchain used by `demo.yml` drives deterministic recorded tapes,
not arbitrary interactive keys with visible-state assertions, so it is not
used as a drop-in fallback here. If the runner image moves to an Ubuntu
release outside the pin table, update `tools/ui-artifacts/install-ci-deps.sh`
and the matching acceptance pin in `.github/workflows/acceptance.yml` together.

The tmux layer sits between Ghostty and the app so assertions can read the
visible grid. It changes no application state; the screenshots still come from
the real Ghostty window. Terminal key encoding for chords that Ghostty and
tmux can collapse (for example `Ctrl+Shift+<letter>`) is exercised by the PTY
and unit tests instead; the artifact scenarios use keys with unambiguous wire
encoding.
