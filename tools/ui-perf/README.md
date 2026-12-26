# TUI PTY resource sampler

`ui_perf.py` measures a Harbor TUI process running the focused welcome screen in
a real PTY and reports CPU, RSS/HWM, threads, PTY write bytes, synchronized-frame
markers, Kitty APC commands and Kitty deletes. It is report-only: it has no
pass/fail thresholds, and it never runs a local dotnet build. Point it at an
installed binary or a CI artifact.

## Relationship to existing performance tools

| Tool | Covers |
|---|---|
| [`tools/ui-perf/ui_perf.py`](./ui_perf.py) | Steady-state focused welcome screen in a PTY: CPU, RSS/HWM, PTY bytes, frame markers, Kitty APC/delete rate. |
| [`tools/measure-tui-ttff.sh`](../measure-tui-ttff.sh) | Spawn-to-first-frame latency on a real PTY. |
| [`tools/acceptance/measure-memory.sh`](../acceptance/measure-memory.sh) | Daemon/attach memory after fixture replay. |
| [`tools/acceptance/dump-heap.sh`](../acceptance/dump-heap.sh) | CoreCLR full heap dump and `dumpheap -stat`. |
| [`tools/startup-budget.sh`](../startup-budget.sh) | Startup time and peak RSS for `version`, `providers`, `serve`. |
| [`tools/load/`](../load/README.md) | Offline CLI/daemon multi-turn scenarios with fake provider. |
| `tests/Harbor.Tui.PerfTests` | In-process renderer, input-latency, allocation and `perf-gate` contracts (see [docs/BENCHMARKS.md](../../docs/BENCHMARKS.md) §4.6). |

The gap this fills is the idle interactive welcome loop, where the process is
not doing agent work but is still painting the welcome stage and encoding Kitty
tiles. Terminal-emulator rendering cost is deliberately outside the process
measurement.

## Requirements

- Python 3.10 or newer (standard library only).
- Linux `/proc` for CPU, RSS, HWM, threads and write counters.
- A Harbor binary: installed `harbor`, or an AOT/CoreCLR CI artifact from
  `.github/workflows/dev-diagnostics.yml` or `.github/workflows/release.yml`.

## Usage

```bash
# Focused welcome, Kitty enabled, full effects (JSON on stdout)
tools/ui-perf/ui_perf.py --binary ~/.local/bin/harbor --duration 10 --label aot

# Markdown-friendly table + JSON file, cell fallback instead of Kitty
tools/ui-perf/ui_perf.py --binary build/Harbor.App.Cli --no-kitty \
  --duration 10 --format table --json /tmp/ui-perf-nokitty.json

# Reduced-motion static screen, effects off, and unfocused comparison
tools/ui-perf/ui_perf.py --binary ~/.local/bin/harbor --reduced-motion --duration 5
tools/ui-perf/ui_perf.py --binary ~/.local/bin/harbor --effects off --unfocused-seconds 3

# Validate the PTY sampler without Harbor or a dotnet build
tools/ui-perf/ui_perf.py --self-test
```

The script writes a throwaway `HOME`/`HARBOR_HOME` with an offline mock provider
and passes `HARBOR_INLINE_IMAGE=kitty|off`, `HARBOR_TUI=cellforge` and, when
requested, `HARBOR_REDUCED_MOTION=1`. `--config FILE` merges a JSON override on
top of the default welcome config; `apiKeys` are always stripped. `--scene`,
`--effects`, `--cols`, `--rows`, `--cpus N` (child affinity), `--home-root`
(keep the generated home), `--warmup` and `--sample-interval` are available.
Use `--help` for the full list.

## Metrics

All rates are per wall-clock second over the focused sample window, after a
warmup period and a focus-in event (`CSI I`).

- `cpu_pct`, `user_pct`, `sys_pct` from `/proc/<pid>/stat` ticks across all
  threads of the process.
- `rss_mb` from `VmRSS`; `peak_rss_mb` from `VmHWM` at the end of the window;
  `samples` records the per-interval series.
- `pty_bytes_per_s` from the harness reading the PTY master; `wchar_bytes_per_s`
  from `/proc/<pid>/io`.
- `frames_per_s` counts synchronized-output frame starts (`ESC [ ? 2026h`) sent
  to the PTY. Frames whose cell diff and image layer produce no bytes are
  dropped by the encoder and do not increment this counter; it is a visible
  write rate, not the internal wake-loop tick rate.
- `kitty_apc_per_s` counts `ESC _ G` APC introductions; `kitty_deletes_per_s`
  counts `ESC _ G a = d` delete commands.
- `unfocused` repeats the measurement after a focus-out event (`CSI O`) when
  `--unfocused-seconds` is positive.

## Limitations

- The PTY is not Ghostty/Kitty; terminal-side glyph/bitmap compositing and GPU
  cost are not measured. Run a real terminal capture with
  [`tools/acceptance/live-ui-xvfb.sh`](../acceptance/live-ui-xvfb.sh) when the
  terminal process itself is suspect.
- Only the welcome idle scenario is modeled. Workspace sessions, overlays,
  streaming and input latency remain covered by the existing load and in-process
  perf suites.
- Numbers vary with CPU governor, load, binary build shape (AOT vs CoreCLR
  diagnostics) and terminal size. Compare runs from the same machine, binary
  shape, config and duration; do not use a single run as a gate.
- `frames_per_s` counts PTY writes, so a renderer change that coalesces
  identical frames can keep visible frames equal while changing the internal
  wake-loop work. Check CPU and `frames_per_s` together.
