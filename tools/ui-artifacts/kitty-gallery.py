#!/usr/bin/env python3
"""Capture the full ui-debug gallery in real Ghostty windows.

Each selected gallery scenario runs `harbor ui-debug --scenario <id>
--present` directly in Ghostty under Xvfb (no tmux, so Kitty APC graphics are
not stripped), and the real window is screenshotted with ImageMagick. The raw
PTY stream is recorded so Kitty-capable scenarios can prove the `ESC_G f=100`
transmit sequence reached Ghostty. Shards write deterministic artifact names
(`screenshots/<id>.png`, `manifest.json`, `index.html`, `logs/<id>-kitty.log`).
"""
from __future__ import annotations

import argparse
import fnmatch
import html
import json
import os
import re
import shlex
import shutil
import signal
import subprocess
import sys
import tempfile
import time
import traceback
from dataclasses import dataclass
from pathlib import Path

ITEM_RE = re.compile(r"^([a-z0-9-]+)\s+(\d+)x(\d+)\s+frames=(\d+)\s+(.*)$")


@dataclass
class Scenario:
    id: str
    group: str
    cols: int
    rows: int
    frames: int
    title: str


@dataclass
class Result:
    scenario: Scenario
    status: str = "pending"
    error: str = ""
    kitty_transmits: int = 0
    image: str = ""
    duration: float = 0.0


def _run(cmd: list[str], *, timeout: float = 20.0, env: dict[str, str] | None = None) -> subprocess.CompletedProcess[str]:
    try:
        return subprocess.run(
            cmd,
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=timeout,
            env=env,
        )
    except subprocess.TimeoutExpired as ex:
        return subprocess.CompletedProcess(cmd, 124, ex.stdout or "", f"timeout after {timeout:.1f}s")
    except OSError as ex:
        return subprocess.CompletedProcess(cmd, 127, "", str(ex))


def _write_text(path: Path, text: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8")


def _tail(path: Path, limit: int = 1200) -> str:
    try:
        return path.read_text(encoding="utf-8", errors="replace")[-limit:].strip()
    except OSError:
        return ""


def _child_command(cli: str) -> list[str]:
    path = Path(cli).resolve()
    if str(path).endswith(".dll"):
        dotnet = shutil.which("dotnet")
        if not dotnet:
            raise RuntimeError("CLI is a .dll but dotnet is not on PATH")
        return [dotnet, "exec", str(path)]
    return [str(path)]


def parse_catalog(output: str) -> list[Scenario]:
    items: list[Scenario] = []
    group = ""
    for raw in output.splitlines():
        line = raw.strip()
        if line.startswith("[") and "]" in line:
            group = line[1 : line.index("]")]
            continue
        match = ITEM_RE.match(line)
        if not match:
            continue
        items.append(
            Scenario(
                id=match.group(1),
                group=group or "gallery",
                cols=int(match.group(2)),
                rows=int(match.group(3)),
                frames=int(match.group(4)),
                title=match.group(5).strip(),
            )
        )
    return items


def _list_env(home: Path) -> dict[str, str]:
    env = {
        "PATH": os.environ.get("PATH", "/usr/local/bin:/usr/bin:/bin"),
        "HOME": str(home),
        "XDG_CONFIG_HOME": str(home / ".config"),
        "XDG_CACHE_HOME": str(home / ".cache"),
        "XDG_DATA_HOME": str(home / ".local" / "share"),
        "TMPDIR": str(home / "tmp"),
        "TERM": "xterm-256color",
        "HARBOR_TUI": "cellforge",
        "HARBOR_SKIP_ONBOARDING": "1",
        "HARBOR_LOGLEVEL": "Error",
        "COLORTERM": "truecolor",
        "LC_ALL": "C.UTF-8",
        "LANG": "C.UTF-8",
        "DOTNET_NOLOGO": "1",
        "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
        "DOTNET_SKIP_FIRST_TIME_EXPERIENCE": "1",
        "DOTNET_CLI_HOME": str(home / ".dotnet"),
    }
    for path in (home / ".harbor", home / ".config", home / ".cache", home / ".local" / "share", home / "tmp"):
        path.mkdir(parents=True, exist_ok=True)
    if os.environ.get("DOTNET_ROOT"):
        env["DOTNET_ROOT"] = os.environ["DOTNET_ROOT"]
    return env


def discover_scenarios(cli: str, work: Path) -> list[Scenario]:
    home = work / "catalog-home"
    command = _child_command(cli) + ["ui-debug", "--list"]
    result = _run(command, timeout=60, env=_list_env(home))
    if result.returncode != 0:
        detail = (result.stderr or result.stdout or "").strip()[-1200:]
        raise RuntimeError(f"ui-debug --list failed ({result.returncode}): {detail}")
    items = parse_catalog(result.stdout)
    if not items:
        raise RuntimeError("ui-debug --list returned no scenarios")
    return items


def _color_count(path: Path) -> int:
    result = _run(["convert", str(path), "-format", "%k", "info:"], timeout=10)
    raw = result.stdout.strip()
    return int(raw) if result.returncode == 0 and raw.isdigit() else 0


def _scene_script(
    base: Path,
    scenario: Scenario,
    command: list[str],
    linger_ms: int,
) -> tuple[Path, Path, Path]:
    ws = base / "ws"
    home = base / "home"
    tmp = base / "tmp"
    for path in (ws, home / ".harbor", home / ".config", home / ".cache", home / ".local" / "share", tmp):
        path.mkdir(parents=True, exist_ok=True)
    exit_code = base / "exit-code.txt"
    typescript = base / "typescript.log"
    present = base / "present-harbor.sh"
    run = base / "run-harbor.sh"
    env = _list_env(home)
    env["HARBOR_INLINE_IMAGE"] = "kitty"
    env["TMPDIR"] = str(tmp)
    lines = [
        "#!/bin/sh",
        f"cd {shlex.quote(str(ws))} || exit 1",
        "env -i \\",
    ]
    for key, value in env.items():
        if key == "TERM":
            lines.append('  TERM="${TERM:-xterm-256color}" \\')
        else:
            lines.append(f"  {key}={shlex.quote(value)} \\")
    full_command = command + [
        "ui-debug",
        "--scenario",
        scenario.id,
        "--present",
        "--hold",
        "0",
        "--linger",
        str(linger_ms),
    ]
    lines.append("  " + " ".join(shlex.quote(part) for part in full_command))
    lines.append("rc=$?")
    lines.append(f"printf '%s\\n' \"$rc\" > {shlex.quote(str(exit_code))}")
    lines.append("exit $rc")
    _write_text(present, "\n".join(lines) + "\n")
    present.chmod(0o755)
    run_lines = [
        "#!/bin/sh",
        f"cd {shlex.quote(str(base))} || exit 1",
        "exec script -q -e -c "
        + shlex.quote(str(present))
        + " "
        + shlex.quote(str(typescript)),
    ]
    _write_text(run, "\n".join(run_lines) + "\n")
    run.chmod(0o755)
    return run, exit_code, typescript


def _kill_group(proc: subprocess.Popen[bytes] | None) -> None:
    if proc is None:
        return
    try:
        os.killpg(proc.pid, signal.SIGTERM)
    except OSError:
        try:
            proc.terminate()
        except OSError:
            pass
    try:
        proc.wait(timeout=2)
    except Exception:
        try:
            os.killpg(proc.pid, signal.SIGKILL)
        except OSError:
            try:
                proc.kill()
            except OSError:
                pass
        try:
            proc.wait(timeout=2)
        except Exception:
            pass


def capture_scenario(
    cli: str,
    scenario: Scenario,
    work: Path,
    out: Path,
    *,
    linger_ms: int,
    window_timeout: float,
) -> Result:
    started = time.time()
    result = Result(scenario)
    base = work / f"{scenario.id}"
    base.mkdir(parents=True, exist_ok=True)
    command = _child_command(cli)
    run_script, exit_code, typescript = _scene_script(base, scenario, command, linger_ms)
    ghostty = shutil.which("ghostty")
    if not ghostty:
        raise RuntimeError("ghostty not found on PATH")
    ghostty_log = out / "logs" / f"{scenario.id}-ghostty.log"
    ghostty_log.parent.mkdir(parents=True, exist_ok=True)
    ghostty_fh = ghostty_log.open("wb")
    width = max(640, scenario.cols * 9 + 20)
    height = max(480, scenario.rows * 20 + 30)
    env = os.environ.copy()
    env["HOME"] = str(base / "home")
    env["XDG_CONFIG_HOME"] = str(base / "home" / ".config")
    proc = subprocess.Popen(
        [
            ghostty,
            "--gtk-single-instance=false",
            "--window-decoration=false",
            "--window-width=1400",
            "--window-height=900",
            "--font-size=11",
            "-e",
            str(run_script),
        ],
        stdout=ghostty_fh,
        stderr=subprocess.STDOUT,
        env=env,
        start_new_session=True,
    )
    shot_rel = f"screenshots/{scenario.id}.png"
    shot_path = out / shot_rel
    shot_path.parent.mkdir(parents=True, exist_ok=True)
    wid = ""
    try:
        deadline = time.time() + 20
        while time.time() < deadline:
            if proc.poll() is not None and not wid:
                raise RuntimeError(f"ghostty exited ({proc.returncode}) before opening a window; log:\n{_tail(ghostty_log)}")
            found = _run(["xdotool", "search", "--onlyvisible", "--class", "ghostty"], timeout=5)
            ids = [line.strip() for line in found.stdout.splitlines() if line.strip().isdigit()]
            if ids:
                wid = ids[-1]
                break
            time.sleep(0.15)
        if not wid:
            raise RuntimeError(f"ghostty window did not appear; log:\n{_tail(ghostty_log)}")
        _run(["xdotool", "windowfocus", wid], timeout=5)
        _run(["xdotool", "windowsize", wid, str(width), str(height)], timeout=5)
        _run(["xdotool", "windowmove", wid, "0", "0"], timeout=5)

        deadline = time.time() + window_timeout
        rendered = False
        while time.time() < deadline:
            shot = _run(["import", "-window", wid, str(shot_path)], timeout=15)
            if shot.returncode == 0 and shot_path.is_file() and shot_path.stat().st_size > 512:
                if _color_count(shot_path) >= 12:
                    rendered = True
                    break
            if proc.poll() is not None and exit_code.is_file():
                break
            time.sleep(0.2)
        if not rendered:
            _run(["import", "-window", "root", str(shot_path)], timeout=15)
            if not shot_path.is_file() or shot_path.stat().st_size <= 512 or _color_count(shot_path) < 12:
                raise RuntimeError(f"no rendered frame captured for {scenario.id}; log:\n{_tail(ghostty_log)}")
        time.sleep(0.35)
        final = _run(["import", "-window", wid, str(shot_path)], timeout=15)
        if final.returncode != 0:
            raise RuntimeError(f"final screenshot failed for {scenario.id}: {final.stderr.strip()[:300]}")
        head = shot_path.read_bytes()[:8]
        if head != b"\x89PNG\r\n\x1a\n":
            raise RuntimeError(f"screenshot is not a PNG: {shot_path}")

        exit_deadline = time.time() + max(5.0, linger_ms / 1000.0 + 4.0)
        rc = None
        while time.time() < exit_deadline:
            if exit_code.is_file():
                raw = exit_code.read_text(encoding="utf-8", errors="replace").strip()
                rc = raw
                break
            if proc.poll() is not None and exit_code.is_file():
                raw = exit_code.read_text(encoding="utf-8", errors="replace").strip()
                rc = raw
                break
            time.sleep(0.1)
        raw = typescript.read_bytes() if typescript.is_file() else b""
        transmits = raw.count(b"\x1b_Gf=100")
        apc = raw.count(b"\x1b_G")
        result.kitty_transmits = transmits
        _write_text(
            out / "logs" / f"{scenario.id}-kitty.log",
            f"raw Kitty APC sequences={apc}\nKitty PNG transmit sequences (f=100)={transmits}\n",
        )
        if rc is not None and rc != "0":
            raise RuntimeError(f"ui-debug --present exited {rc}")
        if "kitty" in scenario.id and transmits == 0:
            raise RuntimeError("expected Kitty PNG transmit (ESC_G f=100) but none reached Ghostty")
        result.image = shot_rel
        result.status = "passed"
    except Exception as ex:  # noqa: BLE001
        result.status = "failed"
        result.error = str(ex)
    finally:
        _kill_group(proc)
        try:
            ghostty_fh.close()
        except Exception:
            pass
    result.duration = round(time.time() - started, 2)
    return result


def write_outputs(out: Path, results: list[Result], shard_index: int, shard_count: int) -> None:
    out.mkdir(parents=True, exist_ok=True)
    ordered = sorted(results, key=lambda item: item.scenario.id)
    manifest = {
        "schemaVersion": 1,
        "shardIndex": shard_index,
        "shardCount": shard_count,
        "scenarios": [
            {
                "id": r.scenario.id,
                "group": r.scenario.group,
                "title": r.scenario.title,
                "cols": r.scenario.cols,
                "rows": r.scenario.rows,
                "frames": r.scenario.frames,
                "status": r.status,
                "image": r.image,
                "kittyTransmits": r.kitty_transmits,
                "error": r.error,
                "durationSeconds": r.duration,
            }
            for r in ordered
        ],
    }
    _write_text(out / "manifest.json", json.dumps(manifest, indent=2) + "\n")

    esc = html.escape
    groups: dict[str, list[Result]] = {}
    for result in ordered:
        groups.setdefault(result.scenario.group, []).append(result)
    cards: list[str] = []
    for group in sorted(groups):
        figures: list[str] = []
        for r in groups[group]:
            if r.status == "passed" and r.image:
                figures.append(
                    f'<figure class="shot"><a href="{esc(r.image)}">'
                    f'<img src="{esc(r.image)}" loading="lazy" alt="{esc(r.scenario.id)}"></a>'
                    f"<figcaption><code>{esc(r.scenario.id)}</code> {esc(r.scenario.title)}"
                    f' <span class="meta">{r.scenario.cols}x{r.scenario.rows} · kitty={r.kitty_transmits}</span>'
                    "</figcaption></figure>"
                )
            else:
                figures.append(
                    f'<figure class="shot failed"><div class="error">FAILED {esc(r.scenario.id)}: {esc(r.error)}</div></figure>'
                )
        cards.append(
            f'<section class="group" id="{esc(group)}"><h2>{esc(group)}</h2>'
            f'<div class="shots">{"".join(figures)}</div></section>'
        )
    passed = sum(1 for r in results if r.status == "passed")
    page = f"""<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Harbor real Ghostty gallery — shard {shard_index}/{shard_count}</title>
<style>
:root {{ color-scheme: dark; --bg:#101418; --panel:#171d23; --line:#2a343d; --text:#e6edf3; --muted:#9aa7b2; --bad:#ff6b6b; }}
* {{ box-sizing:border-box; }}
body {{ margin:0; font:14px/1.45 system-ui,-apple-system,"Segoe UI",sans-serif; background:var(--bg); color:var(--text); }}
header, main {{ max-width:1500px; margin:0 auto; padding:20px; }}
h1 {{ margin:0 0 6px; font-size:24px; }}
h2 {{ margin:0 0 8px; font-size:18px; }}
code {{ background:#0b0f13; padding:1px 4px; border-radius:4px; }}
.meta {{ color:var(--muted); }}
.group {{ border:1px solid var(--line); border-radius:10px; padding:16px; margin:18px 0; background:var(--panel); }}
.shots {{ display:grid; grid-template-columns:repeat(auto-fit,minmax(420px,1fr)); gap:14px; }}
figure {{ margin:0; }}
figure img {{ width:100%; height:auto; border:1px solid var(--line); border-radius:6px; background:#000; }}
figcaption {{ margin-top:6px; color:var(--muted); }}
.failed {{ border:1px solid var(--bad); padding:12px; border-radius:6px; }}
.error {{ color:var(--bad); white-space:pre-wrap; }}
</style>
</head>
<body>
<header>
<h1>Harbor real Ghostty gallery</h1>
<p class="meta">shard {shard_index}/{shard_count} · {passed}/{len(results)} scenarios passed · screenshots captured directly from Ghostty under Xvfb (no tmux)</p>
</header>
<main>{''.join(cards)}</main>
</body>
</html>
"""
    _write_text(out / "index.html", page)


def _self_test() -> int:
    sample = """harbor ui-debug gallery: 2 scenarios in 2 groups
validation: ok

[welcome] 1 scenario(s)
  welcome-kitty-legacy  140x40  frames=1  Welcome Kitty mascot
[workspace] 1 scenario(s)
  workspace-left  108x34  frames=2  Workspace left
"""
    parsed = parse_catalog(sample)
    assert [item.id for item in parsed] == ["welcome-kitty-legacy", "workspace-left"], parsed
    assert parsed[0].group == "welcome" and parsed[0].cols == 140 and parsed[0].frames == 1
    with tempfile.TemporaryDirectory(prefix="kitty-gallery-selftest-") as tmp:
        out = Path(tmp) / "out"
        results = [
            Result(parsed[0], status="passed", kitty_transmits=2, image="screenshots/welcome-kitty-legacy.png"),
            Result(parsed[1], status="passed", image="screenshots/workspace-left.png"),
        ]
        write_outputs(out, results, 0, 1)
        manifest = json.loads((out / "manifest.json").read_text(encoding="utf-8"))
        assert manifest["shardCount"] == 1 and len(manifest["scenarios"]) == 2
        page = (out / "index.html").read_text(encoding="utf-8")
        assert "welcome-kitty-legacy" in page and "workspace-left" in page
        assert "screenshots/welcome-kitty-legacy.png" in page
    print("kitty-gallery --self-test: ok")
    return 0


def _select(items: list[Scenario], selectors: list[str]) -> list[Scenario]:
    if not selectors:
        return items
    chosen: list[Scenario] = []
    seen: set[str] = set()
    for item in items:
        for selector in selectors:
            if item.id == selector or fnmatch.fnmatchcase(item.id, selector):
                if item.id not in seen:
                    seen.add(item.id)
                    chosen.append(item)
                break
    missing = [selector for selector in selectors if not any(selector == s.id or fnmatch.fnmatchcase(s.id, selector) for s in items)]
    if missing:
        raise RuntimeError(f"unknown scenario selector(s): {', '.join(missing)}")
    return chosen


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Capture full ui-debug gallery in real Ghostty over Kitty")
    parser.add_argument("--cli", help="Path to Harbor.App.Cli executable or .dll")
    parser.add_argument("--out", help="Output directory for screenshots, logs, manifest and index")
    parser.add_argument("--shard-index", type=int, default=0)
    parser.add_argument("--shard-count", type=int, default=1)
    parser.add_argument("--scenario", action="append", default=[], help="Scenario id or glob (repeatable; default all)")
    parser.add_argument("--linger-ms", type=int, default=1500)
    parser.add_argument("--window-timeout", type=float, default=15.0)
    parser.add_argument("--keep-work", action="store_true")
    parser.add_argument("--verbose", action="store_true")
    parser.add_argument("--self-test", action="store_true")
    args = parser.parse_args(argv)
    if args.self_test:
        return _self_test()
    if not args.cli or not args.out:
        parser.error("--cli and --out are required")
    if args.shard_count <= 0 or args.shard_index < 0 or args.shard_index >= args.shard_count:
        parser.error("shard-index must be in [0, shard-count)")
    if not os.environ.get("DISPLAY"):
        print("kitty-gallery: DISPLAY is not set; run through tools/ui-artifacts/kitty-gallery.sh", file=sys.stderr)
        return 2
    missing = [name for name in ("ghostty", "xdotool", "import", "convert", "script") if shutil.which(name) is None]
    if missing:
        print("kitty-gallery: missing required commands: " + ", ".join(missing), file=sys.stderr)
        return 2
    out = Path(args.out).resolve()
    out.mkdir(parents=True, exist_ok=True)
    work = Path(tempfile.mkdtemp(prefix="kitty-gallery-"))
    exit_code = 1
    try:
        if args.verbose:
            print(f"kitty-gallery: discovering scenarios via {args.cli}", flush=True)
        items = discover_scenarios(args.cli, work)
        selected = _select(items, args.scenario)
        shard = [item for index, item in enumerate(selected) if index % args.shard_count == args.shard_index]
        print(
            f"kitty-gallery: shard {args.shard_index}/{args.shard_count}; "
            f"{len(shard)}/{len(selected)} scenarios",
            flush=True,
        )
        results: list[Result] = []
        for index, scenario in enumerate(shard, start=1):
            result = capture_scenario(
                args.cli,
                scenario,
                work,
                out,
                linger_ms=args.linger_ms,
                window_timeout=args.window_timeout,
            )
            results.append(result)
            print(
                f"kitty-gallery: [{index}/{len(shard)}] {scenario.id} -> {result.status}"
                + (f" ({result.error[:160]})" if result.error else ""),
                flush=True,
            )
            if result.status != "passed" and args.verbose and result.error:
                print(f"  error: {result.error}", file=sys.stderr, flush=True)
        write_outputs(out, results, args.shard_index, args.shard_count)
        failed = [r for r in results if r.status != "passed"]
        print(f"kitty-gallery: {len(results) - len(failed)}/{len(results)} passed; index={out / 'index.html'}", flush=True)
        exit_code = 0 if not failed else 1
    except Exception as ex:  # noqa: BLE001
        print(f"kitty-gallery: {ex}", file=sys.stderr)
        if args.verbose:
            traceback.print_exc()
        exit_code = 1
    finally:
        if not args.keep_work:
            shutil.rmtree(work, ignore_errors=True)
    return exit_code


if __name__ == "__main__":
    sys.exit(main())
