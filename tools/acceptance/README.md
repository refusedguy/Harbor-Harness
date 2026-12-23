# Acceptance tooling

Reusable scripts for manual acceptance runs. They write artifacts outside the repository and are report-only: memory and timing numbers are not merge gates.

## Measure memory

```bash
tools/acceptance/measure-memory.sh <binary> <fixtures-dir> <out-dir> [KEY=VALUE ...]
```

`fixtures-dir` contains fixture directories with `sessions/*.jsonl`, or is a single fixture directory. The script copies each fixture under `<out-dir>/work`, starts headless `serve`, attaches through a PTY, samples `/proc/<pid>/status` and `/proc/<pid>/smaps_rollup`, stops both processes, and prints a Markdown table and raw rows. All values are MiB. Use `GCConserveMemory` or other settings as `KEY=VALUE` arguments.

## Collect a heap dump

```bash
tools/acceptance/dump-heap.sh <binary> <session.jsonl> <session-id> <out-dir> [dotnet-dump]
```

Use a CoreCLR dev-diagnostics binary. The script copies the session file into an isolated `HARBOR_HOME` under `<out-dir>/work`, starts `serve`, attaches with CellForge under a PTY, collects a Full dump, stops the daemon, and runs `dumpheap -stat`. It writes `after.dmp`, `dumpheap-stat.txt`, and logs under `<out-dir>`.

## Capture UI and live scenarios

```bash
tools/acceptance/live-ui-xvfb.sh <binary> <workspace-dir> <out-dir> \
  [--mode static|live|all|brand] [--config FILE|DIR] [--home DIR]
```

The script checks for `ghostty`, `xvfb-run`, `xdotool`, `import`, `git`, and `rg` before starting, then re-executes itself under `xvfb-run` and captures screens without OCR. Missing prerequisites stop the run with a message that names the missing commands.

- `static` captures `01-initial` through `10-undo`: settings open, appearance, toggle, close, context, `!git status`, `@` picker, typed composer, and `/undo`.
- `brand` captures the 3D mascot gallery through `harbor ui-debug --present` inside real Ghostty: all five candidates (`portopus`, `seal`, `beacon`, `bosun-cat`, `hermit-shell`) in 3d and kitty modes across welcome splash, idle, tool-edit, subagents, approval, cache-jackpot, high-context, compacting, aborted and `/boop` Deal With It glasses; the custom JSON mascot (`samples/mascots/custom-demo.json`) plus its `/settings` selection; key-state live-tick GIFs per candidate and mode when ImageMagick is present; headless `harbor mascot render <id> --states all --mode kitty --style all` contact sheets and metrics JSON for all five built-ins plus `custom-demo`, `lantern-owl`, and `coral-crab` under `contact-sheets/`; and PNG renders of `assets/brand/*.svg` when `rsvg-convert` or ImageMagick is present.
- `live` runs the OpenRouter edit-diff/undo and two-parallel-subagents/queued scenarios only when `HARBOR_LIVE=1` and `OPENROUTER_API_KEY` are set. The key is never printed or written to artifacts. Live runs call a paid provider and are manual.
- `all` runs static captures, the brand gallery, then live scenarios when enabled.

Every scenario gets a fresh HOME and workspace under the provided directories. Without `--config`, the script writes a local CellForge config template.

## Workflow

`.github/workflows/acceptance.yml` is `workflow_dispatch` only. Run it with the id of a completed `dev-diagnostics` run:

```bash
gh workflow run acceptance.yml -f diagnostics_run_id=<run-id> -f rid=linux-x64
```

It has three manual jobs:

- `scripts` checks shell syntax and `--help` output.
- `memory-smoke` downloads the AOT and CoreCLR artifacts for the RID, builds a small fixture from `tests/Harbor.Storage.Jsonl.Tests/fixtures/session-format-v1-current.jsonl` under `$RUNNER_TEMP`, runs `measure-memory.sh` on the AOT binary, and uploads the report and logs.
- `ui-static` downloads the AOT artifact, installs the UI prerequisites, runs `live-ui-xvfb.sh --mode static`, then runs `live-ui-xvfb.sh --mode brand` for the mascot/logo gallery, and uploads both artifacts (`acceptance-ui-static-*` and `acceptance-brand-gallery-*`).

Ubuntu does not ship Ghostty in the default apt repositories before 26.04, so `ui-static` installs a pinned community package from `mkasberg/ghostty-ubuntu` release `1.4.0-0-ppa2` for Ubuntu 26.04 (the latest release supporting Ubuntu 24.04 is `1.3.1-0-ppa2`) with sha256 verification. The step selects the pinned Ubuntu 24.04 or 26.04 package for amd64 or arm64 and fails clearly for any other `VERSION_ID` or architecture. It also installs `xvfb`, `xdotool`, `imagemagick` (`import`), `librsvg2-bin` (`rsvg-convert` for logo PNGs), `fonts-dejavu-core`, and `ripgrep` from apt.

The live OpenRouter scenarios are not run by the workflow.

The workflow needs only `contents: read` and `actions: read` with `GITHUB_TOKEN`. It is not a required check and does not run on pull requests or a schedule.
