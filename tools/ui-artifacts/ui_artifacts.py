#!/usr/bin/env python3
"""Scripted real-terminal UI artifact capture for Harbor's CellForge TUI.

Runs a built Harbor.App.Cli (executable or .dll via `dotnet exec`) inside a
real Ghostty window under Xvfb, with tmux between Ghostty and the app so the
same run can be screenshotted with ImageMagick AND read as text for scripted
interaction assertions. Every scenario gets an isolated HOME, workspace, mock
provider, and terminal session.

Output in --out:
  shots/*.png            screenshots captured from the Ghostty window
  logs/*                 screen snapshots, ghostty logs, copied harbor logs, mock log
  index.html             self-contained gallery (relative PNG links)
  results.json           machine-readable verdict, scenarios, assertions, shots
  comment.md             sticky PR comment body with the notification contract
  summary.md             GitHub job summary body (same facts, no hidden marker)

Usage (inside Xvfb):
  python3 tools/ui-artifacts/ui_artifacts.py --cli PATH --out DIR
Or through the wrapper that starts xvfb-run:
  tools/ui-artifacts/capture.sh --cli PATH --out DIR

The script has no Harbor or .NET build dependency. It needs python3, tmux,
ghostty, xdotool, ImageMagick `import`, and an X display (capture.sh creates
one with xvfb-run).
"""
from __future__ import annotations

import argparse
import dataclasses
import datetime as _dt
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
from pathlib import Path
from typing import Callable

REPO_ROOT = Path(__file__).resolve().parents[2]
MOCK_PROVIDER = Path(__file__).resolve().with_name("mock_provider.py")
SCENARIO_DIR = Path(__file__).resolve().with_name("scenarios")
MOCK_REPLY = "Harbor UI artifact ready."
SCHEMA_VERSION = 1
RETENTION_DAYS = 14
DIRECT_KITTY_LINGER_MS = 8000
LIMITATIONS = (
    "Visual taste is advisory; the job fails only when capture or a scripted assertion fails.",
    "Ghostty runs under Xvfb with tmux between the terminal and the app so skeleton assertions can read the visible grid.",
    "Kitty scenarios run ui-debug --present directly in Ghostty without tmux (tmux blocks Kitty graphics passthrough) and assert the raw Kitty APC stream before compositing the real Ghostty window screenshot.",
    "The provider is a loopback-only mock started by this script; no external API key or network call is used.",
    "Fork pull requests get the artifact and job summary, but the sticky PR comment is skipped because the token is read-only.",
)


def _now_iso() -> str:
    return _dt.datetime.now(_dt.timezone.utc).replace(microsecond=0).isoformat().replace("+00:00", "Z")


def _slug(text: str) -> str:
    return re.sub(r"[^a-z0-9]+", "-", text.lower()).strip("-") or "shot"


def _run(
    cmd: list[str],
    *,
    timeout: float = 20.0,
    check: bool = False,
    env: dict[str, str] | None = None,
) -> subprocess.CompletedProcess[str]:
    try:
        result = subprocess.run(
            cmd,
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=timeout,
            env=env,
        )
    except subprocess.TimeoutExpired as ex:
        if check:
            raise RuntimeError(f"timeout after {timeout:.1f}s: {' '.join(cmd[:4])}") from ex
        return subprocess.CompletedProcess(cmd, 124, ex.stdout or "", f"timeout after {timeout:.1f}s")
    except OSError as ex:
        if check:
            raise RuntimeError(f"cannot start {cmd[0]}: {ex}") from ex
        return subprocess.CompletedProcess(cmd, 127, "", str(ex))
    if check and result.returncode != 0:
        detail = (result.stderr or result.stdout or "").strip()
        if len(detail) > 800:
            detail = detail[-800:]
        raise RuntimeError(f"command failed ({result.returncode}): {' '.join(cmd[:4])}: {detail}")
    return result


def _tail(path: Path, limit: int = 1200) -> str:
    try:
        text = path.read_text(encoding="utf-8", errors="replace")
    except OSError:
        return ""
    return text[-limit:].strip()


def _write_text(path: Path, text: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8")


@dataclasses.dataclass
class AssertionRecord:
    label: str
    status: str
    detail: str = ""


@dataclasses.dataclass
class ShotRecord:
    file: str
    caption: str
    screen_text: str


@dataclasses.dataclass
class ScenarioResult:
    id: str
    title: str
    description: str
    status: str = "pending"
    duration_seconds: float = 0.0
    error: str = ""
    assertions: list[AssertionRecord] = dataclasses.field(default_factory=list)
    shots: list[ShotRecord] = dataclasses.field(default_factory=list)


class ScenarioFailure(RuntimeError):
    pass


class Context:
    def __init__(
        self,
        *,
        out_dir: Path,
        cli: str,
        artifact_name: str,
        run_url: str,
        pr_number: str,
        head_sha: str,
        repo: str,
    ) -> None:
        self.out = out_dir.resolve()
        self.shots_dir = self.out / "shots"
        self.logs_dir = self.out / "logs"
        self.shots_dir.mkdir(parents=True, exist_ok=True)
        self.logs_dir.mkdir(parents=True, exist_ok=True)
        self.cli = str(Path(cli).resolve()) if os.path.isabs(cli) else str(Path(cli).resolve())
        self.artifact_name = artifact_name
        self.run_url = run_url
        self.pr_number = pr_number
        self.head_sha = head_sha
        self.repo = repo
        self.work = Path(tempfile.mkdtemp(prefix="hui-"))
        self.work.chmod(0o755)
        self.shot_seq = 0
        self.mock_proc: subprocess.Popen[bytes] | None = None
        self.mock_port = 0
        self.mock_log = self.logs_dir / "mock-provider.jsonl"
        self.tmux = shutil.which("tmux") or "tmux"
        self.tmux_conf = self.work / "tmux.conf"
        _write_text(
            self.tmux_conf,
            "\n".join(
                [
                    "set -g remain-on-exit on",
                    'set -g default-terminal "tmux-256color"',
                    'set -ga terminal-overrides ",*:Tc"',
                    "set -g status off",
                    "set -g escape-time 10",
                    # Ctrl+B is the app's sidebar shortcut, not a tmux prefix.
                    "set -g prefix None",
                    "unbind-key -a",
                ]
            )
            + "\n",
        )
        self._scenario_index = 0

    def next_shot_path(self, slug: str) -> tuple[str, Path]:
        self.shot_seq += 1
        name = f"{self.shot_seq:02d}-{_slug(slug)}.png"
        return f"shots/{name}", self.shots_dir / name

    def next_scenario_index(self) -> int:
        self._scenario_index += 1
        return self._scenario_index

    def preflight_cli(self) -> None:
        cli = Path(self.cli)
        if not cli.is_file():
            raise RuntimeError(f"CLI path does not exist: {cli}")
        if str(cli).endswith(".dll"):
            dotnet = shutil.which("dotnet")
            if not dotnet:
                raise RuntimeError("CLI is a .dll but dotnet is not on PATH")
            cmd = [dotnet, "exec", str(cli), "--version"]
        else:
            cmd = [str(cli), "--version"]
        home = self.work / "preflight-home"
        for path in (
            home / ".harbor" / "providers",
            home / ".harbor" / "logs",
            home / ".config",
            home / ".cache",
            home / ".local" / "share",
            self.work / "preflight-tmp",
        ):
            path.mkdir(parents=True, exist_ok=True)
        env = {
            "PATH": os.environ.get("PATH", "/usr/local/bin:/usr/bin:/bin"),
            "HOME": str(home),
            "XDG_CONFIG_HOME": str(home / ".config"),
            "XDG_CACHE_HOME": str(home / ".cache"),
            "XDG_DATA_HOME": str(home / ".local" / "share"),
            "TMPDIR": str(self.work / "preflight-tmp"),
            "TERM": "xterm-256color",
            "HARBOR_TUI": "cellforge",
            "HARBOR_SKIP_ONBOARDING": "1",
            "HARBOR_LOGLEVEL": "Warning",
            "DOTNET_NOLOGO": "1",
            "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
            "DOTNET_SKIP_FIRST_TIME_EXPERIENCE": "1",
            "DOTNET_CLI_HOME": str(home / ".dotnet"),
            "LC_ALL": "C.UTF-8",
            "LANG": "C.UTF-8",
        }
        if os.environ.get("DOTNET_ROOT"):
            env["DOTNET_ROOT"] = os.environ["DOTNET_ROOT"]
        result = _run(cmd, timeout=30, env=env)
        log = (
            f"cmd={shlex.join(cmd)}\n"
            f"returncode={result.returncode}\n"
            f"stdout:\n{result.stdout}\n"
            f"stderr:\n{result.stderr}\n"
        )
        _write_text(self.logs_dir / "preflight.log", log)
        if result.returncode != 0:
            detail = (result.stderr or result.stdout or "").strip()
            if len(detail) > 800:
                detail = detail[-800:]
            raise RuntimeError(f"CLI preflight failed (exit {result.returncode}): {detail}")

    def start_mock(self) -> None:
        port_file = self.work / "mock.port"
        self.mock_proc = subprocess.Popen(
            [
                sys.executable,
                str(MOCK_PROVIDER),
                "--port",
                "0",
                "--port-file",
                str(port_file),
                "--log",
                str(self.mock_log),
            ],
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
        )
        deadline = time.time() + 10
        while time.time() < deadline:
            if port_file.is_file():
                raw = port_file.read_text(encoding="utf-8").strip()
                if raw.isdigit():
                    self.mock_port = int(raw)
                    return
            if self.mock_proc.poll() is not None:
                raise RuntimeError("mock provider exited before publishing its port")
            time.sleep(0.05)
        raise RuntimeError("mock provider did not publish a port within 10s")

    def stop_mock(self) -> None:
        if self.mock_proc is None:
            return
        self.mock_proc.terminate()
        try:
            self.mock_proc.wait(timeout=3)
        except subprocess.TimeoutExpired:
            self.mock_proc.kill()
            self.mock_proc.wait(timeout=3)
        self.mock_proc = None

    def cleanup(self, keep_work: bool) -> None:
        self.stop_mock()
        if not keep_work:
            shutil.rmtree(self.work, ignore_errors=True)


class AppSession:
    def __init__(self, ctx: Context, spec: "ScenarioSpec", index: int) -> None:
        self.ctx = ctx
        self.spec = spec
        self.index = index
        base = ctx.work / f"s{index:02d}"
        self.base = base
        self.home = base / "home"
        self.ws = base / "ws"
        self.tmp = base / "tmp"
        self.sock = ctx.work / f"s{index:02d}.sock"
        self.run_script = base / "run-harbor.sh"
        self.tmux = ctx.tmux
        self.ghostty_proc: subprocess.Popen[bytes] | None = None
        self.ghostty_log = ctx.logs_dir / f"{spec.id}-ghostty.log"
        self.ghostty_fh = None
        self.wid: str = ""
        self.pane_pid: int = 0
        self.assertions: list[AssertionRecord] = []
        self.shots: list[ShotRecord] = []
        self.screen_log = ctx.logs_dir / f"{spec.id}-screens.txt"
        self.extra_logs: list[Path] = []

    # ── setup ───────────────────────────────────────────────────────────────
    def _write_config(self) -> None:
        for path in (
            self.home / ".harbor" / "providers",
            self.home / ".harbor" / "sessions",
            self.home / ".harbor" / "logs",
            self.home / ".config",
            self.home / ".cache",
            self.home / ".local" / "share",
            self.ws,
            self.tmp,
        ):
            path.mkdir(parents=True, exist_ok=True)
        provider = {
            "id": "mock",
            "displayName": "Mock LLM (UI artifacts)",
            "description": "Offline loopback mock used by the UI artifact capture job.",
            "baseUrl": f"http://127.0.0.1:{self.ctx.mock_port}",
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
        _write_text(self.home / ".harbor" / "providers" / "mock.json", json.dumps(provider, indent=2) + "\n")
        settings: dict[str, object] = {
            "theme": "harbor-dark",
            "tokenDisplayMode": "compact",
            "showSidebar": True,
            "sidebarMode": "always",
            "sidebarSide": "left",
            "sidebarWidth": 28,
            "contextSidebarWidth": 36,
            "contextSidebarCollapsed": False,
            "sessionsStyle": "list",
            "panelsPlacement": "dock",
            "mascot": "off",
            "hints": True,
            "quips": "off",
            "quipLocale": "auto",
            "mascotPack": "builtin",
            "mascotCandidate": "portopus",
            "welcomeBackdrop": "off",
            "welcomeScene": "beacon-heart",
            "welcomeEffects": "off",
            "welcomeTransition": "defocus",
            "resumeByCwd": False,
            "vimMode": False,
            "autoReloadPlugins": True,
            "pluginsEnabled": True,
            "skillFreshnessPill": True,
            "showDiagnostics": True,
            "showTrace": True,
            "lastSettingsCategory": "general",
        }
        settings.update(self.spec.settings)
        if settings.get("sidebarMode") == "hidden":
            settings["showSidebar"] = False
        permissions = [
            {"Permission": name, "Pattern": "*", "Action": 0}
            for name in (
                "bash",
                "write",
                "edit",
                "read",
                "glob",
                "grep",
                "patch",
                "tree",
                "lsp",
                "spill_read",
                "skill",
                "task",
                "webfetch",
                "ripgrep",
                "notebook",
                "ls",
            )
        ]
        config = {
            "provider": "mock",
            "model": "mock/test-model",
            "agent": "code",
            "tui": "cellforge",
            "storage": "jsonl",
            "onboarded": True,
            "onboardingCompleted": True,
            "defaultProvider": "mock",
            "defaultModel": "mock/test-model",
            "storageBackend": "jsonl",
            "ui": None,
            "settings": settings,
            "apiKeys": {"mock": "sk-ui-artifacts-offline"},
            "providers": {},
            "enabledPlugins": [],
            "disabledTools": [],
            "maxSteps": 50,
            "costLimit": 5,
            "permissions": {"code": permissions},
        }
        _write_text(self.home / ".harbor" / "config.json", json.dumps(config, indent=2) + "\n")
        # Small deterministic git workspace is not required for the captured
        # surface; skip a git repo so no host git config is read.

    def _child_env(self) -> dict[str, str]:
        env = {
            "PATH": os.environ.get("PATH", "/usr/local/bin:/usr/bin:/bin"),
            "HOME": str(self.home),
            "USER": os.environ.get("USER", "runner"),
            "LOGNAME": os.environ.get("LOGNAME", os.environ.get("USER", "runner")),
            "XDG_CONFIG_HOME": str(self.home / ".config"),
            "XDG_CACHE_HOME": str(self.home / ".cache"),
            "XDG_DATA_HOME": str(self.home / ".local" / "share"),
            "TMPDIR": str(self.tmp),
            "TERM": "tmux-256color",
            "HARBOR_TUI": "cellforge",
            "HARBOR_SKIP_ONBOARDING": "1",
            "HARBOR_MODEL": "mock/test-model",
            "HARBOR_LOGLEVEL": "Warning",
            "MOCK_API_KEY": "sk-ui-artifacts-offline",
            "COLORTERM": "truecolor",
            "LC_ALL": "C.UTF-8",
            "LANG": "C.UTF-8",
            "DOTNET_NOLOGO": "1",
            "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
            "DOTNET_SKIP_FIRST_TIME_EXPERIENCE": "1",
            "DOTNET_CLI_HOME": str(self.home / ".dotnet"),
        }
        if os.environ.get("DOTNET_ROOT"):
            env["DOTNET_ROOT"] = os.environ["DOTNET_ROOT"]
        return env

    def _child_command(self) -> list[str]:
        dotnet = shutil.which("dotnet")
        cli = Path(self.ctx.cli)
        if not cli.is_file():
            raise RuntimeError(f"CLI path does not exist: {cli}")
        if str(cli).endswith(".dll"):
            if not dotnet:
                raise RuntimeError("CLI is a .dll but dotnet is not on PATH")
            return [dotnet, "exec", str(cli)]
        return [str(cli)]

    def _write_run_script(self) -> None:
        command = self._child_command()
        env_pairs = list(self._child_env().items())
        lines = ["#!/bin/sh", f"cd {shlex.quote(str(self.ws))} || exit 1", "exec env -i \\"]
        for key, value in env_pairs:
            lines.append(f"  {key}={shlex.quote(value)} \\")
        lines.append("  " + " ".join(shlex.quote(part) for part in command))
        _write_text(self.run_script, "\n".join(lines) + "\n")
        self.run_script.chmod(0o755)

    def prepare(self) -> None:
        self._write_config()
        self._write_run_script()

    # ── lifecycle ───────────────────────────────────────────────────────────
    def start(self) -> None:
        if not os.environ.get("DISPLAY"):
            raise RuntimeError("DISPLAY is not set; run through tools/ui-artifacts/capture.sh")
        self.prepare()
        cmd = [
            self.tmux,
            "-S",
            str(self.sock),
            "-f",
            str(self.ctx.tmux_conf),
            "new-session",
            "-d",
            "-s",
            "harbor",
            "-x",
            str(self.spec.cols),
            "-y",
            str(self.spec.rows),
            "-c",
            str(self.ws),
            shlex.quote(str(self.run_script)),
        ]
        _run(cmd, timeout=15, check=True)
        _run([self.tmux, "-S", str(self.sock), "set-option", "-t", "harbor", "window-size", "manual"], timeout=5)
        _run(
            [
                self.tmux,
                "-S",
                str(self.sock),
                "resize-window",
                "-t",
                "harbor",
                "-x",
                str(self.spec.cols),
                "-y",
                str(self.spec.rows),
            ],
            timeout=5,
        )
        pid = _run(
            [self.tmux, "-S", str(self.sock), "display-message", "-p", "-t", "harbor", "#{pane_pid}"], timeout=5
        )
        if pid.returncode == 0 and pid.stdout.strip().isdigit():
            self.pane_pid = int(pid.stdout.strip())
        self._wait_initial_screen()
        self._launch_ghostty()

    def _wait_initial_screen(self) -> None:
        deadline = time.time() + 30
        last = ""
        while time.time() < deadline:
            if not self.is_alive():
                logs = self._read_harbor_logs()
                raise ScenarioFailure(f"app exited during startup; screen:\n{last[-600:]}\nlogs:\n{logs}")
            last = self.capture_pane()
            if any(token in last for token in ("Ask anything", "Harbor", "INPUT", "mock/test-model")):
                return
            time.sleep(0.25)
        raise ScenarioFailure(f"app did not paint its first screen within 30s; screen:\n{last[-1200:]}")

    def _launch_ghostty(self) -> None:
        ghostty = shutil.which("ghostty")
        if not ghostty:
            raise RuntimeError("ghostty not found on PATH")
        self.ghostty_fh = self.ghostty_log.open("wb")
        cmd = [
            ghostty,
            "--gtk-single-instance=false",
            "--window-decoration=false",
            f"--window-width={self.spec.cols}",
            f"--window-height={self.spec.rows}",
            "--font-size=11",
            "-e",
            self.tmux,
            "-S",
            str(self.sock),
            "attach-session",
            "-t",
            "harbor",
        ]
        ghostty_config = self.base / "ghostty-config"
        ghostty_config.mkdir(parents=True, exist_ok=True)
        ghostty_env = os.environ.copy()
        ghostty_env["HOME"] = str(self.home)
        ghostty_env["XDG_CONFIG_HOME"] = str(ghostty_config)
        self.ghostty_proc = subprocess.Popen(
            cmd,
            stdout=self.ghostty_fh,
            stderr=subprocess.STDOUT,
            env=ghostty_env,
        )
        deadline = time.time() + 25
        self.wid = ""
        while time.time() < deadline:
            if self.ghostty_proc.poll() is not None:
                raise ScenarioFailure(
                    f"ghostty exited with code {self.ghostty_proc.returncode}; log:\n{_tail(self.ghostty_log)}"
                )
            found = _run(["xdotool", "search", "--onlyvisible", "--class", "ghostty"], timeout=5)
            ids = [line.strip() for line in found.stdout.splitlines() if line.strip().isdigit()]
            if ids:
                self.wid = ids[-1]
                break
            time.sleep(0.2)
        if not self.wid:
            raise ScenarioFailure(f"ghostty window did not appear within 25s; log:\n{_tail(self.ghostty_log)}")
        # Wait for the tmux client to attach before sending keys; the first
        # Ghostty start on a cold runner can map its window slightly before the
        # terminal input path is ready.
        attach_deadline = time.time() + 10
        while time.time() < attach_deadline:
            clients = _run(
                [self.tmux, "-S", str(self.sock), "list-clients", "-F", "#{client_name}"],
                timeout=5,
            )
            if clients.returncode == 0 and clients.stdout.strip():
                break
            time.sleep(0.2)
        _run(["xdotool", "windowfocus", self.wid], timeout=5)
        _run(["xdotool", "windowmove", self.wid, "0", "0"], timeout=5)
        time.sleep(0.8)
        _run(["xdotool", "windowfocus", self.wid], timeout=5)

    def stop(self) -> None:
        try:
            self._copy_harbor_logs()
        except Exception:
            pass
        if self.ghostty_proc is not None:
            try:
                self.ghostty_proc.terminate()
                self.ghostty_proc.wait(timeout=2)
            except Exception:
                try:
                    self.ghostty_proc.kill()
                    self.ghostty_proc.wait(timeout=2)
                except Exception:
                    pass
            self.ghostty_proc = None
        if self.ghostty_fh is not None:
            try:
                self.ghostty_fh.close()
            except Exception:
                pass
            self.ghostty_fh = None
        _run([self.tmux, "-S", str(self.sock), "kill-server"], timeout=5)
        if self.pane_pid > 0:
            for sig in (signal.SIGTERM, signal.SIGKILL):
                try:
                    os.kill(self.pane_pid, 0)
                except OSError:
                    break
                try:
                    os.kill(self.pane_pid, sig)
                except OSError:
                    break
                time.sleep(0.2)
        try:
            if self.sock.exists():
                self.sock.unlink()
        except OSError:
            pass
        time.sleep(0.2)

    # ── terminal inspection / input ─────────────────────────────────────────
    def capture_pane(self) -> str:
        result = _run(
            [self.tmux, "-S", str(self.sock), "capture-pane", "-p", "-J", "-t", "harbor"],
            timeout=5,
        )
        if result.returncode != 0:
            return ""
        return result.stdout

    def is_alive(self) -> bool:
        result = _run(
            [self.tmux, "-S", str(self.sock), "display-message", "-p", "-t", "harbor", "#{pane_dead}"],
            timeout=5,
        )
        if result.returncode != 0:
            return False
        return result.stdout.strip() != "1"

    def _record_screen(self, note: str, text: str) -> None:
        try:
            with self.screen_log.open("a", encoding="utf-8") as fh:
                fh.write(f"===== {note} =====\n{text}\n")
        except OSError:
            pass

    def _snapshot_logs(self, note: str) -> None:
        self._record_screen(note, self.capture_pane())

    def _check_alive_or_fail(self, label: str, last: str) -> None:
        if not self.is_alive():
            detail = "app exited"
            self.assertions.append(AssertionRecord(label, "failed", detail))
            logs = self._read_harbor_logs()
            raise ScenarioFailure(
                f"{label}: {detail}; last screen:\n{last[-1000:]}\nharbor logs:\n{logs}"
            )

    def _wait(
        self,
        label: str,
        predicate: Callable[[str], bool],
        description: str,
        timeout: float,
    ) -> str:
        deadline = time.time() + timeout
        last = ""
        while time.time() < deadline:
            last = self.capture_pane()
            if predicate(last):
                self.assertions.append(AssertionRecord(label, "passed", description))
                return last
            if not self.is_alive():
                break
            time.sleep(0.15)
        last = self.capture_pane() or last
        detail = f"timed out after {timeout:.0f}s waiting for {description}"
        if not self.is_alive():
            detail = f"app exited while waiting for {description}"
        self.assertions.append(AssertionRecord(label, "failed", detail))
        self._snapshot_logs(f"FAILED {label}")
        raise ScenarioFailure(f"{label}: {detail}; screen:\n{last[-1400:]}")

    def expect_text(self, label: str, *needles: str, timeout: float = 12.0) -> str:
        def predicate(screen: str) -> bool:
            return all(needle in screen for needle in needles)

        def describe_missing(screen: str) -> str:
            missing = [needle for needle in needles if needle not in screen]
            return f"missing visible text: {missing!r}"

        deadline = time.time() + timeout
        last = ""
        while time.time() < deadline:
            last = self.capture_pane()
            if predicate(last):
                self.assertions.append(AssertionRecord(label, "passed", f"visible: {list(needles)!r}"))
                return last
            if not self.is_alive():
                break
            time.sleep(0.15)
        last = self.capture_pane() or last
        self._check_alive_or_fail(label, last)
        detail = f"timed out after {timeout:.0f}s; {describe_missing(last)}"
        self.assertions.append(AssertionRecord(label, "failed", detail))
        self._snapshot_logs(f"FAILED {label}")
        raise ScenarioFailure(f"{label}: {detail}; screen:\n{last[-1400:]}")

    def expect_not_text(self, label: str, *needles: str, timeout: float = 10.0) -> str:
        deadline = time.time() + timeout
        last = ""
        while time.time() < deadline:
            last = self.capture_pane()
            if all(needle not in last for needle in needles):
                self.assertions.append(AssertionRecord(label, "passed", f"absent: {list(needles)!r}"))
                return last
            if not self.is_alive():
                break
            time.sleep(0.15)
        last = self.capture_pane() or last
        self._check_alive_or_fail(label, last)
        still = [needle for needle in needles if needle in last]
        detail = f"timed out after {timeout:.0f}s; still visible: {still!r}"
        self.assertions.append(AssertionRecord(label, "failed", detail))
        self._snapshot_logs(f"FAILED {label}")
        raise ScenarioFailure(f"{label}: {detail}; screen:\n{last[-1400:]}")

    def expect_count(self, label: str, token: str, expected: int, timeout: float = 8.0) -> str:
        deadline = time.time() + timeout
        last = ""
        while time.time() < deadline:
            last = self.capture_pane()
            if last.count(token) == expected:
                self.assertions.append(AssertionRecord(label, "passed", f"{token!r} appears {expected}x"))
                return last
            if not self.is_alive():
                break
            time.sleep(0.15)
        last = self.capture_pane() or last
        self._check_alive_or_fail(label, last)
        detail = f"timed out after {timeout:.0f}s; {token!r} appeared {last.count(token)}x, expected {expected}"
        self.assertions.append(AssertionRecord(label, "failed", detail))
        self._snapshot_logs(f"FAILED {label}")
        raise ScenarioFailure(f"{label}: {detail}; screen:\n{last[-1400:]}")

    def expect_alive(self, label: str) -> None:
        last = self.capture_pane()
        if self.is_alive():
            self.assertions.append(AssertionRecord(label, "passed", "app process is alive"))
            return
        detail = "app process exited"
        self.assertions.append(AssertionRecord(label, "failed", detail))
        self._snapshot_logs(f"FAILED {label}")
        raise ScenarioFailure(f"{label}: {detail}; screen:\n{last[-1000:]}")

    def sleep(self, seconds: float) -> None:
        time.sleep(seconds)

    def _focus(self) -> None:
        if not self.wid:
            return
        _run(["xdotool", "windowfocus", self.wid], timeout=5)

    def key(self, *keys: str) -> None:
        self._focus()
        for key in keys:
            _run(["xdotool", "key", "--clearmodifiers", "--delay", "40", key], timeout=10)
            time.sleep(0.18)

    def type_text(self, text: str) -> None:
        self._focus()
        _run(["xdotool", "type", "--delay", "15", "--", text], timeout=20)
        time.sleep(0.18)

    def clear_composer(self, length: int) -> None:
        self._focus()
        for _ in range(length):
            _run(["xdotool", "key", "--clearmodifiers", "BackSpace"], timeout=5)
            time.sleep(0.04)
        time.sleep(0.15)

    def _wait_text_quiet(self, needle: str, timeout: float) -> bool:
        deadline = time.time() + timeout
        while time.time() < deadline:
            if needle in self.capture_pane():
                return True
            if not self.is_alive():
                return False
            time.sleep(0.15)
        return False

    def dismiss_welcome(self) -> None:
        self.expect_text("welcome splash paints composer", "Ask anything")
        typed = False
        for _ in range(3):
            self.type_text("hello harbor")
            if self._wait_text_quiet("hello harbor", timeout=3.0):
                typed = True
                break
            self._focus()
            time.sleep(0.4)
        self.expect_text("composer shows the typed prompt", "hello harbor", timeout=2.0)
        if not typed:
            raise ScenarioFailure("could not type into the welcome composer")
        self.key("Return")
        self.expect_text(
            "offline mock provider answers the first turn",
            MOCK_REPLY,
            timeout=20,
        )
        self.sleep(0.35)

    def capture(self, slug: str, caption: str, *, settle: float = 0.45) -> None:
        if not self.wid:
            raise ScenarioFailure("no Ghostty window id for screenshot")
        if settle > 0:
            time.sleep(settle)
        rel, path = self.ctx.next_shot_path(slug)
        result = _run(["import", "-window", self.wid, str(path)], timeout=15)
        ok = result.returncode == 0 and path.is_file() and path.stat().st_size > 512
        if not ok:
            time.sleep(0.3)
            result = _run(["import", "-window", self.wid, str(path)], timeout=15)
            ok = result.returncode == 0 and path.is_file() and path.stat().st_size > 512
        if not ok:
            _run(["import", "-window", "root", str(path)], timeout=15)
            ok = path.is_file() and path.stat().st_size > 512
        if not ok:
            raise ScenarioFailure(f"screenshot failed for {slug}: {result.stderr.strip()[:300]}")
        head = path.read_bytes()[:8]
        if head != b"\x89PNG\r\n\x1a\n":
            raise ScenarioFailure(f"screenshot is not a PNG: {path}")
        screen = self.capture_pane()
        self._record_screen(f"shot {rel} — {caption}", screen)
        self.assertions.append(
            AssertionRecord(f"screenshot {path.name}", "passed", f"{path.stat().st_size} bytes")
        )
        self.shots.append(ShotRecord(rel, caption, screen[-5000:]))

    # ── logs ────────────────────────────────────────────────────────────────
    def _harbor_log_files(self) -> list[Path]:
        root = self.home / ".harbor" / "logs"
        if not root.is_dir():
            return []
        return sorted(root.glob("*"), key=lambda p: p.stat().st_mtime if p.exists() else 0)

    def _copy_harbor_logs(self) -> None:
        files = self._harbor_log_files()
        if not files:
            return
        latest = files[-1]
        dest = self.ctx.logs_dir / f"{self.spec.id}-harbor.log"
        try:
            shutil.copy2(latest, dest)
        except OSError:
            pass

    def _read_harbor_logs(self) -> str:
        files = self._harbor_log_files()
        if not files:
            return "(no harbor log file)"
        try:
            return _tail(files[-1], 1200)
        except OSError:
            return "(unreadable harbor log)"


class DirectKittySession(AppSession):
    """Runs a ui-debug --present scenario directly in Ghostty (no tmux)."""

    def __init__(self, ctx: Context, spec: "ScenarioSpec", index: int) -> None:
        super().__init__(ctx, spec, index)
        self.present_script = self.base / "present-harbor.sh"
        self.typescript_log = self.base / "typescript.log"
        self.exit_code = self.base / "exit-code.txt"

    def prepare(self) -> None:
        self._write_config()
        scenario_source = SCENARIO_DIR / self.spec.scenario_file
        if not scenario_source.is_file():
            raise RuntimeError(f"Kitty scenario file does not exist: {scenario_source}")
        scenario_copy = self.base / "scenario.json"
        scenario_copy.write_bytes(scenario_source.read_bytes())
        command = self._child_command() + [
            "ui-debug",
            str(scenario_copy),
            "--present",
            "--linger",
            str(DIRECT_KITTY_LINGER_MS),
        ]
        env_pairs = list(self._child_env().items())
        lines = ["#!/bin/sh", f"cd {shlex.quote(str(self.ws))} || exit 1", "env -i \\"]
        for key, value in env_pairs:
            if key == "TERM":
                lines.append('  TERM="${TERM:-xterm-256color}" \\')
            else:
                lines.append(f"  {key}={shlex.quote(value)} \\")
        lines.append("  " + " ".join(shlex.quote(part) for part in command))
        lines.append("rc=$?")
        lines.append(f"printf '%s\\n' \"$rc\" > {shlex.quote(str(self.exit_code))}")
        lines.append("exit $rc")
        _write_text(self.present_script, "\n".join(lines) + "\n")
        self.present_script.chmod(0o755)
        run_lines = [
            "#!/bin/sh",
            f"cd {shlex.quote(str(self.base))} || exit 1",
            "exec script -q -e -c "
            + shlex.quote(str(self.present_script))
            + " "
            + shlex.quote(str(self.typescript_log)),
        ]
        _write_text(self.run_script, "\n".join(run_lines) + "\n")
        self.run_script.chmod(0o755)

    def start(self) -> None:
        if not os.environ.get("DISPLAY"):
            raise RuntimeError("DISPLAY is not set; run through tools/ui-artifacts/capture.sh")
        self.prepare()
        ghostty = shutil.which("ghostty")
        if not ghostty:
            raise RuntimeError("ghostty not found on PATH")
        self.ghostty_fh = self.ghostty_log.open("wb")
        cmd = [
            ghostty,
            "--gtk-single-instance=false",
            "--window-decoration=false",
            f"--window-width={self.spec.cols}",
            f"--window-height={self.spec.rows}",
            "--font-size=11",
            "-e",
            str(self.run_script),
        ]
        ghostty_config = self.base / "ghostty-config"
        ghostty_config.mkdir(parents=True, exist_ok=True)
        ghostty_env = os.environ.copy()
        ghostty_env["HOME"] = str(self.home)
        ghostty_env["XDG_CONFIG_HOME"] = str(ghostty_config)
        self.ghostty_proc = subprocess.Popen(
            cmd,
            stdout=self.ghostty_fh,
            stderr=subprocess.STDOUT,
            env=ghostty_env,
            start_new_session=True,
        )
        deadline = time.time() + 25
        self.wid = ""
        while time.time() < deadline:
            if self.ghostty_proc.poll() is not None:
                raise ScenarioFailure(
                    f"ghostty exited with code {self.ghostty_proc.returncode}; log:\n{_tail(self.ghostty_log)}"
                )
            found = _run(["xdotool", "search", "--onlyvisible", "--class", "ghostty"], timeout=5)
            ids = [line.strip() for line in found.stdout.splitlines() if line.strip().isdigit()]
            if ids:
                self.wid = ids[-1]
                break
            time.sleep(0.2)
        if not self.wid:
            raise ScenarioFailure(f"ghostty window did not appear within 25s; log:\n{_tail(self.ghostty_log)}")
        _run(["xdotool", "windowfocus", self.wid], timeout=5)
        _run(["xdotool", "windowmove", self.wid, "0", "0"], timeout=5)
        time.sleep(0.4)

    def stop(self) -> None:
        try:
            self._copy_harbor_logs()
        except Exception:
            pass
        if self.ghostty_proc is not None:
            try:
                os.killpg(self.ghostty_proc.pid, signal.SIGTERM)
            except OSError:
                try:
                    self.ghostty_proc.terminate()
                except OSError:
                    pass
            try:
                self.ghostty_proc.wait(timeout=2)
            except Exception:
                try:
                    os.killpg(self.ghostty_proc.pid, signal.SIGKILL)
                except OSError:
                    try:
                        self.ghostty_proc.kill()
                    except OSError:
                        pass
                try:
                    self.ghostty_proc.wait(timeout=2)
                except Exception:
                    pass
            self.ghostty_proc = None
        if self.ghostty_fh is not None:
            try:
                self.ghostty_fh.close()
            except Exception:
                pass
            self.ghostty_fh = None
        time.sleep(0.2)

    def is_alive(self) -> bool:
        return self.ghostty_proc is not None and self.ghostty_proc.poll() is None

    def capture_pane(self) -> str:
        return ""

    def _snapshot_logs(self, note: str) -> None:
        self._record_screen(note, "(direct Ghostty Kitty capture; no tmux grid)")

    def _color_count(self, path: Path) -> int:
        result = _run(["convert", str(path), "-format", "%k", "info:"], timeout=10)
        raw = result.stdout.strip()
        return int(raw) if result.returncode == 0 and raw.isdigit() else 0

    def capture(self, slug: str, caption: str, *, settle: float = 0.45) -> None:
        if not self.wid:
            raise ScenarioFailure("no Ghostty window id for screenshot")
        rel, path = self.ctx.next_shot_path(slug)
        deadline = time.time() + 20
        rendered = False
        while time.time() < deadline:
            result = _run(["import", "-window", self.wid, str(path)], timeout=15)
            if result.returncode == 0 and path.is_file() and path.stat().st_size > 512:
                if self._color_count(path) >= 12:
                    rendered = True
                    break
            if not self.is_alive() and self.exit_code.is_file():
                break
            time.sleep(0.25)
        if not rendered:
            _run(["import", "-window", "root", str(path)], timeout=15)
            if not path.is_file() or path.stat().st_size <= 512 or self._color_count(path) < 12:
                raise ScenarioFailure(f"direct Ghostty capture did not paint a rendered frame for {slug}")
        time.sleep(settle)
        result = _run(["import", "-window", self.wid, str(path)], timeout=15)
        if result.returncode != 0 or not path.is_file() or path.stat().st_size <= 512:
            _run(["import", "-window", "root", str(path)], timeout=15)
        head = path.read_bytes()[:8]
        if head != b"\x89PNG\r\n\x1a\n":
            raise ScenarioFailure(f"screenshot is not a PNG: {path}")
        summary = "(direct Ghostty Kitty capture; no tmux grid)"
        self._record_screen(f"shot {rel} — {caption}", summary)
        self.assertions.append(
            AssertionRecord(f"screenshot {path.name}", "passed", f"{path.stat().st_size} bytes")
        )
        self.shots.append(ShotRecord(rel, caption, summary))

    def expect_exit_ok(self, label: str, timeout: float = 20.0) -> None:
        deadline = time.time() + timeout
        while time.time() < deadline:
            if self.exit_code.is_file():
                raw = self.exit_code.read_text(encoding="utf-8", errors="replace").strip()
                if raw == "0":
                    self.assertions.append(AssertionRecord(label, "passed", "ui-debug --present exited 0"))
                    return
                detail = f"ui-debug --present exited {raw or 'unknown'}; log: {_tail(self.ghostty_log)}"
                self.assertions.append(AssertionRecord(label, "failed", detail))
                raise ScenarioFailure(f"{label}: {detail}")
            if self.ghostty_proc is not None and self.ghostty_proc.poll() is not None:
                break
            time.sleep(0.15)
        detail = "timed out waiting for ui-debug --present to finish"
        self.assertions.append(AssertionRecord(label, "failed", detail))
        raise ScenarioFailure(f"{label}: {detail}; log:\n{_tail(self.ghostty_log)}")

    def expect_kitty_protocol(self, label: str) -> None:
        raw = self.typescript_log.read_bytes() if self.typescript_log.is_file() else b""
        transmits = raw.count(b"\x1b_Gf=100")
        apc = raw.count(b"\x1b_G")
        summary = (
            f"raw Kitty APC sequences={apc}\n"
            f"Kitty PNG transmit sequences (f=100)={transmits}\n"
        )
        _write_text(self.ctx.logs_dir / f"{self.spec.id}-kitty-protocol.log", summary)
        if transmits > 0:
            self.assertions.append(
                AssertionRecord(label, "passed", f"{transmits} Kitty PNG transmit sequence(s) reached Ghostty")
            )
            return
        detail = "no Kitty PNG transmit (ESC_G f=100) appeared in the Ghostty PTY stream"
        self.assertions.append(AssertionRecord(label, "failed", detail))
        raise ScenarioFailure(f"{label}: {detail}")


@dataclasses.dataclass
class ScenarioSpec:
    id: str
    title: str
    description: str
    cols: int
    rows: int
    settings: dict[str, object]
    fn: Callable[[AppSession], None]
    direct: bool = False
    scenario_file: str = ""


# ── scenarios ───────────────────────────────────────────────────────────────


def _scenario_workspace_left(app: AppSession) -> None:
    app.expect_text(
        "expanded left sidebar and transcript are visible",
        "+ New session",
        "Sessions",
        MOCK_REPLY,
    )
    app.expect_not_text(
        "expanded sidebar keeps no permanent footer hint",
        "Drag border",
        "Ctrl+B",
    )
    app.capture("workspace-left-108x34", "Workspace with expanded left sidebar after one offline mock turn")
    app.key("ctrl+b")
    app.expect_text("Ctrl+B collapses left sidebar to icon rail", "Sidebar: icon rail")
    app.expect_not_text("rail hides expanded sidebar rows", "+ New session")
    app.capture("sidebar-ctrl-b-rail-108x34", "Ctrl+B collapses the left sidebar to the 5-column icon rail")
    app.key("ctrl+b")
    app.expect_text("Ctrl+B expands left sidebar again", "+ New session", "Sidebar: expanded")
    app.capture("sidebar-ctrl-b-expanded-108x34", "Ctrl+B restores the expanded left sidebar")


def _open_panels_picker(app: AppSession) -> None:
    app.key("ctrl+p")
    app.expect_text("Ctrl+P palette opens", "Toggle sidebar")
    app.type_text("panels")
    app.expect_text("palette filters to the Panels command", "list panels")
    app.expect_not_text("palette filter drops unrelated rows", "Toggle sidebar")
    app.key("Return")
    app.expect_text("Panels picker lists registered panels", "todo-list ·")


def _open_panel_from_picker(app: AppSession, query: str, row_detail: str) -> None:
    _open_panels_picker(app)
    app.type_text(query)
    app.expect_text(f"Panels picker filters to {query}", row_detail)
    app.key("Return")


def _scenario_palette_grouped(app: AppSession) -> None:
    app.key("ctrl+p")
    app.expect_text(
        "Ctrl+P palette opens with grouped rows",
        "Toggle sidebar",
        "Panels",
        "Workspace",
        "App",
        "Diagnostics",
    )
    app.expect_count("Workspace group header appears once", "Workspace", 1)
    app.expect_count("App group header appears once", "App", 1)
    app.expect_not_text("palette rows omit repeated Workspace prefix", "Workspace ·")
    app.expect_not_text("palette rows omit repeated App prefix", "App ·")
    app.expect_text("palette shows the shortcut column", "Ctrl+B", "Ctrl+,")
    app.capture("palette-grouped-108x34", "Ctrl+P palette with grouped sections and shortcut column")
    app.type_text("toggle")
    app.expect_text("palette search keeps matching rows", "Toggle sidebar", "Toggle vim mode")
    app.expect_count("filtered palette keeps Workspace header once", "Workspace", 1)
    app.expect_count("filtered palette keeps App header once", "App", 1)
    app.capture("palette-search-toggle-108x34", "Filtered Ctrl+P palette keeps task group headers")
    app.key("Escape")
    app.expect_not_text("Esc closes the palette", "Toggle vim mode")
    app.expect_alive("app stays alive after Esc closes the palette")
    app.type_text("focus-ok")
    app.expect_text("composer regains input after palette Esc", "focus-ok")
    app.capture("palette-closed-composer-108x34", "Composer accepts input after Esc closes the palette")


def _scenario_palette_diagnostics(app: AppSession) -> None:
    _open_panel_from_picker(app, "diagnostics", "diagnostics ·")
    app.expect_text(
        "Diagnostics panel opens from the palette",
        "No diagnostics reported.",
        "Diagnostics (0 issue(s))",
    )
    app.expect_alive("app stays alive with Diagnostics panel open")
    app.capture("palette-diagnostics-open-108x34", "Diagnostics panel opened from Ctrl+P at 108x34")
    app.key("Escape")
    app.expect_not_text(
        "Esc closes the focused Diagnostics panel",
        "No diagnostics reported.",
        "Diagnostics (0 issue(s))",
    )
    app.expect_alive("app stays alive after Esc closes the panel")
    app.type_text("focus-ok")
    app.expect_text("composer regains input after panel Esc", "focus-ok")
    app.capture("diagnostics-closed-composer-108x34", "Diagnostics closed with Esc; composer accepts input")


def _scenario_palette_help(app: AppSession) -> None:
    _open_panel_from_picker(app, "help", "help ·")
    app.expect_text(
        "Help panel opens from the palette",
        "keymap & panels",
        "Hotkeys",
    )
    app.capture("palette-help-open-108x34", "Help panel opened from Ctrl+P at 108x34")
    app.key("Escape")
    app.expect_not_text(
        "Esc closes the focused Help panel",
        "keymap & panels",
    )
    app.expect_alive("app stays alive after Esc closes Help")
    app.type_text("focus-ok")
    app.expect_text("composer regains input after Help Esc", "focus-ok")
    app.capture("help-closed-composer-108x34", "Help closed with Esc; composer accepts input")


def _scenario_keybindings_grouped(app: AppSession) -> None:
    app.key("ctrl+p")
    app.expect_text("Ctrl+P palette opens", "Toggle sidebar")
    app.type_text("keybindings")
    app.expect_text("palette filters to Keybindings", "show keyboard shortcuts")
    app.key("Return")
    app.expect_text(
        "grouped Keybindings overlay opens",
        "Navigation",
        "Panels",
        "Sessions",
        "Models & Auth",
        "Settings & App",
        "Open command palette",
    )
    app.capture("keybindings-grouped-108x34", "Grouped concise Keybindings view from Ctrl+P")
    app.key("Escape")
    app.expect_not_text("Esc closes Keybindings", "Open command palette")
    app.expect_alive("app stays alive after closing Keybindings")
    app.capture("keybindings-closed-108x34", "Keybindings closed; app remains on the workspace")


def _scenario_alt_shortcuts(app: AppSession) -> None:
    app.key("alt+1")
    app.expect_text(
        "Alt+1 opens the Help panel focused with its focus hint",
        "keymap & panels",
        "Hotkeys",
        "Panel focused: Help",
    )
    app.capture("alt1-help-open-108x34", "Alt+1 opens Help panel focused at 108x34")
    app.key("Escape")
    app.expect_not_text(
        "Esc closes the focused Help panel opened by Alt+1",
        "keymap & panels",
    )
    app.expect_alive("app stays alive after closing Alt+1 Help panel")
    app.type_text("focus-ok")
    app.expect_text("composer regains input after Alt+1 panel Esc", "focus-ok")
    app.capture("alt1-help-esc-closed-108x34", "Esc closes the Alt+1 Help panel and returns to composer")
    app.clear_composer(len("focus-ok"))
    app.expect_not_text("composer cleared before next shortcut", "focus-ok")
    app.key("alt+2")
    app.expect_text(
        "Alt+2 opens the Todo List panel focused with its focus hint",
        "Todo List",
        "No todos yet.",
        "Panel focused: Todo List",
    )
    app.capture("alt2-todo-open-108x34", "Alt+2 opens Todo List panel focused at 108x34")
    app.key("Escape")
    app.expect_not_text("Esc closes the focused Todo List panel", "No todos yet.")
    app.expect_alive("app stays alive after closing Alt+2 Todo List")
    app.capture("alt2-todo-esc-closed-108x34", "Esc closes the Todo List panel; workspace remains")


def _scenario_sidebar_top(app: AppSession) -> None:
    app.expect_text("top session strip paints header controls", "HARBOR", "+ New")
    app.expect_not_text("top preset has no expanded sidebar list", "+ New session")
    app.expect_alive("app stays alive in top preset")
    app.capture("sidebar-top-108x34", "Sidebar preset top: single-line header strip at 108x34")


def _scenario_sidebar_rail(app: AppSession) -> None:
    app.expect_text("rail preset paints the custom sharp-cell Harbor icons", "▛▀▜", "▄█▄", "█▐█", "█▄█")
    app.expect_not_text("rail preset hides expanded sidebar rows", "+ New session")
    app.expect_alive("app stays alive in rail preset")
    app.capture("sidebar-rail-108x34", "Sidebar preset rail: 5-column custom sharp-cell icon rail at 108x34")


def _scenario_sidebar_off(app: AppSession) -> None:
    app.expect_text("off preset keeps header session controls", "☰ Sessions", "+ New")
    app.expect_not_text("off preset hides expanded sidebar rows", "+ New session")
    app.expect_alive("app stays alive in off preset")
    app.capture("sidebar-off-108x34", "Sidebar preset off: header buttons only at 108x34")


def _scenario_context_expanded(app: AppSession) -> None:
    app.expect_text("right context sidebar paints CONTEXT panel", "CONTEXT", "mock/test-model")
    app.expect_not_text("collapsed CTX rail is not used while expanded", "CTX")
    app.capture("context-sidebar-expanded-140x40", "Right context sidebar expanded at 140x40")


def _scenario_context_collapsed(app: AppSession) -> None:
    app.expect_text("collapsed right context sidebar paints CTX rail", "CTX")
    app.expect_not_text("expanded CONTEXT panel is hidden when collapsed", "CONTEXT")
    app.capture("context-sidebar-collapsed-140x40", "Right context sidebar collapsed to 5-column CTX rail at 140x40")


def _scenario_settings_panels(app: AppSession) -> None:
    app.key("ctrl+p")
    app.expect_text("Ctrl+P palette opens", "Toggle sidebar")
    app.type_text("settings")
    app.expect_text("palette filters to Settings", "open terminal UI settings")
    app.key("Return")
    app.expect_text("Settings modal opens on General", "SETTINGS", "General", "Appearance")
    app.capture("settings-general-140x40", "Settings modal opened from Ctrl+P at 140x40")
    app.key("Down")
    app.key("Down")
    app.expect_text(
        "Settings Panels category shows explicit placement, toggles and preview",
        "Placement",
        "‹ Right dock ›",
        "Preview (active panel)",
        "DOCK 36",
    )
    app.capture("settings-panels-dock-140x40", "Settings to Panels category with explicit Right dock placement preview")
    app.key("Right")
    app.key("Right")
    app.expect_text(
        "Right arrow cycles panel placement to Full page and preview updates",
        "‹ Full page ›",
        "PAGE 80",
    )
    app.capture("settings-panels-page-140x40", "Settings Panels placement cycled to Full page with live preview")
    app.key("Left")
    app.expect_text(
        "Left arrow cycles panel placement back to Right dock",
        "‹ Right dock ›",
    )
    app.expect_not_text("Full page label is replaced after Left arrow", "‹ Full page ›")
    app.capture("settings-panels-dock-restored-140x40", "Left arrow restores Right dock placement in Settings Panels")
    app.key("Escape")
    app.expect_text("first Esc returns focus from controls to the category list", "SETTINGS", "Esc close")
    app.key("Escape")
    app.expect_not_text("second Esc closes the Settings modal", "SETTINGS")
    app.expect_alive("app stays alive after closing Settings")
    app.type_text("focus-ok")
    app.expect_text("composer regains input after Settings Esc", "focus-ok")
    app.capture("settings-closed-composer-140x40", "Settings closed; composer accepts input")


def _scenario_panel_dock(app: AppSession) -> None:
    _open_panel_from_picker(app, "diagnostics", "diagnostics ·")
    app.expect_text(
        "Diagnostics opens as a right dock panel at 140x40",
        "No diagnostics reported.",
        "Diagnostics (0 issue(s))",
    )
    app.capture("panel-diagnostics-right-dock-140x40", "Diagnostics panel in the right dock at 140x40")
    app.key("Escape")
    app.expect_not_text(
        "Esc closes the focused docked panel",
        "No diagnostics reported.",
        "Diagnostics (0 issue(s))",
    )
    app.expect_text("closing the right dock restores the context sidebar", "CONTEXT")
    app.expect_alive("app stays alive after closing docked panel")
    app.capture("panel-closed-context-restored-140x40", "Panel closed; right context sidebar restored")


def _run_direct_kitty_scenario(
    app: AppSession,
    shot_slug: str,
    caption: str,
    *,
    protocol_label: str,
    exit_label: str,
) -> None:
    app.capture(shot_slug, caption)
    app.expect_exit_ok(exit_label)
    app.expect_kitty_protocol(protocol_label)


def _scenario_kitty_welcome_legacy(app: AppSession) -> None:
    _run_direct_kitty_scenario(
        app,
        "kitty-welcome-legacy-140x40",
        "Real Ghostty Kitty render: legacy welcome splash with the 3D Portopus mascot",
        protocol_label="legacy welcome Kitty APC reached Ghostty",
        exit_label="legacy welcome ui-debug present exited cleanly",
    )


def _scenario_kitty_welcome_stage(app: AppSession) -> None:
    _run_direct_kitty_scenario(
        app,
        "kitty-welcome-stage-140x40",
        "Real Ghostty Kitty render: full welcome stage scene tiles with the Kitty mascot",
        protocol_label="welcome stage Kitty tiles APC reached Ghostty",
        exit_label="welcome stage ui-debug present exited cleanly",
    )


def _scenario_kitty_workspace_mascot(app: AppSession) -> None:
    _run_direct_kitty_scenario(
        app,
        "kitty-workspace-mascot-140x40",
        "Real Ghostty Kitty render: workspace context sidebar mascot painted as a Kitty image",
        protocol_label="workspace mascot Kitty APC reached Ghostty",
        exit_label="workspace mascot ui-debug present exited cleanly",
    )


SCENARIOS: list[ScenarioSpec] = [
    ScenarioSpec(
        "workspace-left",
        "Workspace and left sidebar",
        "Expanded left sidebar, no permanent footer hint, Ctrl+B rail collapse and expand.",
        108,
        34,
        {},
        _scenario_workspace_left,
    ),
    ScenarioSpec(
        "palette-grouped",
        "Ctrl+P grouped palette",
        "Grouped section headers, shortcut column, search, and Esc returning to the composer.",
        108,
        34,
        {},
        _scenario_palette_grouped,
    ),
    ScenarioSpec(
        "palette-diagnostics",
        "Diagnostics from palette",
        "Open Diagnostics through Ctrl+P to Panels picker, verify text, close with Esc.",
        108,
        34,
        {},
        _scenario_palette_diagnostics,
    ),
    ScenarioSpec(
        "palette-help",
        "Help from palette",
        "Open Help through Ctrl+P to Panels picker, verify text, close with Esc.",
        108,
        34,
        {},
        _scenario_palette_help,
    ),
    ScenarioSpec(
        "keybindings-grouped",
        "Grouped keybindings",
        "Ctrl+P to Keybindings shows task-grouped compact rows; Esc closes without quitting.",
        108,
        34,
        {},
        _scenario_keybindings_grouped,
    ),
    ScenarioSpec(
        "alt-shortcuts",
        "Alt+1 and Alt+2 shortcuts",
        "Alt+1 Help and Alt+2 Todo List open, Tab paints the focus hint, Esc closes and returns to composer.",
        108,
        34,
        {},
        _scenario_alt_shortcuts,
    ),
    ScenarioSpec(
        "sidebar-top",
        "Sidebar preset top",
        "Single-line top sessions strip at 108x34.",
        108,
        34,
        {"sidebarMode": "top", "sessionsStyle": "strip"},
        _scenario_sidebar_top,
    ),
    ScenarioSpec(
        "sidebar-rail",
        "Sidebar preset rail",
        "Five-column custom Harbor sharp-cell icon rail at 108x34.",
        108,
        34,
        {"sidebarMode": "rail", "sessionsStyle": "list"},
        _scenario_sidebar_rail,
    ),
    ScenarioSpec(
        "sidebar-off",
        "Sidebar preset off",
        "Header session buttons only at 108x34.",
        108,
        34,
        {"sidebarMode": "hidden", "sessionsStyle": "overlay"},
        _scenario_sidebar_off,
    ),
    ScenarioSpec(
        "context-expanded",
        "Context sidebar expanded",
        "Right context sidebar expanded at 140x40.",
        140,
        40,
        {"contextSidebarCollapsed": False},
        _scenario_context_expanded,
    ),
    ScenarioSpec(
        "context-collapsed",
        "Context sidebar collapsed",
        "Right context sidebar collapsed to CTX rail at 140x40.",
        140,
        40,
        {"contextSidebarCollapsed": True},
        _scenario_context_collapsed,
    ),
    ScenarioSpec(
        "settings-panels",
        "Settings to Panels",
        "Settings modal, Panels category, placement Right/Left cycling with live preview.",
        140,
        40,
        {},
        _scenario_settings_panels,
    ),
    ScenarioSpec(
        "panel-dock",
        "Panel placement and close",
        "Diagnostics opens in the right dock at 140x40; Esc closes it and restores the context sidebar.",
        140,
        40,
        {},
        _scenario_panel_dock,
    ),
    ScenarioSpec(
        "kitty-welcome-legacy",
        "Real Ghostty Kitty welcome mascot",
        "Legacy welcome splash rendered directly in Ghostty without tmux so the Kitty 3D mascot placement is visible in the PNG.",
        140,
        40,
        {},
        _scenario_kitty_welcome_legacy,
        direct=True,
        scenario_file="kitty-welcome-legacy.ui-debug.json",
    ),
    ScenarioSpec(
        "kitty-welcome-stage",
        "Real Ghostty Kitty welcome stage",
        "Full welcome stage scene tiles rendered directly in Ghostty without tmux so the Kitty bitmaps are visible in the PNG.",
        140,
        40,
        {},
        _scenario_kitty_welcome_stage,
        direct=True,
        scenario_file="kitty-welcome-stage.ui-debug.json",
    ),
    ScenarioSpec(
        "kitty-workspace-mascot",
        "Real Ghostty Kitty workspace mascot",
        "Workspace context sidebar mascot rendered directly in Ghostty without tmux so the Kitty placement is visible in the PNG.",
        140,
        40,
        {},
        _scenario_kitty_workspace_mascot,
        direct=True,
        scenario_file="kitty-workspace-mascot.ui-debug.json",
    ),
]


# ── rendering / reporting ───────────────────────────────────────────────────


def _overall_verdict(results: list[ScenarioResult], fatal_error: str) -> tuple[str, str]:
    if fatal_error:
        return "missing", f"capture failed: {_one_line(fatal_error)}"
    failed = [r for r in results if r.status != "passed"]
    if failed:
        parts = []
        for result in failed:
            reason = _one_line(result.error) or "failed"
            if len(reason) > 120:
                reason = reason[:117] + "..."
            parts.append(f"{result.id}: {reason}")
        return "missing", f"{len(failed)}/{len(results)} scenario(s) failed: " + "; ".join(parts)
    if not results:
        return "missing", "no scenarios ran"
    return "present", ""


def _one_line(text: str) -> str:
    return " ".join(str(text).split())


def _contract_line(run_url: str, verdict: str, reason: str) -> str:
    if verdict == "present":
        return f"UI artifacts: {run_url} (present)"
    safe = _one_line(reason).replace(")", "]")
    return f"UI artifacts: {run_url} (missing: {safe})"


def _scenario_rows_md(results: list[ScenarioResult]) -> list[str]:
    rows = [
        "| Scenario | Result | Assertions | Shots | Description |",
        "|---|---|---|---|---|",
    ]
    for r in results:
        passed = sum(1 for a in r.assertions if a.status == "passed")
        total = len(r.assertions)
        verdict = "passed" if r.status == "passed" else "FAILED"
        rows.append(
            f"| `{r.id}` | {verdict} | {passed}/{total} | {len(r.shots)} | {r.description.replace('|', '/')} |"
        )
    if not results:
        rows.append("| (none) | FAILED | 0/0 | 0 | capture did not reach any scenario |")
    return rows


def _write_comment_and_summary(
    *,
    out_dir: Path,
    results: list[ScenarioResult],
    verdict: str,
    reason: str,
    artifact_name: str,
    run_url: str,
    pr_number: str,
    head_sha: str,
    generated_at: str,
    fatal_error: str,
) -> None:
    contract = _contract_line(run_url, verdict, reason)
    shots = sum(len(r.shots) for r in results)
    assertions_passed = sum(1 for r in results for a in r.assertions if a.status == "passed")
    assertions_total = sum(len(r.assertions) for r in results)
    passed_scenarios = sum(1 for r in results if r.status == "passed")
    lines = [
        "## UI artifacts",
        "",
        contract,
        "",
        f"- Artifact: `{artifact_name}` (retention {RETENTION_DAYS} days)",
        f"- Run: {run_url}",
        f"- Commit: `{head_sha or 'unknown'}`",
        f"- Scenarios: {passed_scenarios}/{len(results)} passed, {shots} screenshots, "
        f"{assertions_passed}/{assertions_total} assertions passed",
        "- Gallery: open `index.html` inside the artifact for PNGs, scenario assertions, and captured terminal text",
        "",
        *_scenario_rows_md(results),
        "",
    ]
    failed = [r for r in results if r.status != "passed"]
    if fatal_error:
        lines.append(f"Capture error: `{_one_line(fatal_error)[:600]}`")
        lines.append("")
    if failed:
        lines.append("Failed scenarios:")
        lines.append("")
        for r in failed:
            lines.append(f"- `{r.id}`: `{_one_line(r.error or 'failed')[:400]}`")
        lines.append("")
    lines.extend(
        [
            "Visual taste is advisory; scripted interaction or capture failures fail this job. "
            "Review the PNG gallery for appearance and layout.",
            "",
        ]
    )
    comment = "\n".join(lines) + "\n"
    _write_text(out_dir / "comment.md", comment)
    summary = [f"_Generated {generated_at}_", ""] + lines
    if pr_number:
        summary.insert(1, f"_PR #{pr_number} · commit `{head_sha}`_")
    _write_text(out_dir / "summary.md", "\n".join(summary) + "\n")


def _write_gallery(
    *,
    out_dir: Path,
    results: list[ScenarioResult],
    verdict: str,
    reason: str,
    contract: str,
    artifact_name: str,
    run_url: str,
    pr_number: str,
    head_sha: str,
    generated_at: str,
    tools: dict[str, str],
) -> None:
    esc = html.escape
    verdict_class = "present" if verdict == "present" else "missing"
    cards: list[str] = []
    for result in results:
        assertions_html = []
        for assertion in result.assertions:
            icon = "PASS" if assertion.status == "passed" else "FAIL"
            assertions_html.append(
                f'<li class="{esc(assertion.status)}"><span class="tag">{icon}</span> '
                f"{esc(assertion.label)}"
                + (f' <span class="detail">{esc(assertion.detail)}</span>' if assertion.detail else "")
                + "</li>"
            )
        shots_html = []
        for shot in result.shots:
            shots_html.append(
                "<figure>"
                f'<a href="{esc(shot.file)}"><img src="{esc(shot.file)}" loading="lazy" alt="{esc(shot.caption)}"></a>'
                f"<figcaption><code>{esc(shot.file)}</code> {esc(shot.caption)}</figcaption>"
                "<details><summary>Captured terminal grid (tmux text)</summary>"
                f"<pre>{esc(shot.screen_text)}</pre></details>"
                "</figure>"
            )
        error_html = (
            f'<p class="error"><strong>Error:</strong> {esc(result.error)}</p>' if result.error else ""
        )
        cards.append(
            f'<section class="scenario {esc(result.status)}" id="{esc(result.id)}">'
            f"<h2>{esc(result.title)} <code>{esc(result.id)}</code></h2>"
            f"<p>{esc(result.description)}</p>"
            f"{error_html}"
            f'<p class="meta">{len(result.assertions)} assertions · {len(result.shots)} screenshots · '
            f"{result.duration_seconds:.1f}s</p>"
            f'<ul class="assertions">{"".join(assertions_html) or "<li>no assertions</li>"}</ul>'
            f'<div class="shots">{"".join(shots_html)}</div>'
            "</section>"
        )
    tools_rows = "".join(
        f"<tr><th>{esc(key)}</th><td><code>{esc(value)}</code></td></tr>" for key, value in tools.items()
    )
    scenario_nav = "".join(
        f'<a href="#{esc(r.id)}">{esc(r.id)} ({esc(r.status)})</a>' for r in results
    )
    page = f"""<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Harbor UI artifacts — {esc(artifact_name)}</title>
<style>
:root {{ color-scheme: dark; --bg: #101418; --panel: #171d23; --line: #2a343d; --text: #e6edf3; --muted: #9aa7b2; --ok: #4ac26b; --bad: #ff6b6b; --accent: #58a6ff; }}
* {{ box-sizing: border-box; }}
body {{ margin: 0; font: 14px/1.45 system-ui, -apple-system, "Segoe UI", sans-serif; background: var(--bg); color: var(--text); }}
header, main {{ max-width: 1400px; margin: 0 auto; padding: 20px; }}
h1 {{ margin: 0 0 6px; font-size: 24px; }}
h2 {{ margin: 0 0 6px; font-size: 18px; }}
code {{ background: #0b0f13; padding: 1px 4px; border-radius: 4px; }}
.badge {{ display: inline-block; padding: 4px 10px; border-radius: 999px; font-weight: 700; margin: 8px 0; }}
.badge.present {{ background: #12351e; color: var(--ok); }}
.badge.missing {{ background: #3b1717; color: var(--bad); }}
.contract {{ font-family: ui-monospace, SFMono-Regular, Menlo, monospace; padding: 10px 12px; background: var(--panel); border: 1px solid var(--line); border-radius: 8px; overflow-wrap: anywhere; }}
.meta {{ color: var(--muted); }}
table {{ border-collapse: collapse; margin: 12px 0; }}
th, td {{ text-align: left; padding: 4px 10px 4px 0; vertical-align: top; }}
nav {{ display: flex; flex-wrap: wrap; gap: 8px; margin: 14px 0; }}
nav a {{ color: var(--accent); text-decoration: none; }}
.scenario {{ border: 1px solid var(--line); border-radius: 10px; padding: 16px; margin: 18px 0; background: var(--panel); }}
.scenario.failed {{ border-color: var(--bad); }}
.error {{ color: var(--bad); white-space: pre-wrap; }}
.assertions {{ list-style: none; padding: 0; margin: 10px 0; }}
.assertions li {{ padding: 2px 0; overflow-wrap: anywhere; }}
.tag {{ display: inline-block; width: 42px; text-align: center; border-radius: 4px; font-size: 11px; font-weight: 700; margin-right: 4px; }}
.assertions li.passed .tag {{ background: #12351e; color: var(--ok); }}
.assertions li.failed .tag {{ background: #3b1717; color: var(--bad); }}
.detail {{ color: var(--muted); }}
.shots {{ display: grid; grid-template-columns: repeat(auto-fit, minmax(420px, 1fr)); gap: 14px; }}
figure {{ margin: 0; }}
figure img {{ width: 100%; height: auto; border: 1px solid var(--line); border-radius: 6px; background: #000; }}
figcaption {{ margin-top: 6px; color: var(--muted); }}
details {{ margin-top: 6px; }}
details pre {{ max-height: 260px; overflow: auto; background: #0b0f13; padding: 8px; border-radius: 6px; font-size: 12px; }}
.limitations {{ color: var(--muted); }}
</style>
</head>
<body>
<header>
  <h1>Harbor UI artifacts</h1>
  <span class="badge {verdict_class}">{esc(verdict)}</span>
  <div class="contract">{esc(contract)}</div>
  <p class="meta">Generated {esc(generated_at)} · commit <code>{esc(head_sha or 'unknown')}</code> · PR {esc(pr_number or 'n/a')} · artifact <code>{esc(artifact_name)}</code></p>
  <p><a href="{esc(run_url)}">{esc(run_url)}</a></p>
  {f'<p class="error"><strong>Reason:</strong> {esc(reason)}</p>' if reason else ''}
  <nav>{scenario_nav}</nav>
  <table>{tools_rows}</table>
  <p class="limitations"><strong>Limitations.</strong> {esc(' '.join(LIMITATIONS))}</p>
</header>
<main>
{''.join(cards) if cards else '<section class="scenario failed"><h2>No scenarios captured</h2><p class="error">' + esc(reason or 'capture did not run') + '</p></section>'}
</main>
</body>
</html>
"""
    _write_text(out_dir / "index.html", page)


def _write_missing_report(
    *,
    out_dir: Path,
    reason: str,
    artifact_name: str,
    run_url: str,
    pr_number: str,
    head_sha: str,
    cli: str,
) -> None:
    out_dir = Path(out_dir).resolve()
    (out_dir / "shots").mkdir(parents=True, exist_ok=True)
    (out_dir / "logs").mkdir(parents=True, exist_ok=True)
    generated = _now_iso()
    results: list[ScenarioResult] = []
    verdict, verdict_reason = "missing", reason
    contract = _contract_line(run_url, verdict, verdict_reason)
    payload = {
        "schemaVersion": SCHEMA_VERSION,
        "status": verdict,
        "reason": verdict_reason,
        "generatedAt": generated,
        "prNumber": pr_number,
        "runUrl": run_url,
        "artifactName": artifact_name,
        "headSha": head_sha,
        "binary": cli,
        "scenarios": [],
        "tools": {},
        "limitations": list(LIMITATIONS),
    }
    _write_text(out_dir / "results.json", json.dumps(payload, indent=2) + "\n")
    _write_comment_and_summary(
        out_dir=out_dir,
        results=results,
        verdict=verdict,
        reason=verdict_reason,
        artifact_name=artifact_name,
        run_url=run_url,
        pr_number=pr_number,
        head_sha=head_sha,
        generated_at=generated,
        fatal_error=reason,
    )
    _write_gallery(
        out_dir=out_dir,
        results=results,
        verdict=verdict,
        reason=verdict_reason,
        contract=contract,
        artifact_name=artifact_name,
        run_url=run_url,
        pr_number=pr_number,
        head_sha=head_sha,
        generated_at=generated,
        tools={},
    )


def _tool_versions() -> dict[str, str]:
    tools: dict[str, str] = {}
    for name, args in (
        ("ghostty", ["ghostty", "--version"]),
        ("tmux", ["tmux", "-V"]),
        ("xdotool", ["xdotool", "--version"]),
        ("import", ["import", "-version"]),
        ("python3", [sys.executable, "--version"]),
    ):
        result = _run(args, timeout=10)
        line = (result.stdout or result.stderr or "").strip().splitlines()
        tools[name] = line[0] if line else "(unavailable)"
    return tools


def _missing_dependencies() -> list[str]:
    if not os.environ.get("DISPLAY"):
        return ["X display (run through tools/ui-artifacts/capture.sh / xvfb-run)"]
    required = ["tmux", "ghostty", "xdotool", "import", "convert", "script", "python3"]
    missing = [name for name in required if not shutil.which(name)]
    return missing


def _run_scenarios(args: argparse.Namespace) -> int:
    out_dir = Path(args.out).resolve()
    out_dir.mkdir(parents=True, exist_ok=True)
    selected = SCENARIOS
    if args.scenario:
        wanted = set(args.scenario)
        selected = [s for s in SCENARIOS if s.id in wanted]
        unknown = wanted - {s.id for s in selected}
        if unknown:
            raise RuntimeError(f"unknown scenario(s): {', '.join(sorted(unknown))}")

    artifact_name = args.artifact_name or f"ui-artifacts-local-run{int(time.time())}"
    ctx = Context(
        out_dir=out_dir,
        cli=args.cli,
        artifact_name=artifact_name,
        run_url=args.run_url or f"local:{out_dir}",
        pr_number=args.pr_number or "",
        head_sha=args.head_sha or "",
        repo=args.repo or "",
    )
    results: list[ScenarioResult] = []
    fatal_error = ""
    tools: dict[str, str] = {}
    try:
        missing = _missing_dependencies()
        if missing:
            raise RuntimeError("missing capture dependencies: " + ", ".join(missing))
        if args.cli and not Path(args.cli).exists():
            raise RuntimeError(f"CLI path does not exist: {args.cli}")
        tools = _tool_versions()
        ctx.preflight_cli()
        ctx.start_mock()
        print(f"ui-artifacts: mock provider on 127.0.0.1:{ctx.mock_port}; output {out_dir}", flush=True)
        for index, spec in enumerate(selected, start=1):
            started = time.time()
            result = ScenarioResult(spec.id, spec.title, spec.description)
            print(f"ui-artifacts: [{index}/{len(selected)}] {spec.id} ({spec.cols}x{spec.rows})", flush=True)
            app = (
                DirectKittySession(ctx, spec, ctx.next_scenario_index())
                if spec.direct
                else AppSession(ctx, spec, ctx.next_scenario_index())
            )
            try:
                app.start()
                if not spec.direct:
                    app.dismiss_welcome()
                spec.fn(app)
                if not spec.direct:
                    app.expect_alive("app remains running at scenario end")
                result.status = "passed"
            except Exception as ex:  # noqa: BLE001
                result.status = "failed"
                result.error = str(ex)
                if not isinstance(ex, ScenarioFailure):
                    result.error = f"{type(ex).__name__}: {ex}"
                try:
                    if app.wid and app.is_alive():
                        app.capture(f"failure-{spec.id}", f"Failure state for {spec.id}", settle=0.1)
                except Exception:
                    pass
                try:
                    app._snapshot_logs(f"FAILED {spec.id}")
                except Exception:
                    pass
                if args.verbose:
                    traceback.print_exc()
            finally:
                app.stop()
                result.assertions = app.assertions
                result.shots = app.shots
                result.duration_seconds = round(time.time() - started, 1)
                results.append(result)
            failed_assertions = [a for a in result.assertions if a.status == "failed"]
            print(
                f"ui-artifacts: {spec.id} -> {result.status} "
                f"({len(result.shots)} shots, {len(failed_assertions)} failed assertions, "
                f"{result.duration_seconds:.1f}s)",
                flush=True,
            )
    except Exception as ex:  # noqa: BLE001
        fatal_error = f"{type(ex).__name__}: {ex}"
        if args.verbose:
            traceback.print_exc()
    finally:
        ctx.cleanup(keep_work=args.keep_work)

    generated = _now_iso()
    verdict, reason = _overall_verdict(results, fatal_error)
    if fatal_error and not reason:
        reason = fatal_error
    payload = {
        "schemaVersion": SCHEMA_VERSION,
        "status": verdict,
        "reason": reason,
        "generatedAt": generated,
        "prNumber": ctx.pr_number,
        "runUrl": ctx.run_url,
        "artifactName": ctx.artifact_name,
        "headSha": ctx.head_sha,
        "binary": ctx.cli,
        "fatalError": fatal_error,
        "scenarios": [
            {
                "id": r.id,
                "title": r.title,
                "description": r.description,
                "status": r.status,
                "durationSeconds": r.duration_seconds,
                "error": r.error,
                "assertions": [dataclasses.asdict(a) for a in r.assertions],
                "screenshots": [dataclasses.asdict(s) for s in r.shots],
            }
            for r in results
        ],
        "tools": tools,
        "limitations": list(LIMITATIONS),
    }
    _write_text(out_dir / "results.json", json.dumps(payload, indent=2) + "\n")
    _write_comment_and_summary(
        out_dir=out_dir,
        results=results,
        verdict=verdict,
        reason=reason,
        artifact_name=ctx.artifact_name,
        run_url=ctx.run_url,
        pr_number=ctx.pr_number,
        head_sha=ctx.head_sha,
        generated_at=generated,
        fatal_error=fatal_error,
    )
    _write_gallery(
        out_dir=out_dir,
        results=results,
        verdict=verdict,
        reason=reason,
        contract=_contract_line(ctx.run_url, verdict, reason),
        artifact_name=ctx.artifact_name,
        run_url=ctx.run_url,
        pr_number=ctx.pr_number,
        head_sha=ctx.head_sha,
        generated_at=generated,
        tools=tools,
    )
    print(f"ui-artifacts: verdict {verdict}" + (f" ({reason})" if reason else ""), flush=True)
    return 0 if verdict == "present" else 1


def _self_test() -> int:
    for spec in SCENARIOS:
        if spec.direct:
            assert spec.scenario_file, f"direct scenario {spec.id} has no scenario_file"
            path = SCENARIO_DIR / spec.scenario_file
            assert path.is_file(), f"missing direct scenario file: {path}"
            json.loads(path.read_text(encoding="utf-8"))
    with tempfile.TemporaryDirectory(prefix="ui-artifacts-selftest-") as tmp:
        root = Path(tmp)
        out = root / "present"
        results = [
            ScenarioResult(
                "alpha",
                "Alpha [title]",
                "demo scenario with <markup>",
                "passed",
                1.2,
                "",
                [AssertionRecord("visible text", "passed", "visible: ['ok']")],
                [ShotRecord("shots/01-alpha.png", "sample caption", "line one\nline <two>")],
            )
        ]
        _write_text(out / "shots" / "01-alpha.png", "not needed for selftest")
        verdict, reason = _overall_verdict(results, "")
        assert verdict == "present", verdict
        contract = _contract_line("https://example.test/run/1", verdict, reason)
        assert contract == "UI artifacts: https://example.test/run/1 (present)", contract
        _write_comment_and_summary(
            out_dir=out,
            results=results,
            verdict=verdict,
            reason=reason,
            artifact_name="ui-artifacts-pr1-run2",
            run_url="https://example.test/run/1",
            pr_number="1",
            head_sha="abc123",
            generated_at="2026-01-01T00:00:00Z",
            fatal_error="",
        )
        _write_gallery(
            out_dir=out,
            results=results,
            verdict=verdict,
            reason=reason,
            contract=contract,
            artifact_name="ui-artifacts-pr1-run2",
            run_url="https://example.test/run/1",
            pr_number="1",
            head_sha="abc123",
            generated_at="2026-01-01T00:00:00Z",
            tools={"tmux": "tmux 3.4"},
        )
        comment = (out / "comment.md").read_text(encoding="utf-8")
        assert "UI artifacts: https://example.test/run/1 (present)" in comment
        assert "| `alpha` | passed | 1/1 | 1 |" in comment
        gallery = (out / "index.html").read_text(encoding="utf-8")
        assert "<title>Harbor UI artifacts" in gallery
        assert "demo scenario with &lt;markup&gt;" in gallery
        assert "shots/01-alpha.png" in gallery
        assert "&lt;two&gt;" in gallery
        missing = root / "missing"
        _write_missing_report(
            out_dir=missing,
            reason="capture failed: boom",
            artifact_name="ui-artifacts-pr1-run3",
            run_url="https://example.test/run/2",
            pr_number="1",
            head_sha="abc123",
            cli="/tmp/Harbor.App.Cli",
        )
        mcomment = (missing / "comment.md").read_text(encoding="utf-8")
        assert "UI artifacts: https://example.test/run/2 (missing: capture failed: boom)" in mcomment, mcomment
        assert "boom" in (missing / "summary.md").read_text(encoding="utf-8")
        assert "No scenarios captured" in (missing / "index.html").read_text(encoding="utf-8")
        payload = json.loads((missing / "results.json").read_text(encoding="utf-8"))
        assert payload["status"] == "missing"
    print("ui-artifacts self-test: ok")
    return 0


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Capture real-terminal UI artifacts and assertions")
    parser.add_argument("--cli", help="Path to Harbor.App.Cli executable or .dll")
    parser.add_argument("--out", help="Output directory for shots, logs, gallery and reports")
    parser.add_argument("--scenario", action="append", help="Run only this scenario id (repeatable)")
    parser.add_argument("--artifact-name", default="", help="Artifact name to announce in the comment/summary")
    parser.add_argument("--run-url", default="", help="Actions run URL to announce in the comment/summary")
    parser.add_argument("--pr-number", default="", help="PR number for metadata")
    parser.add_argument("--head-sha", default="", help="Commit SHA for metadata")
    parser.add_argument("--repo", default="", help="owner/name for metadata")
    parser.add_argument("--keep-work", action="store_true", help="Keep the temporary HOME/workspace tree")
    parser.add_argument("--verbose", action="store_true", help="Print Python tracebacks on failure")
    parser.add_argument("--self-test", action="store_true", help="Run the stdlib report/gallery self-test")
    parser.add_argument("--missing-report", action="store_true", help="Write a missing-verdict report without capturing")
    parser.add_argument("--reason", default="capture did not run", help="Reason for --missing-report")
    args = parser.parse_args(argv)

    if args.self_test:
        return _self_test()
    if args.missing_report:
        if not args.out:
            parser.error("--missing-report requires --out")
        _write_missing_report(
            out_dir=Path(args.out),
            reason=args.reason,
            artifact_name=args.artifact_name or "ui-artifacts-missing",
            run_url=args.run_url or "local:missing",
            pr_number=args.pr_number or "",
            head_sha=args.head_sha or "",
            cli=args.cli or "",
        )
        return 0
    if not args.cli or not args.out:
        parser.error("--cli and --out are required")
    return _run_scenarios(args)


if __name__ == "__main__":
    sys.exit(main())
