#!/usr/bin/env python3
"""Measure a Harbor TUI process in a real PTY (report-only).

The tool launches a prebuilt Harbor binary (installed or CI artifact; no local
dotnet build), points HOME/HARBOR_HOME at a throwaway directory, opens the
CellForge TUI in a PTY, focuses the window, and samples /proc while the welcome
screen animates. It reports CPU, RSS/HWM, threads, PTY write bytes, sync-frame
markers, Kitty APC counts and Kitty deletes. It works without a real terminal
emulator: the PTY stands in for Ghostty/Kitty and terminal-side rendering cost
is intentionally outside the measurement.

This complements, rather than replaces:
  * tools/measure-tui-ttff.sh       spawn-to-first-frame on a real PTY
  * tools/acceptance/measure-memory.sh  daemon/attach memory sampling
  * tools/acceptance/dump-heap.sh   CoreCLR heap dumps
  * tools/load/                     offline CLI/daemon scenarios
  * tools/startup-budget.sh         startup time and peak RSS
  * tests/Harbor.Tui.PerfTests      in-process renderer/perf-gate suite

Usage:
  tools/ui-perf/ui_perf.py --binary ~/.local/bin/harbor --duration 10
  tools/ui-perf/ui_perf.py --binary build/Harbor.App.Cli --no-kitty --json out.json
  tools/ui-perf/ui_perf.py --self-test
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import pty
import select
import shutil
import signal
import struct
import subprocess
import sys
import tempfile
import termios
import time
import fcntl

SYNC_BEGIN = b"\x1b[?2026h"
KITTY_APC = b"\x1b_G"
KITTY_DELETE = b"\x1b_Ga=d"
FOCUS_IN = b"\x1b[I"
FOCUS_OUT = b"\x1b[O"

MOCK_PROVIDER = {
    "id": "mock",
    "displayName": "Mock LLM (ui-perf)",
    "description": "Offline provider fixture for interactive resource measurement.",
    "baseUrl": "http://127.0.0.1:9",
    "apiType": "openai-compatible",
    "authType": "bearer",
    "authEnvVar": "MOCK_API_KEY",
    "models": [
        {
            "id": "test-model",
            "providerId": "mock",
            "displayName": "Mock Test Model",
            "contextWindow": 128000,
            "maxOutputTokens": 4096,
            "supportsReasoning": False,
            "supportsVision": False,
            "supportsToolUse": True,
            "pricing": {"inputPerMillion": 0, "outputPerMillion": 0},
            "promptTemplate": "openai",
        }
    ],
}

DEFAULT_CONFIG = {
    "provider": "mock",
    "model": "mock/test-model",
    "agent": "code",
    "tui": "cellforge",
    "storage": "jsonl",
    "onboarded": True,
    "onboardingCompleted": True,
    "storageBackend": "jsonl",
    "apiKeys": {},
    "providers": {},
    "enabledPlugins": [],
    "disabledTools": [],
    "defaultProvider": "mock",
    "defaultModel": "mock/test-model",
    "ui": None,
    "settings": {
        "theme": "harbor-dark",
        "tokenDisplayMode": "compact",
        "showSidebar": True,
        "hints": True,
        "sidebarMode": "always",
        "sidebarSide": "left",
        "sidebarWidth": 40,
        "contextSidebarWidth": 40,
        "contextSidebarCollapsed": False,
        "sessionsStyle": "list",
        "panelsPlacement": "dock",
        "mascot": "auto",
        "quips": "off",
        "quipLocale": "auto",
        "mascotPack": "builtin",
        "mascotCandidate": "bosun-cat",
        "mascotStyle": "cel",
        "welcomeBackdrop": "swirl",
        "welcomeScene": "bosun-night-watch",
        "lastWelcomeScene": "bosun-night-watch",
        "welcomeEffects": "full",
        "welcomeTransition": "defocus",
        "resumeByCwd": False,
        "vimMode": False,
        "showTimestamps": False,
        "compactToolOutput": False,
        "autoReloadPlugins": False,
        "pluginsEnabled": False,
        "skillFreshnessPill": False,
        "showDiagnostics": False,
        "showTrace": False,
    },
    "maxSteps": 50,
    "costLimit": 10,
    "logLevel": "Warning",
}


def merge_settings(base: dict, override: dict) -> dict:
    result = json.loads(json.dumps(base))
    for key, value in override.items():
        if key == "apiKeys":
            continue
        if key == "settings" and isinstance(value, dict):
            merged = dict(result.get("settings", {}))
            merged.update(value)
            result["settings"] = merged
        else:
            result[key] = value
    return result


def prepare_home(root: str, config_override: dict | None) -> str:
    home = os.path.join(root, "home")
    harbor_home = os.path.join(home, ".harbor")
    user_home = os.path.join(home, "user-home")
    for path in (
        harbor_home,
        os.path.join(harbor_home, "providers"),
        os.path.join(harbor_home, "logs"),
        os.path.join(user_home, ".config"),
        os.path.join(user_home, ".cache"),
        os.path.join(user_home, ".local", "share"),
        os.path.join(home, "tmp"),
    ):
        os.makedirs(path, exist_ok=True)
    with open(os.path.join(harbor_home, "providers", "mock.json"), "w", encoding="utf-8") as f:
        json.dump(MOCK_PROVIDER, f)
    config = merge_settings(DEFAULT_CONFIG, config_override or {})
    with open(os.path.join(harbor_home, "config.json"), "w", encoding="utf-8") as f:
        json.dump(config, f)
    return home


def read_proc_stat(pid: int) -> tuple[int, int, int, int]:
    with open(f"/proc/{pid}/stat", encoding="ascii") as f:
        raw = f.read()
    rest = raw[raw.rfind(")") + 2:].split()
    utime = int(rest[11])
    stime = int(rest[12])
    threads = int(rest[17])
    rss_pages = int(rest[21])
    return utime, stime, threads, rss_pages


def read_proc_io(pid: int) -> dict[str, int]:
    out: dict[str, int] = {}
    try:
        with open(f"/proc/{pid}/io", encoding="ascii") as f:
            for line in f:
                key, value = line.split(":", 1)
                out[key.strip()] = int(value.strip())
    except OSError:
        pass
    return out


def read_proc_status(pid: int) -> dict[str, int]:
    out: dict[str, int] = {}
    try:
        with open(f"/proc/{pid}/status", encoding="ascii") as f:
            for line in f:
                if line.startswith(("VmRSS:", "VmHWM:", "Threads:")):
                    key, value = line.split(":", 1)
                    out[key] = int(value.strip().split()[0]) * 1024
    except OSError:
        pass
    return out


def sample_memory(pid: int) -> tuple[float, int]:
    status = read_proc_status(pid)
    rss = status.get("VmRSS", 0) / (1024 * 1024)
    hwm = status.get("VmHWM", 0)
    return rss, hwm


def drain(master: int, duration: float, proc: subprocess.Popen, collect: bool = False):
    end = time.time() + duration
    total = 0
    buf = bytearray() if collect else None
    while time.time() < end:
        if proc.poll() is not None:
            break
        r, _, _ = select.select([master], [], [], 0.02)
        if master not in r:
            continue
        try:
            data = os.read(master, 65536)
        except OSError:
            break
        if not data:
            break
        total += len(data)
        if buf is not None:
            buf += data
    return total, bytes(buf) if buf is not None else b""


def measure_window(proc: subprocess.Popen, master: int, seconds: float, sample_interval: float) -> dict:
    pid = proc.pid
    hz = os.sysconf(os.sysconf_names["SC_CLK_TCK"])
    u0, s0, _threads0, rss0_pages = read_proc_stat(pid)
    io0 = read_proc_io(pid)
    rss0_mb, hwm0 = sample_memory(pid)
    t0 = time.time()
    total_bytes = 0
    frames = 0
    kitty_apc = 0
    kitty_deletes = 0
    samples = []
    next_sample = t0 + sample_interval
    end = t0 + seconds
    while time.time() < end:
        timeout = max(0.0, min(0.02, end - time.time()))
        r, _, _ = select.select([master], [], [], timeout)
        if master in r:
            try:
                data = os.read(master, 65536)
            except OSError:
                break
            if not data:
                break
            total_bytes += len(data)
            frames += data.count(SYNC_BEGIN)
            kitty_apc += data.count(KITTY_APC)
            kitty_deletes += data.count(KITTY_DELETE)
        now = time.time()
        if now >= next_sample:
            u, s, threads, rss_pages = read_proc_stat(pid)
            io = read_proc_io(pid)
            elapsed = max(now - t0, 1e-6)
            samples.append({
                "t": round(elapsed, 2),
                "cpu_pct": round(((u + s) - (u0 + s0)) / hz / elapsed * 100, 1),
                "rss_mb": round(rss_pages * 4096 / (1024 * 1024), 1),
                "threads": threads,
                "wchar_bytes_per_s": round((io.get("wchar", 0) - io0.get("wchar", 0)) / elapsed, 0),
            })
            next_sample = now + sample_interval
    u1, s1, threads1, rss1_pages = read_proc_stat(pid)
    io1 = read_proc_io(pid)
    status = read_proc_status(pid)
    dt = max(time.time() - t0, 1e-6)
    return {
        "seconds": round(dt, 2),
        "cpu_pct": round(((u1 + s1) - (u0 + s0)) / hz / dt * 100, 1),
        "user_pct": round((u1 - u0) / hz / dt * 100, 1),
        "sys_pct": round((s1 - s0) / hz / dt * 100, 1),
        "rss_mb_start": round(rss0_mb, 1),
        "rss_mb": round(status.get("VmRSS", rss1_pages * 4096) / (1024 * 1024), 1),
        "peak_rss_mb": round(status.get("VmHWM", hwm0) / (1024 * 1024), 1),
        "threads": threads1,
        "pty_bytes_per_s": round(total_bytes / dt, 0),
        "wchar_bytes_per_s": round((io1.get("wchar", 0) - io0.get("wchar", 0)) / dt, 0),
        "syscw_per_s": round((io1.get("syscw", 0) - io0.get("syscw", 0)) / dt, 1),
        "frames_per_s": round(frames / dt, 1),
        "kitty_apc_per_s": round(kitty_apc / dt, 1),
        "kitty_deletes_per_s": round(kitty_deletes / dt, 1),
        "samples": samples,
    }


def get_version(binary_cmd: list[str], env: dict[str, str], cwd: str) -> str:
    try:
        out = subprocess.run(
            binary_cmd + ["--version"],
            env=env,
            cwd=cwd,
            capture_output=True,
            text=True,
            timeout=10,
            check=False,
        )
        text = (out.stdout or "").strip().splitlines()
        return text[0].strip() if text else ""
    except Exception:
        return ""


def sha256_file(path: str) -> str:
    if not os.path.isfile(path):
        return ""
    digest = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            digest.update(chunk)
    return digest.hexdigest()


def run_measurement(
    binary_cmd: list[str],
    *,
    label: str,
    duration: float,
    warmup: float,
    startup_timeout: float,
    sample_interval: float,
    cols: int,
    rows: int,
    kitty: bool,
    reduced_motion: bool,
    effects: str,
    scene: str | None,
    config_override: dict | None,
    unfocused_seconds: float,
    cpus: int,
    keep_home: bool,
    home_root: str | None = None,
) -> dict:
    work_root = home_root or tempfile.mkdtemp(prefix="harbor-ui-perf-")
    keep = keep_home or home_root is not None
    proc = None
    master = None
    try:
        home = prepare_home(work_root, config_override)
        harbor_home = os.path.join(home, ".harbor")
        user_home = os.path.join(home, "user-home")
        env = os.environ.copy()
        env.update({
            "HOME": user_home,
            "USERPROFILE": user_home,
            "XDG_CONFIG_HOME": os.path.join(user_home, ".config"),
            "XDG_CACHE_HOME": os.path.join(user_home, ".cache"),
            "XDG_DATA_HOME": os.path.join(user_home, ".local", "share"),
            "TMPDIR": os.path.join(home, "tmp"),
            "HARBOR_HOME": harbor_home,
            "HARBOR_TUI": "cellforge",
            "HARBOR_SKIP_ONBOARDING": "1",
            "HARBOR_NO_AUTOTITLE": "1",
            "HARBOR_UPDATE_DISABLED": "1",
            "HARBOR_UPDATE_AUTO_APPLY": "0",
            "HARBOR_LOGLEVEL": "Warning",
            "TERM": "xterm-ghostty",
            "TERM_PROGRAM": "ghostty",
            "GHOSTTY_RESOURCES_DIR": "/usr/share/ghostty",
            "GHOSTTY_BIN_DIR": "/usr/bin",
            "COLORTERM": "truecolor",
            "LANG": "C.UTF-8",
            "LC_ALL": "C.UTF-8",
            "HARBOR_INLINE_IMAGE": "kitty" if kitty else "off",
            "MOCK_API_KEY": "ui-perf-offline-key",
        })
        if reduced_motion:
            env["HARBOR_REDUCED_MOTION"] = "1"
        if scene:
            env["HARBOR_WELCOME_SCENE"] = scene
        config = merge_settings(DEFAULT_CONFIG, config_override or {})
        settings = config.setdefault("settings", {})
        settings["welcomeEffects"] = effects
        if scene:
            settings["welcomeScene"] = scene
            settings["lastWelcomeScene"] = scene
        # Write the final overrides after env-dependent settings are resolved.
        with open(os.path.join(harbor_home, "config.json"), "w", encoding="utf-8") as f:
            json.dump(config, f)

        def preexec():
            os.setsid()
            if cpus > 0:
                os.sched_setaffinity(0, set(range(cpus)))

        master, slave = pty.openpty()
        fcntl.ioctl(slave, termios.TIOCSWINSZ, struct.pack("HHHH", rows, cols, 0, 0))
        proc = subprocess.Popen(
            binary_cmd,
            stdin=slave,
            stdout=slave,
            stderr=slave,
            env=env,
            cwd=home,
            preexec_fn=preexec,
            close_fds=True,
        )
        os.close(slave)

        startup_bytes = 0
        deadline = time.time() + startup_timeout
        saw_frame = False
        while time.time() < deadline:
            before = proc.poll()
            chunk, raw = drain(master, 0.25, proc, collect=True)
            startup_bytes += chunk
            if SYNC_BEGIN in raw:
                saw_frame = True
                break
            if startup_bytes >= 5000:
                break
            if before is not None:
                break
        if proc.poll() is not None:
            raise RuntimeError(f"TUI exited before first frame (exit={proc.returncode})")
        if startup_bytes == 0:
            raise RuntimeError("TUI produced no PTY output before the startup timeout")
        if not saw_frame:
            # Some terminals/configs take a moment past the first output.
            drain(master, 0.2, proc)
        os.write(master, FOCUS_IN)
        drain(master, warmup, proc)

        focused = measure_window(proc, master, duration, sample_interval)
        result: dict = {
            "tool": "tools/ui-perf/ui_perf.py",
            "label": label,
            "binary": os.path.abspath(binary_cmd[0]) if os.path.isfile(binary_cmd[0]) else binary_cmd[0],
            "binary_sha256": sha256_file(binary_cmd[0]),
            "binary_version": get_version(binary_cmd, env, home),
            "scenario": "welcome-focused-idle",
            "environment": {
                "cols": cols,
                "rows": rows,
                "kitty": kitty,
                "reduced_motion": reduced_motion,
                "effects": effects,
                "scene": scene or "bosun-night-watch",
                "cpus": cpus,
                "notes": "PTY only; terminal emulator CPU is outside this process measurement",
            },
            "focused": focused,
        }

        if unfocused_seconds > 0:
            os.write(master, FOCUS_OUT)
            drain(master, 0.5, proc)
            result["unfocused"] = measure_window(proc, master, unfocused_seconds, sample_interval)

        return result
    finally:
        if proc is not None and proc.poll() is None:
            try:
                os.killpg(proc.pid, signal.SIGTERM)
            except OSError:
                proc.send_signal(signal.SIGTERM)
            try:
                proc.wait(timeout=3)
            except subprocess.TimeoutExpired:
                try:
                    os.killpg(proc.pid, signal.SIGKILL)
                except OSError:
                    proc.kill()
        if master is not None:
            try:
                os.close(master)
            except OSError:
                pass
        if not keep:
            shutil.rmtree(work_root, ignore_errors=True)


def print_table(result: dict) -> None:
    focused = result["focused"]
    env = result["environment"]
    print(
        f"ui-perf label={result['label']} sha256={result['binary_sha256'][:12]} "
        f"version={result['binary_version']!r} cols={env['cols']} rows={env['rows']} "
        f"kitty={env['kitty']} reduced={env['reduced_motion']} effects={env['effects']} "
        f"scene={env['scene']}"
    )
    print(
        f"focused: cpu={focused['cpu_pct']}% (user={focused['user_pct']}% sys={focused['sys_pct']}%) "
        f"rss={focused['rss_mb']}MB peak={focused['peak_rss_mb']}MB threads={focused['threads']} "
        f"pty={focused['pty_bytes_per_s']:.0f}B/s frames={focused['frames_per_s']}/s "
        f"kitty_apc={focused['kitty_apc_per_s']}/s kitty_deletes={focused['kitty_deletes_per_s']}/s"
    )
    if "unfocused" in result:
        u = result["unfocused"]
        print(
            f"unfocused: cpu={u['cpu_pct']}% rss={u['rss_mb']}MB pty={u['pty_bytes_per_s']:.0f}B/s "
            f"frames={u['frames_per_s']}/s"
        )


FAKE_TUI = r"""
import os, sys, time
if "--version" in sys.argv:
    print("fake-ui-perf 1.0")
    raise SystemExit(0)
sync = b"\x1b[?2026h\x1b_Gf=100,a=T,m=1;iVBORw0KGgo=\x1b\\\x1b_Ga=d,d=I,i=7\x1b\\\x1b[?2026l"
start = time.monotonic()
junk = []
while time.monotonic() - start < 10.0:
    try:
        os.write(1, sync)
    except OSError:
        break
    if time.monotonic() - start < 0.3:
        junk.append(bytearray(8192))
        if len(junk) > 64:
            junk.pop(0)
    time.sleep(0.02)
"""


def self_test() -> int:
    fake_cmd = [sys.executable, "-c", FAKE_TUI]
    result = run_measurement(
        fake_cmd,
        label="self-test",
        duration=0.5,
        warmup=0.1,
        startup_timeout=3.0,
        sample_interval=0.1,
        cols=80,
        rows=24,
        kitty=True,
        reduced_motion=False,
        effects="full",
        scene=None,
        config_override=None,
        unfocused_seconds=0.3,
        cpus=0,
        keep_home=False,
    )
    f = result["focused"]
    assert f["frames_per_s"] > 0, "no sync frames counted"
    assert f["kitty_apc_per_s"] > 0, "no Kitty APC counted"
    assert f["kitty_deletes_per_s"] > 0, "no Kitty delete counted"
    assert f["pty_bytes_per_s"] > 0, "no PTY bytes counted"
    assert f["rss_mb"] >= 0, "rss missing"
    assert result["unfocused"]["seconds"] > 0, "unfocused window missing"
    print("ui-perf self-test: PASS")
    return 0


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(
        prog="ui_perf.py",
        description="Measure Harbor TUI CPU/RSS/PTY/Kitty metrics in a PTY (report-only).",
    )
    parser.add_argument("--binary", help="Harbor.App.Cli binary or CI artifact")
    parser.add_argument("--label", default="run", help="row label (default: run)")
    parser.add_argument("--duration", type=float, default=10.0, help="focused sample seconds")
    parser.add_argument("--warmup", type=float, default=2.0, help="warmup seconds after focus")
    parser.add_argument("--startup-timeout", type=float, default=8.0)
    parser.add_argument("--sample-interval", type=float, default=1.0)
    parser.add_argument("--cols", type=int, default=160)
    parser.add_argument("--rows", type=int, default=48)
    parser.add_argument("--no-kitty", action="store_true", help="disable Kitty graphics")
    parser.add_argument("--reduced-motion", action="store_true")
    parser.add_argument("--effects", choices=("full", "light", "off"), default="full")
    parser.add_argument("--scene", default=None, help="welcome scene id (default: bosun-night-watch)")
    parser.add_argument("--config", help="optional JSON config override (apiKeys are stripped)")
    parser.add_argument("--unfocused-seconds", type=float, default=0.0)
    parser.add_argument("--cpus", type=int, default=0, help="pin the child to the first N CPUs (0 = all)")
    parser.add_argument("--home-root", help="keep the generated home under this directory")
    parser.add_argument("--json", dest="json_out", help="write JSON result to this path")
    parser.add_argument("--format", choices=("json", "table"), default="json")
    parser.add_argument("--self-test", action="store_true")
    args = parser.parse_args(argv)

    if args.self_test:
        return self_test()
    if not args.binary:
        parser.error("--binary is required")
    binary = os.path.abspath(args.binary)
    if not os.path.isfile(binary):
        parser.error(f"binary not found: {args.binary}")
    if not os.access(binary, os.X_OK):
        parser.error(f"binary is not executable: {args.binary}")
    config_override = None
    if args.config:
        with open(args.config, encoding="utf-8") as f:
            config_override = json.load(f)
    if args.home_root:
        os.makedirs(args.home_root, exist_ok=True)
    result = run_measurement(
        [binary],
        label=args.label,
        duration=args.duration,
        warmup=args.warmup,
        startup_timeout=args.startup_timeout,
        sample_interval=args.sample_interval,
        cols=args.cols,
        rows=args.rows,
        kitty=not args.no_kitty,
        reduced_motion=args.reduced_motion,
        effects=args.effects,
        scene=args.scene,
        config_override=config_override,
        unfocused_seconds=args.unfocused_seconds,
        cpus=args.cpus,
        keep_home=bool(args.home_root),
        home_root=args.home_root,
    )
    payload = json.dumps(result, indent=2)
    if args.json_out:
        with open(args.json_out, "w", encoding="utf-8") as f:
            f.write(payload + "\n")
    if args.format == "table":
        print_table(result)
    else:
        print(payload)
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
