#!/usr/bin/env bash
# demo/run-scene.sh — the scripted demo run every tape records.
#
#   demo/run-scene.sh <hero|markdown|approval|plain> [cellforge|ansi|plain]
#
# The README tapes drive the canonical CellForge renderer through the real W16
# shell storyboards prepared by demo/prepare-storyboards.sh:
#
#   assets/demo/storyboard/<scene>.json            ui-debug scenario (real shell)
#   assets/demo/storyboard/<scene>.schedule.json   exact GIF frame holds
#
# `harbor ui-debug <scenario> --present` paints the production screen stack
# (ChatScreen, LayoutTree, ScreenSession, UiStore, panel registry, overlays,
# settings, welcome stage) into the alternate screen. No LLM, network or API
# key is involved: the storyboard feeds deterministic state events into the
# same widgets the interactive TUI uses. Every *_API_KEY is still unset below
# so a regression into a live provider fails loudly instead of recording a
# model-dependent GIF.
#
# Determinism:
#   * synthetic time — every tick is a fixed 33 ms step in the scenario;
#   * no wall-clock, random id, environment CWD or stopwatch reaches a frame;
#   * frame pacing — the schedule owned by normalize gives the exact number of
#     GIF frames each visual screen is held; VHS only has to sample each
#     painted screen at least once (the wall-clock --hold does that);
#   * the first painted screen is held DEMO_START_HOLD_MS so the tape's
#     `Show` reveals the real shell, not the shell prompt that launched it.
#
# The legacy `--demo` line renderer remains available as
#   demo/run-scene.sh hero ansi
# and is used by no tape; the four README GIFs are real-shell CellForge
# recordings.
set -euo pipefail

REPO_ROOT="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
LOCK="$REPO_ROOT/demo/toolchain.lock"
CLI_REL="apps/Harbor.App.Cli/bin/Release/net11.0/Harbor.App.Cli"

die() { echo "run-scene: $*" >&2; exit 1; }

explain=false
args=()
for arg in "$@"; do
  if [[ "$arg" == "--explain" ]]; then explain=true; else args+=("$arg"); fi
done
set -- ${args[@]+"${args[@]}"}

scene="${1:-}"
tui="${2:-cellforge}"
[[ $# -gt 0 ]] && shift
[[ $# -gt 0 ]] && shift
extra=("$@")

case "$scene" in
  hero|markdown|approval|plain) ;;
  *)
    echo "Usage: run-scene.sh <hero|markdown|approval|plain> [cellforge|ansi|plain] [-- args]" >&2
    exit 2
    ;;
esac

[[ -f "$LOCK" ]] || die "missing $LOCK"
# shellcheck disable=SC1090
set -a; . "$LOCK"; set +a
chunk_delay="${DEMO_CHUNK_DELAY_MS:-0}"
playback_hold="${DEMO_PLAYBACK_HOLD_MS:-150}"
start_hold="${DEMO_START_HOLD_MS:-4000}"

cli="$REPO_ROOT/$CLI_REL"
[[ -x "$cli" ]] || die "$CLI_REL is missing — run: dotnet build apps/Harbor.App.Cli -c Release"

scenario="$REPO_ROOT/assets/demo/storyboard/$scene.json"
schedule="$REPO_ROOT/assets/demo/storyboard/$scene.schedule.json"

if [[ "$explain" == true ]]; then
  if [[ "$tui" == "cellforge" ]]; then
    printf 'assets/demo/storyboard/%s.json --present --hold %s --linger 90000\n' "$scene" "$playback_hold"
  else
    printf '%s --demo --scene %s --tui %s --chunk-delay %s' "$CLI_REL" "$scene" "$tui" "$chunk_delay"
    if [[ ${#extra[@]} -gt 0 ]]; then printf ' %s' "${extra[@]}"; fi
    printf '\n'
  fi
  exit 0
fi

# --- 1. strip credentials ---------------------------------------------------
while IFS= read -r name; do
  [[ -n "$name" ]] || continue
  unset "$name"
done < <(compgen -e | grep -E '_API_KEY$' || true)
unset ANTHROPIC_API_KEY OPENAI_API_KEY KILO_API_KEY OPENROUTER_API_KEY DEEPSEEK_API_KEY \
      GROQ_API_KEY MISTRAL_API_KEY XAI_API_KEY TOGETHER_API_KEY FIREWORKS_API_KEY \
      CEREBRAS_API_KEY DEMO_API_KEY

# --- 2. stable environment --------------------------------------------------
export TZ=UTC
export LANG=C.UTF-8
export LC_ALL=C.UTF-8
export TERM="${TERM:-xterm-256color}"
export HARBOR_DEMO=1
export HARBOR_LOGLEVEL="${HARBOR_LOGLEVEL:-Warning}"
export HARBOR_SKIP_ONBOARDING=1
export HARBOR_MASCOT=off
export PS1="${DEMO_PROMPT:-harbor-demo\$ }"
export TMPDIR="${TMPDIR:-/tmp}"
unset COLUMNS LINES

printf '\033[?25l' >/dev/tty 2>/dev/null || printf '\033[?25l'

if [[ "$tui" == "cellforge" ]]; then
  [[ -f "$scenario" ]] || die "missing $scenario — run: demo/prepare-storyboards.sh $scene"
  [[ -f "$schedule" ]] || die "missing $schedule — run: demo/prepare-storyboards.sh $scene"
  # Keep the final frame in the alternate screen well past the tape's trailing
  # Sleep: the restored shell prompt must never enter the recording. The hold
  # ends after the longest tape's Sleep, so VHS does not wait on the CLI.
  set +e
  "$cli" ui-debug "$scenario" --present --hold "$playback_hold" --linger "${DEMO_STORY_LINGER_MS:-30000}"
  status=$?
  set -e
  if [[ $status -ne 0 ]]; then
    echo "run-scene: storyboard $scene exited with status $status" >&2
    exit $status
  fi
  exit 0
fi

# --- legacy line renderer (not used by any README tape) --------------------
scrub() {
  sed -u -E \
    -e 's#/tmp/harbor-demo-[0-9a-f]{8,}#<demo-home>#g' \
    -e 's#scene complete in [0-9]+([.,][0-9]+)? ?s#scene complete in <t>#g'
}

pace() {
  local line
  while IFS= read -r line; do
    printf '%s\n' "$line"
    sleep "${DEMO_LINE_HOLD:-0.25}"
  done
}

set +e
if [[ -n "${DEMO_LINE_HOLD:-}" ]]; then
  "$cli" --demo --scene "$scene" --tui "$tui" --chunk-delay "$chunk_delay" "${extra[@]+"${extra[@]}"}" \
    | scrub | pace
else
  "$cli" --demo --scene "$scene" --tui "$tui" --chunk-delay "$chunk_delay" "${extra[@]+"${extra[@]}"}" \
    | scrub
fi
status=$?
set -e
if [[ $status -ne 0 ]]; then
  echo "run-scene: demo exited with status $status" >&2
  exit $status
fi
