#!/usr/bin/env python3
"""Deterministic real-shell storyboards for the README demo GIFs.

Each scene drives the production CellForge screen stack through `harbor
ui-debug <scenario.json> --present` (the real W16 shell: welcome stage,
sidebar, context rail, tabs, composer, panels, palette, settings, overlays,
streaming markdown, tool cards and approval gates).  There is no LLM and no
API key in this path: the storyboard feeds the same real widgets and reducers
the interactive TUI uses with deterministic state events.

The script emits two artifacts:
  * a `ui-debug` scenario JSON consumed by the CLI's `--present` mode;
  * a frame schedule JSON consumed by `harbor-gates demo-repro normalize`,
    which owns the exact final GIF frame count and duration.

Time is synthetic.  Animation frames advance the host clock 33 ms and are
scheduled for one 30 fps GIF frame each; static screens are one painted frame
with a multi-frame schedule hold.  The present-mode wall-clock holds only make
sure VHS samples every painted screen; they never affect the GIF timing.
"""

from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
LOCK = ROOT / "demo" / "toolchain.lock"


def read_lock() -> dict[str, str]:
    values: dict[str, str] = {}
    for raw in LOCK.read_text(encoding="utf-8").splitlines():
        line = raw.strip()
        if not line or line.startswith("#") or "=" not in line:
            continue
        key, value = line.split("=", 1)
        value = value.strip()
        if len(value) >= 2 and value[0] == value[-1] and value[0] in "\"'":
            value = value[1:-1]
        values[key.strip()] = value.replace("\\$", "$")
    return values


LOCK_VALUES = read_lock()
FPS = int(LOCK_VALUES.get("GIF_FPS", "30"))
PLAYBACK_HOLD = int(LOCK_VALUES.get("DEMO_PLAYBACK_HOLD_MS", "220"))
MOTION_HOLD = int(LOCK_VALUES.get("DEMO_MOTION_HOLD_MS", "600"))
START_HOLD = int(LOCK_VALUES.get("DEMO_START_HOLD_MS", "5000"))
MAJOR_HOLD = 550

# 1620x940 at FontSize 17 / Padding 24 is exactly 140x40 terminal cells.
COLS = 140
ROWS = 40

# 2026-12-26T12:00:00Z, matching the ui-debug fixture clock so session ages
# read as stable relative labels instead of "now".
FIXED_NOW_MS = 1798286400000

WELCOME_SCENE = "bosun-night-watch"


class Story:
    def __init__(self, name: str, **scenario: object) -> None:
        self.name = name
        self.scenario = {
            "name": name,
            "cols": COLS,
            "rows": ROWS,
            "theme": "harbor-dark",
            "reducedMotion": False,
            "chrome": True,
            "sidebar": True,
            "tabs": True,
            "mascot": "off",
            "mascotCandidate": "portopus",
            "mascotStyle": "mix",
            "quips": "off",
            "quipLocale": "en",
            "welcome": False,
            "welcomeStage": False,
            "welcomeScene": "auto",
            "welcomeBackdrop": "swirl",
            "welcomeEffects": "full",
            "shellPreset": "",
            "contextWidth": 36,
            "contextCollapsed": False,
            "panelsPlacement": "dock",
            "provider": "demo",
            "model": "harbor-1",
            "agent": "code",
            "sessionId": "s1",
            "sessionTitle": "Refactor the parser",
            "contextWindow": 128000,
            "mascotTick": FIXED_NOW_MS,
            "steps": [],
        }
        self.scenario.update(scenario)
        self.steps: list[dict[str, object]] = self.scenario["steps"]  # type: ignore[assignment]
        self.holds: list[int] = []
        self._first = True

    def op(self, op: str, **fields: object) -> None:
        self.steps.append({"op": op, **{k: v for k, v in fields.items() if v is not None}})

    def frame(
        self,
        hold: int = 1,
        *,
        wall: int | None = None,
        redraw: bool = True,
    ) -> None:
        if redraw:
            self.op("redraw")
        step: dict[str, object] = {"op": "frame"}
        if self._first:
            step["ms"] = START_HOLD
            self._first = False
        elif wall is not None:
            step["ms"] = wall
        self.steps.append(step)
        self.holds.append(hold)

    def animate(
        self,
        count: int,
        *,
        tick_ms: int = 17,
        wall: int = MOTION_HOLD,
        hold: int = 1,
    ) -> None:
        for _ in range(count):
            self.op("tick", ms=tick_ms)
            self.frame(hold=hold, wall=wall)

    def type_text(
        self,
        text: str,
        *,
        wall: int = PLAYBACK_HOLD,
        hold: int = 1,
        frames_per_char: int = 1,
    ) -> None:
        for ch in text:
            self.op("text", text=ch)
            for _ in range(frames_per_char):
                self.frame(hold=hold, wall=wall)

    def stream_deltas(
        self,
        chunks: list[str],
        *,
        wall: int = PLAYBACK_HOLD,
        hold: int = 1,
    ) -> None:
        for chunk in chunks:
            self.op("delta", text=chunk)
            self.frame(hold=hold, wall=wall)

    def finish(self) -> dict[str, object]:
        self.scenario["steps"] = self.steps
        return self.scenario

    def schedule(self) -> dict[str, object]:
        return {"version": 1, "fps": FPS, "screens": self.holds}


def word_chunks(text: str, size: int = 4) -> list[str]:
    """Split markdown into small visible reveal chunks without cutting escapes."""
    out: list[str] = []
    for line in text.splitlines(keepends=True):
        if not line:
            continue
        # Keep short lines whole; long lines reveal a few characters at a time.
        if len(line) <= size:
            out.append(line)
            continue
        for i in range(0, len(line), size):
            out.append(line[i : i + size])
    return out


def seed_workspace(story: Story, *, messages: list[dict[str, object]], tabs: bool = True) -> None:
    """Populate the real shell with sessions, tabs, context usage and a turn."""
    story.op("demosessions")
    story.op("history", sessionId="s1", contextWindow=128000, messages=messages)
    if tabs:
        story.op("opentab", sessionId="s1", title="Refactor the parser", active=True)
        story.op("opentab", sessionId="s2", title="Settings categories", active=False, dirty=True)
        story.op("opentab", sessionId="s3", title="Docs cleanup", active=False)
    story.op("stepfinish", inputTokens=12_800, outputTokens=420, cacheRead=9_300, cacheWrite=900)
    story.op("stats", sessionId="s1", inputTokens=12_800, outputTokens=420, costUsd=0.0042, cacheRead=9_300, cacheWrite=900)


def grouped_palette_items() -> list[dict[str, str]]:
    panels = [
        ("file-tree", "File Tree", "file-tree · ○ closed", "Alt+1"),
        ("diff-preview", "Diff Preview", "diff-preview · ○ closed", "Alt+2"),
        ("diagnostics", "Diagnostics", "diagnostics · ○ closed", "Alt+3"),
        ("logs", "Logs", "logs · ○ closed", "Alt+4"),
        ("todo-list", "Todo List", "todo-list · ○ closed", "Alt+5"),
        ("tools", "Tools", "tools · ○ closed", "Alt+6"),
        ("subagents", "Subagents", "subagents · ○ closed", "Alt+7"),
        ("token-breakdown", "Token Breakdown", "token-breakdown · ○ closed", "Alt+8"),
        ("help", "Help", "help · ○ closed", "Alt+9"),
        ("terminal", "Terminal", "terminal · ○ closed", ""),
    ]
    workspace = [
        ("panels", "Panels", "list panels, toggle visible/hidden", ""),
        ("toggle-sidebar", "Toggle sidebar", "show or hide the sidebar", "Ctrl+B"),
        ("diagnostics", "Diagnostics view", "open the diagnostics panel", ""),
        ("plugins", "Plugins", "list installed plugins, toggle enable/disable", ""),
        ("permissions", "Permissions", "Inspect or edit permission rules", ""),
    ]
    app = [
        ("settings", "Settings", "open terminal UI settings", "Ctrl+,"),
        ("theme", "Theme", "cycle the terminal theme", ""),
        ("keybindings", "Keybindings", "show keyboard shortcuts", ""),
        ("about", "About", "version, install info, and updates", ""),
        ("help", "Help", "slash commands reference", "Ctrl+X h"),
        ("config", "Config", "view or change runtime configuration", ""),
        ("setup", "Setup", "interactive setup (provider, key, model, agent)", ""),
        ("renderer", "Renderer", "swap render backend live", ""),
        ("tui", "TUI", "set default TUI renderer", ""),
        ("storage", "Storage", "set session storage backend", ""),
        ("vim", "Toggle vim mode", "normal/insert editing layer", ""),
        ("exit", "Quit Harbor", "exit Harbor", "Ctrl+C ×2"),
    ]
    items: list[dict[str, str]] = []
    for group, rows in (("Panels", panels), ("Workspace", workspace), ("App", app)):
        for item_id, title, detail, shortcut in rows:
            items.append(
                {
                    "id": item_id,
                    "title": title,
                    "detail": detail,
                    "shortcut": shortcut,
                    "group": group,
                }
            )
    return items


# ---------------------------------------------------------------------------
# hero: welcome stage -> workspace shell -> typed prompt -> streamed markdown
# -> tool card -> approval gate -> resolved result -> settled shell.
# ---------------------------------------------------------------------------


def scene_hero() -> Story:
    story = Story(
        "hero",
        welcome=True,
        welcomeStage=True,
        welcomeScene=WELCOME_SCENE,
        mascot="3d",
        mascotCandidate="bosun-cat",
        shellPreset="left",
        contextWidth=36,
        contextCollapsed=False,
        sessionTitle="Refactor the parser",
    )
    story.op("demosessions")
    # Welcome frame: a real animated stage (scene, particles, water, mascot).
    story.frame(hold=45)
    story.animate(20, wall=MOTION_HOLD, hold=1)

    # Workspace: the welcome stage gives way to the W16 shell with sessions,
    # context sidebar, tabs and the existing conversation.
    story.op(
        "history",
        sessionId="s1",
        contextWindow=128000,
        messages=[
            {"role": "user", "text": "Refactor the parser and add tests.", "id": "u1"},
            {"role": "assistant", "text": "I will inspect the parser and its failing tests first.", "id": "a1"},
        ],
    )
    story.op("opentab", sessionId="s1", title="Refactor the parser", active=True)
    story.op("opentab", sessionId="s2", title="Settings categories", active=False, dirty=True)
    story.op("opentab", sessionId="s3", title="Docs cleanup", active=False)
    story.op("stepfinish", inputTokens=12_800, outputTokens=420, cacheRead=9_300, cacheWrite=900)
    story.op("stats", sessionId="s1", inputTokens=12_800, outputTokens=420, costUsd=0.0042, cacheRead=9_300, cacheWrite=900)
    story.frame(hold=24, wall=MAJOR_HOLD)

    # Type the prompt into the real composer, one character per frame; Enter
    # submits it into the conversation (the ui-debug router clears the draft).
    story.type_text("Show me the W16 shell", wall=PLAYBACK_HOLD)
    story.op("key", key="enter")
    story.op(
        "history",
        sessionId="s1",
        contextWindow=128000,
        messages=[
            {"role": "user", "text": "Refactor the parser and add tests.", "id": "u1"},
            {"role": "assistant", "text": "I will inspect the parser and its failing tests first.", "id": "a1"},
            {"role": "user", "text": "Show me the W16 shell", "id": "u2"},
        ],
    )
    story.frame(hold=18, wall=MAJOR_HOLD)

    # Streamed markdown response through the real timeline.
    story.op("startstream", sessionId="s1")
    reply = (
        "**W16 shell** — one screen, one focus model:\n\n"
        "- `Ctrl+P` workspace palette\n"
        "- panels, settings and overlays\n\n"
        "```text\n"
        "harbor --tui cellforge\n"
        "```\n\n"
        "Every surface shares the same typed event bus."
    )
    story.stream_deltas(word_chunks(reply, size=5), wall=PLAYBACK_HOLD)
    story.op("endstream")
    story.frame(hold=18, wall=MAJOR_HOLD)

    # Tool card: running spinner frames, then a unified diff result.
    story.op(
        "toolstart",
        id="tc-edit",
        tool="edit",
        args='{"path":"src/Harbor.Tui.CellForge/Chat/Widgets/ChatScreen.cs"}',
    )
    story.frame(hold=10, wall=MAJOR_HOLD)
    story.animate(6, tick_ms=120, wall=PLAYBACK_HOLD, hold=1)
    story.op(
        "toolend",
        id="tc-edit",
        output=(
            "--- a/src/Harbor.Tui.CellForge/Chat/Widgets/ChatScreen.cs\n"
            "+++ b/src/Harbor.Tui.CellForge/Chat/Widgets/ChatScreen.cs\n"
            "@@ -1,3 +1,4 @@\n"
            "+// W16 shell layout\n"
            " internal sealed class ChatScreen"
        ),
    )
    story.frame(hold=18, wall=MAJOR_HOLD)

    # Approval gate: bash request, held for reading, approved, then tool result.
    story.op(
        "approval",
        id="tc-bash",
        tool="bash",
        detail="dotnet test tests/Harbor.Tui.CellForge.Tests",
    )
    story.frame(hold=42, wall=MAJOR_HOLD)
    story.op("key", key="y")
    story.frame(hold=12, wall=PLAYBACK_HOLD)
    story.op("toolstart", id="tc-bash", tool="bash", args='{"command":"dotnet test tests/Harbor.Tui.CellForge.Tests"}')
    story.op("toolend", id="tc-bash", output="Passed!  - Failed: 0, Passed: 214, Skipped: 0")
    story.frame(hold=22, wall=MAJOR_HOLD)
    story.op("status", text="idle")
    story.op("mode", text="idle")
    story.frame(hold=54, wall=MAJOR_HOLD)
    return story


# ---------------------------------------------------------------------------
# markdown: real workspace shell with a docked Diff Preview panel while a rich
# markdown answer streams line by line (headings, list, code, table).
# ---------------------------------------------------------------------------


def scene_markdown() -> Story:
    story = Story(
        "markdown",
        shellPreset="left",
        contextWidth=36,
        contextCollapsed=False,
        panelsPlacement="dock",
        mascot="3d",
        mascotCandidate="bosun-cat",
        sessionTitle="Streaming markdown",
    )
    seed_workspace(
        story,
        messages=[
            {"role": "user", "text": "Show the agent loop as a markdown diagram.", "id": "u1"},
        ],
    )
    story.frame(hold=34, wall=MAJOR_HOLD)
    story.animate(5, tick_ms=120, wall=PLAYBACK_HOLD, hold=1)

    story.op("startstream", sessionId="s1")
    reply = (
        "## Agent loop\n\n"
        "1. Stream tokens from the provider\n"
        "2. Route tool calls through permissions\n"
        "3. Replay typed events into the view\n\n"
        "```text\n"
        "User → LLM → Tool → Result → LLM\n"
        "```\n\n"
        "| stage | event |\n"
        "| --- | --- |\n"
        "| stream | TextDelta |\n"
        "| tool | ToolExecution |\n\n"
        "The timeline virtualizes long sessions and keeps streaming markdown live."
    )
    story.stream_deltas(word_chunks(reply, size=3), wall=PLAYBACK_HOLD)
    story.op("endstream")
    story.frame(hold=20, wall=MAJOR_HOLD)

    # Dock the Diff Preview panel to show panels/dock while keeping chat.
    story.op("toolstart", id="diff-1", tool="edit", args='{"path":"src/Harbor.App.Cli/Demo/DemoCellForgeScreen.cs"}')
    story.op(
        "toolend",
        id="diff-1",
        output=(
            "--- a/src/Harbor.App.Cli/Demo/DemoCellForgeScreen.cs\n"
            "+++ b/src/Harbor.App.Cli/Demo/DemoCellForgeScreen.cs\n"
            "@@ -1,3 +1,4 @@\n"
            "+// real-shell storyboard playback\n"
            " internal sealed class DemoCellForgeScreen"
        ),
    )
    story.op("openpanel", name="diff-preview")
    story.frame(hold=30, wall=MAJOR_HOLD)
    story.op("resizepanel", name="diff-preview", delta=-8)
    story.frame(hold=10, wall=PLAYBACK_HOLD)
    story.op("resizepanel", name="diff-preview", delta=8)
    story.frame(hold=10, wall=PLAYBACK_HOLD)
    story.op("closepanel", name="diff-preview")
    story.frame(hold=22, wall=MAJOR_HOLD)
    story.op("status", text="idle")
    story.op("mode", text="idle")
    story.frame(hold=40, wall=MAJOR_HOLD)
    return story


# ---------------------------------------------------------------------------
# approval: real workspace shell, running bash tool card, permission gate,
# approve decision, test output, then a short streamed summary.
# ---------------------------------------------------------------------------


def scene_approval() -> Story:
    story = Story(
        "approval",
        shellPreset="left",
        contextWidth=36,
        contextCollapsed=False,
        mascot="3d",
        mascotCandidate="bosun-cat",
        sessionTitle="Run the CellForge test suite",
    )
    seed_workspace(
        story,
        messages=[
            {"role": "user", "text": "Run the CellForge test suite and report the result.", "id": "u1"},
        ],
    )
    story.frame(hold=30, wall=MAJOR_HOLD)

    story.op(
        "toolstart",
        id="tc-bash",
        tool="bash",
        args='{"command":"dotnet test tests/Harbor.Tui.CellForge.Tests"}',
    )
    story.frame(hold=14, wall=MAJOR_HOLD)
    story.animate(8, tick_ms=120, wall=PLAYBACK_HOLD, hold=1)

    story.op("approval", id="tc-bash", tool="bash", detail="dotnet test tests/Harbor.Tui.CellForge.Tests")
    story.frame(hold=46, wall=MAJOR_HOLD)
    story.op("key", key="y")
    story.frame(hold=14, wall=PLAYBACK_HOLD)
    story.op(
        "toolend",
        id="tc-bash",
        output="Passed!  - Failed: 0, Passed: 214, Skipped: 0, Total: 214",
    )
    story.frame(hold=20, wall=MAJOR_HOLD)

    story.op("startstream", sessionId="s1")
    story.stream_deltas(
        word_chunks("All 214 CellForge tests pass. The approval gate asked once for bash, then released the result.", size=4),
        wall=PLAYBACK_HOLD,
    )
    story.op("endstream")
    story.op("status", text="idle")
    story.op("mode", text="idle")
    story.frame(hold=48, wall=MAJOR_HOLD)
    return story


# ---------------------------------------------------------------------------
# plain: real shell showcase in the top-strip preset with tabs, grouped Ctrl+P
# palette, settings (Appearance/Panels), a full-page Diagnostics panel and the
# context breakdown + model picker overlays.
# ---------------------------------------------------------------------------


def scene_plain() -> Story:
    story = Story(
        "plain",
        shellPreset="top",
        contextWidth=36,
        contextCollapsed=False,
        panelsPlacement="page",
        mascot="3d",
        mascotCandidate="bosun-cat",
        sessionTitle="W16 shell tour",
    )
    seed_workspace(
        story,
        messages=[
            {"role": "user", "text": "Show the W16 shell: palette, settings, panels and overlays.", "id": "u1"},
            {"role": "assistant", "text": "Top strip with open tabs, context rail and the composer.", "id": "a1"},
        ],
    )
    story.op("status", text="idle")
    story.op("mode", text="idle")
    story.frame(hold=36, wall=MAJOR_HOLD)

    # Grouped Ctrl+P palette showing the filtered "settings" result. The query
    # is supplied at open time so the live palette stays up for its hold.
    story.op("openpalette", title="Commands", paletteItems=grouped_palette_items(), text="settings")
    story.frame(hold=30, wall=MAJOR_HOLD)
    story.op("key", key="escape")
    story.frame(hold=10, wall=PLAYBACK_HOLD)

    # Settings window: Appearance then Panels; close and return to the shell.
    story.op("opensettings")
    story.op("settingscategory", name="Appearance")
    story.frame(hold=34, wall=MAJOR_HOLD)
    story.op("settingscategory", name="Panels")
    story.frame(hold=34, wall=MAJOR_HOLD)
    story.op("key", key="escape")
    story.frame(hold=12, wall=PLAYBACK_HOLD)

    # Full-page Diagnostics panel with fixture diagnostics.
    story.op("diagnostics")
    story.op("openpanel", name="diagnostics")
    story.frame(hold=34, wall=MAJOR_HOLD)
    story.op("key", key="f")
    story.frame(hold=12, wall=PLAYBACK_HOLD)
    story.op("key", key="enter")
    story.frame(hold=18, wall=PLAYBACK_HOLD)
    story.op("key", key="escape")
    story.frame(hold=10, wall=PLAYBACK_HOLD)
    story.op("closepanel", name="diagnostics")
    story.frame(hold=12, wall=MAJOR_HOLD)

    # Context breakdown overlay, then the unified model picker.
    story.op("opencontext")
    story.frame(hold=28, wall=MAJOR_HOLD)
    story.op("key", key="escape")
    story.frame(hold=10, wall=PLAYBACK_HOLD)
    story.op("openmodelpicker", name="ready")
    story.frame(hold=28, wall=MAJOR_HOLD)
    story.op("key", key="down")
    story.frame(hold=8, wall=PLAYBACK_HOLD)
    story.op("key", key="escape")
    story.frame(hold=10, wall=PLAYBACK_HOLD)

    # Settle back on the top-strip workspace with tabs and context rail.
    story.op("status", text="idle")
    story.op("mode", text="idle")
    story.frame(hold=44, wall=MAJOR_HOLD)
    return story


SCENES = {
    "hero": scene_hero,
    "markdown": scene_markdown,
    "approval": scene_approval,
    "plain": scene_plain,
}


def build(scene: str, compat_installed: bool = False) -> Story:
    story = SCENES[scene]()
    if compat_installed:
        # The installed W16 preview binary predates the `redraw` op; a same-theme
        # step goes through ApplyTheme -> Store.DamageAll -> full-scan diff.
        converted: list[dict[str, object]] = []
        for step in story.steps:
            if step.get("op") == "redraw":
                converted.append({"op": "theme", "theme": "harbor-dark"})
            else:
                converted.append(step)
        story.steps[:] = converted
    return story


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--scene", required=True, choices=sorted(SCENES))
    parser.add_argument("--scenario", required=True)
    parser.add_argument("--schedule", required=True)
    parser.add_argument("--compat-installed", action="store_true")
    parser.add_argument(
        "--snapshots",
        help="Optional ui-debug JSONL from a dry render: coalesce consecutive identical frames and write the final schedule.",
    )
    args = parser.parse_args()

    story = build(args.scene, args.compat_installed)
    holds = story.holds
    if args.snapshots:
        coalesced: list[int] = []
        previous: str | None = None
        count = 0
        with Path(args.snapshots).open(encoding="utf-8") as handle:
            for index, line in enumerate(handle):
                if not line.strip():
                    continue
                snapshot = json.loads(line)
                cells = snapshot.get("cellGrid")
                if cells:
                    # Visual state only: foreground/weight changes on a blank
                    # cell are invisible in a terminal, so ignore them; keep
                    # the background, and underline/strike/reverse which do
                    # paint on blanks.
                    visual = []
                    for cell in cells:
                        rune = cell.get("rune", "")
                        attrs = cell.get("attrs", "")
                        reverse = "reverse" in attrs
                        fg = cell.get("fg")
                        bg = cell.get("bg")
                        blank = not rune.strip()
                        if blank:
                            visual.append(
                                (
                                    cell.get("x"),
                                    cell.get("y"),
                                    rune,
                                    cell.get("width"),
                                    fg if reverse else None,
                                    bg if not reverse else None,
                                    "".join(
                                        flag
                                        for flag in ("reverse", "underline", "strike")
                                        if flag in attrs
                                    ),
                                )
                            )
                        else:
                            visual.append(
                                (
                                    cell.get("x"),
                                    cell.get("y"),
                                    rune,
                                    cell.get("width"),
                                    fg,
                                    bg,
                                    attrs,
                                )
                            )
                    key = hashlib.sha256(
                        json.dumps(visual, separators=(",", ":")).encode("utf-8")
                    ).hexdigest()
                else:
                    grid = snapshot.get("grid")
                    if not grid:
                        raise SystemExit("storyboards: dry snapshots need cellGrid=true or grid=true")
                    key = hashlib.sha256("\n".join(grid).encode("utf-8")).hexdigest()
                if key == previous and coalesced:
                    coalesced[-1] += holds[index]
                else:
                    coalesced.append(holds[index])
                    previous = key
                count += 1
        if count != len(holds):
            raise SystemExit(
                f"storyboards: dry render produced {count} frames but the storyboard paints {len(holds)}"
            )
        holds = coalesced

    Path(args.scenario).write_text(json.dumps(story.finish(), indent=2) + "\n", encoding="utf-8")
    Path(args.schedule).write_text(
        json.dumps({"version": 1, "fps": FPS, "screens": holds}, indent=2) + "\n", encoding="utf-8"
    )
    total = sum(holds)
    print(f"storyboard {args.scene}: {len(holds)} screens, {total} frames @ {FPS} fps ({total / FPS:.2f}s)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
