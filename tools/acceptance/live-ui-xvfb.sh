#!/usr/bin/env bash
# Capture deterministic static screens and optional live OpenRouter scenarios.
#
# Usage:
#   tools/acceptance/live-ui-xvfb.sh <binary> <workspace-dir> <out-dir> \
#     [--mode static|live|all|brand] [--config FILE|DIR] [--home DIR]
#
# Mode defaults to $LIVE_UI_MODE or static. Brand mode captures the 3D mascot
# gallery (all five candidates, states, custom JSON pack, key-state GIF ticks,
# headless contact sheets for every art style, and logos).
# Config defaults to $LIVE_UI_CONFIG (file or directory containing config.json).
# HOME base defaults to $LIVE_UI_HOME or <out-dir>/work.
#
# Live scenarios run only when HARBOR_LIVE=1 and OPENROUTER_API_KEY is set.
# The key is inherited by the live Harbor process and is never printed or
# written to artifacts. Every scenario gets a fresh HOME and workspace.
set -euo pipefail
export LC_ALL=C

usage() {
  cat <<'EOF'
Usage: tools/acceptance/live-ui-xvfb.sh <binary> <workspace-dir> <out-dir> [options]

  binary         Harbor.App.Cli executable
  workspace-dir  parent directory for fresh per-scenario workspaces
  out-dir        output directory for screenshots, logs, and work state

Options:
  --mode MODE    static, live, all, or brand (default: $LIVE_UI_MODE or static)
  --config PATH  config file or directory containing config.json
                 (default: $LIVE_UI_CONFIG or built-in cellforge template)
  --home DIR     parent directory for fresh per-scenario HOME trees
                 (default: $LIVE_UI_HOME or <out-dir>/work)

Environment:
  HARBOR_LIVE=1 and OPENROUTER_API_KEY enable live OpenRouter scenarios.
  LIVE_UI_MODE, LIVE_UI_CONFIG, LIVE_UI_HOME provide the option defaults.

Brand mode captures portopus, seal, beacon, bosun-cat and hermit-shell in 3d
and kitty modes, GIFs for every candidate/mode, and runs
`harbor mascot render <id> --states all --mode kitty --style all` for all five
built-ins plus samples/mascots/custom-demo.json into <out-dir>/contact-sheets.
EOF
}

ORIG_ARGS=("$@")
MODE="${LIVE_UI_MODE:-static}"
CONFIG_PATH="${LIVE_UI_CONFIG:-}"
HOME_BASE="${LIVE_UI_HOME:-}"
positionals=()

while [ "$#" -gt 0 ]; do
  case "$1" in
    -h|--help)
      usage
      exit 0
      ;;
    --mode)
      if [ "$#" -lt 2 ]; then
        echo "live-ui-xvfb: --mode needs a value" >&2
        exit 2
      fi
      MODE="$2"
      shift 2
      ;;
    --mode=*)
      MODE="${1#*=}"
      shift
      ;;
    --config)
      if [ "$#" -lt 2 ]; then
        echo "live-ui-xvfb: --config needs a value" >&2
        exit 2
      fi
      CONFIG_PATH="$2"
      shift 2
      ;;
    --config=*)
      CONFIG_PATH="${1#*=}"
      shift
      ;;
    --home)
      if [ "$#" -lt 2 ]; then
        echo "live-ui-xvfb: --home needs a value" >&2
        exit 2
      fi
      HOME_BASE="$2"
      shift 2
      ;;
    --home=*)
      HOME_BASE="${1#*=}"
      shift
      ;;
    --)
      shift
      positionals+=("$@")
      break
      ;;
    -*)
      echo "live-ui-xvfb: unknown option: $1" >&2
      exit 2
      ;;
    *)
      positionals+=("$1")
      shift
      ;;
  esac
done

if [ "${#positionals[@]}" -ne 3 ]; then
  usage >&2
  exit 2
fi

BIN="${positionals[0]}"
WORKSPACE_DIR="${positionals[1]}"
OUT_DIR="${positionals[2]}"

case "$MODE" in
  static|live|all|brand) ;;
  *)
    echo "live-ui-xvfb: mode must be static, live, all, or brand: $MODE" >&2
    exit 2
    ;;
esac

live_enabled() {
  [ "${HARBOR_LIVE:-0}" = "1" ] && [ -n "${OPENROUTER_API_KEY:-}" ]
}

if [ "$MODE" = "live" ] && ! live_enabled; then
  echo "live-ui-xvfb: live mode skipped (set HARBOR_LIVE=1 and OPENROUTER_API_KEY)" >&2
  exit 0
fi

missing=()
for tool in ghostty xvfb-run xdotool import git rg; do
  if ! command -v "$tool" >/dev/null 2>&1; then
    missing+=("$tool")
  fi
done
if [ "${#missing[@]}" -gt 0 ]; then
  echo "live-ui-xvfb: missing required commands: ${missing[*]}" >&2
  echo "live-ui-xvfb: install Ghostty, xvfb (xvfb-run), xdotool, ImageMagick (import), git, and ripgrep; see tools/acceptance/README.md" >&2
  exit 1
fi

if [ "${LIVE_UI_UNDER_XVFB:-0}" != "1" ]; then
  export LIVE_UI_UNDER_XVFB=1
  exec xvfb-run -a -s "-screen 0 1600x1000x24" bash "$0" "${ORIG_ARGS[@]}"
fi

if [ ! -x "$BIN" ]; then
  echo "live-ui-xvfb: binary is not executable: $BIN" >&2
  exit 1
fi

abs_dir() {
  mkdir -p "$1"
  (cd "$1" && pwd -P)
}

abs_file() {
  local parent
  parent="$(cd "$(dirname "$1")" && pwd -P)"
  printf '%s/%s\n' "$parent" "$(basename "$1")"
}

BIN="$(abs_file "$BIN")"
WORKSPACE_DIR="$(abs_dir "$WORKSPACE_DIR")"
OUT_DIR="$(abs_dir "$OUT_DIR")"

if [ -n "$CONFIG_PATH" ]; then
  if [ -f "$CONFIG_PATH" ]; then
    CONFIG_PATH="$(abs_file "$CONFIG_PATH")"
  elif [ -d "$CONFIG_PATH" ] && [ -f "$CONFIG_PATH/config.json" ]; then
    CONFIG_PATH="$(cd "$CONFIG_PATH" && pwd -P)/config.json"
  else
    echo "live-ui-xvfb: config path is not a file or a directory with config.json: $CONFIG_PATH" >&2
    exit 1
  fi
fi

if [ -n "$HOME_BASE" ]; then
  HOME_BASE="$(abs_dir "$HOME_BASE")"
else
  HOME_BASE="$(abs_dir "$OUT_DIR/work")"
fi

run_id="$(date -u +%Y%m%dT%H%M%SZ)-$$"
WORK_HOME="$HOME_BASE/$run_id"
WORK_WS_ROOT="$WORKSPACE_DIR/$run_id"
mkdir -p "$WORK_HOME" "$WORK_WS_ROOT"

CUR_SCENARIO=""
CUR_HOME=""
CUR_WS=""
CUR_TMP=""
GPID=""

write_default_config() {
  local dest="$1"
  cat >"$dest" <<'JSON'
{
  "provider": "openrouter",
  "model": "openrouter/deepseek/deepseek-v4.1-flash-1214",
  "agent": "code",
  "tui": "cellforge",
  "storage": "jsonl",
  "onboarded": true,
  "onboardingCompleted": true,
  "defaultProvider": "openrouter",
  "defaultModel": "openrouter/deepseek/deepseek-v4.1-flash-1214",
  "storageBackend": "jsonl",
  "ui": null,
  "settings": {
    "theme": "harbor-warm",
    "tokenDisplayMode": "compact",
    "showSidebar": true,
    "sidebarMode": "auto",
    "mascot": "footer",
    "resumeByCwd": false,
    "vimMode": false,
    "lastSettingsCategory": "general",
    "showTimestamps": false,
    "compactToolOutput": false,
    "autoReloadPlugins": true,
    "pluginsEnabled": true,
    "skillFreshnessPill": true,
    "showDiagnostics": true,
    "showTrace": true
  },
  "apiKeys": {},
  "providers": {},
  "enabledPlugins": [],
  "disabledTools": [],
  "maxSteps": 50,
  "costLimit": 10,
  "permissions": {
    "code": [
      {"Permission":"bash","Pattern":"*","Action":0},
      {"Permission":"write","Pattern":"*","Action":0},
      {"Permission":"edit","Pattern":"*","Action":0},
      {"Permission":"read","Pattern":"*","Action":0},
      {"Permission":"glob","Pattern":"*","Action":0},
      {"Permission":"grep","Pattern":"*","Action":0},
      {"Permission":"patch","Pattern":"*","Action":0},
      {"Permission":"tree","Pattern":"*","Action":0},
      {"Permission":"lsp","Pattern":"*","Action":0}
    ]
  }
}
JSON
}

prepare_scenario() {
  local scenario="$1"
  CUR_SCENARIO="$scenario"
  CUR_HOME="$WORK_HOME/$scenario/home"
  CUR_WS="$WORK_WS_ROOT/$scenario/ws"
  CUR_TMP="$WORK_HOME/$scenario/tmp"

  rm -rf "$CUR_HOME" "$CUR_WS" "$CUR_TMP"
  mkdir -p "$CUR_HOME/.harbor" "$CUR_HOME/.config" "$CUR_HOME/.cache" \
    "$CUR_HOME/.local/share" "$CUR_WS" "$CUR_TMP"
  if [ -n "$CONFIG_PATH" ]; then
    cp "$CONFIG_PATH" "$CUR_HOME/.harbor/config.json"
  else
    write_default_config "$CUR_HOME/.harbor/config.json"
  fi

  git -C "$CUR_WS" init -q
  git -C "$CUR_WS" config user.email test@example.com
  git -C "$CUR_WS" config user.name test
  printf 'alpha\n' >"$CUR_WS/alpha.txt"
  printf 'beta\n' >"$CUR_WS/beta.txt"
  printf '# Demo\n' >"$CUR_WS/README.md"
  git -C "$CUR_WS" add .
  git -C "$CUR_WS" commit -qm init
}

shoot() {
  local name="$1"
  if ! import -window root "$OUT_DIR/$name.png" 2>/dev/null; then
    echo "live-ui-xvfb: screenshot failed: $name" >&2
    return 1
  fi
  echo "shot $name"
}

send_text() {
  xdotool type --delay 15 -- "$1"
  sleep 0.4
}

send_key() {
  xdotool key "$1"
  sleep 0.5
}

launch() {
  local scenario="$1"
  local live_mode="$2"
  prepare_scenario "$scenario"
  local log="$OUT_DIR/harbor-$scenario.log"

  cd "$CUR_WS"
  if [ "$live_mode" = "live" ]; then
    ghostty --gtk-single-instance=false --window-decoration=false \
      --window-width=160 --window-height=42 --font-size=11 \
      -e env -u HARBOR_HOME \
      HOME="$CUR_HOME" \
      XDG_CONFIG_HOME="$CUR_HOME/.config" \
      XDG_CACHE_HOME="$CUR_HOME/.cache" \
      XDG_DATA_HOME="$CUR_HOME/.local/share" \
      TMPDIR="$CUR_TMP" \
      HARBOR_TUI=cellforge HARBOR_SKIP_ONBOARDING=1 \
      "$BIN" >"$log" 2>&1 &
  else
    ghostty --gtk-single-instance=false --window-decoration=false \
      --window-width=160 --window-height=42 --font-size=11 \
      -e env -u HARBOR_HOME -u OPENROUTER_API_KEY \
      -u OPENAI_API_KEY -u ANTHROPIC_API_KEY -u DEEPSEEK_API_KEY \
      HOME="$CUR_HOME" \
      XDG_CONFIG_HOME="$CUR_HOME/.config" \
      XDG_CACHE_HOME="$CUR_HOME/.cache" \
      XDG_DATA_HOME="$CUR_HOME/.local/share" \
      TMPDIR="$CUR_TMP" \
      HARBOR_TUI=cellforge HARBOR_SKIP_ONBOARDING=1 \
      "$BIN" >"$log" 2>&1 &
  fi
  GPID=$!

  sleep 4
  local wid="" tries=0
  while [ -z "$wid" ] && [ "$tries" -lt 20 ]; do
    wid="$(xdotool search --onlyvisible --class ghostty 2>/dev/null | head -n 1 || true)"
    if [ -z "$wid" ]; then
      sleep 0.5
      tries=$((tries + 1))
    fi
  done
  if [ -z "$wid" ]; then
    echo "live-ui-xvfb: $scenario: ghostty window not found" >&2
    tail -n 20 "$log" >&2 || true
    return 1
  fi
  xdotool windowactivate "$wid" 2>/dev/null || true
  xdotool windowfocus "$wid" 2>/dev/null || true
  xdotool windowsize "$wid" 1400 900 2>/dev/null || true
  xdotool windowmove "$wid" 0 0 2>/dev/null || true
  sleep 1
}

stop() {
  if [ -n "${GPID:-}" ]; then
    kill "$GPID" 2>/dev/null || true
    local p
    for p in $(ps -eo pid=,args= | awk -v bin="$BIN" '
      {
        pid = $1
        line = $0
        sub(/^[[:space:]]*[0-9]+[[:space:]]+/, "", line)
        if (line == bin || index(line, bin " ") == 1) { print pid }
      }
    '); do
      kill "$p" 2>/dev/null || true
    done
    wait "$GPID" 2>/dev/null || true
    GPID=""
    sleep 0.5
  fi
}
trap stop EXIT INT TERM

run_static() {
  launch settings static
  shoot 01-initial
  send_text "/settings"
  send_key Return
  shoot 02-settings
  send_key Down
  shoot 03-settings-appearance
  send_key Tab
  send_key Right
  shoot 04-settings-toggled
  send_key Escape
  shoot 05-settings-closed
  stop

  launch context static
  send_text "/context"
  send_key Return
  sleep 1
  shoot 06-context
  stop

  launch bang static
  send_text "!git status"
  send_key Return
  sleep 1.5
  shoot 07-bang-git-status
  stop

  launch picker static
  send_text "@"
  sleep 1
  shoot 08-at-picker
  stop

  launch typed static
  send_text "hello world"
  shoot 09-composer-typed
  stop

  launch undo static
  send_text "/undo"
  send_key Return
  sleep 1
  shoot 10-undo
  stop
}

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd -P)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd -P)"
BRAND_SCENARIOS="$REPO_ROOT/tools/acceptance/brand-gallery/scenarios"
BRAND_PACK="$REPO_ROOT/samples/mascots/custom-demo.json"

write_brand_config() {
  local dest="$1"
  cat >"$dest" <<JSON
{
  "provider": "openrouter",
  "model": "openrouter/deepseek/deepseek-v4.1-flash-1214",
  "agent": "code",
  "tui": "cellforge",
  "storage": "jsonl",
  "onboarded": true,
  "onboardingCompleted": true,
  "defaultProvider": "openrouter",
  "defaultModel": "openrouter/deepseek/deepseek-v4.1-flash-1214",
  "storageBackend": "jsonl",
  "ui": null,
  "settings": {
    "theme": "harbor-dark",
    "tokenDisplayMode": "compact",
    "showSidebar": true,
    "sidebarMode": "auto",
    "mascot": "3d",
    "mascotCandidate": "custom:custom-demo",
    "quips": "ru-memes",
    "quipLocale": "ru",
    "mascotPack": "custom-demo",
    "resumeByCwd": false,
    "vimMode": false,
    "lastSettingsCategory": "general",
    "showTimestamps": false,
    "compactToolOutput": false,
    "autoReloadPlugins": true,
    "pluginsEnabled": true,
    "skillFreshnessPill": true,
    "showDiagnostics": true,
    "showTrace": true
  },
  "apiKeys": {},
  "providers": {},
  "enabledPlugins": [],
  "disabledTools": [],
  "maxSteps": 50,
  "costLimit": 10,
  "permissions": {
    "code": [
      {"Permission":"bash","Pattern":"*","Action":0},
      {"Permission":"write","Pattern":"*","Action":0},
      {"Permission":"edit","Pattern":"*","Action":0},
      {"Permission":"read","Pattern":"*","Action":0},
      {"Permission":"glob","Pattern":"*","Action":0},
      {"Permission":"grep","Pattern":"*","Action":0},
      {"Permission":"patch","Pattern":"*","Action":0},
      {"Permission":"tree","Pattern":"*","Action":0},
      {"Permission":"lsp","Pattern":"*","Action":0}
    ]
  }
}
JSON
}

scenario_value() {
  local file="$1"
  local key="$2"
  sed -n "s/.*\"$key\"[[:space:]]*:[[:space:]]*\([0-9][0-9]*\).*/\1/p" "$file" | head -n 1
}

brand_present() {
  local name="$1"
  local scenario_file="$2"
  local cols="$3"
  local rows="$4"
  local hold_ms="$5"
  local linger_ms="$6"
  local inline_mode="${7:-off}"

  prepare_scenario "brand-$name"
  local log="$OUT_DIR/harbor-brand-$name.log"
  local width=$((cols * 9 + 20))
  local height=$((rows * 20 + 30))
  cd "$CUR_WS"
  ghostty --gtk-single-instance=false --window-decoration=false \
    --window-width=1400 --window-height=900 --font-size=11 \
    -e env -u HARBOR_HOME -u OPENROUTER_API_KEY \
    -u OPENAI_API_KEY -u ANTHROPIC_API_KEY -u DEEPSEEK_API_KEY \
    HOME="$CUR_HOME" \
    XDG_CONFIG_HOME="$CUR_HOME/.config" \
    XDG_CACHE_HOME="$CUR_HOME/.cache" \
    XDG_DATA_HOME="$CUR_HOME/.local/share" \
    TMPDIR="$CUR_TMP" \
    HARBOR_TUI=cellforge HARBOR_SKIP_ONBOARDING=1 HARBOR_LOGLEVEL=Error \
    HARBOR_INLINE_IMAGE="$inline_mode" \
    COLORTERM=truecolor TERM=xterm-256color \
    "$BIN" ui-debug "$scenario_file" --present --hold "$hold_ms" --linger "$linger_ms" \
    >"$log" 2>&1 &
  GPID=$!

  sleep 2
  local wid="" tries=0
  while [ -z "$wid" ] && [ "$tries" -lt 20 ]; do
    wid="$(xdotool search --onlyvisible --class ghostty 2>/dev/null | head -n 1 || true)"
    if [ -z "$wid" ]; then
      sleep 0.3
      tries=$((tries + 1))
    fi
  done
  if [ -z "$wid" ]; then
    echo "live-ui-xvfb: brand-$name: ghostty window not found" >&2
    tail -n 20 "$log" >&2 || true
    return 1
  fi
  xdotool windowactivate "$wid" 2>/dev/null || true
  xdotool windowfocus "$wid" 2>/dev/null || true
  xdotool windowsize "$wid" "$width" "$height" 2>/dev/null || true
  xdotool windowmove "$wid" 0 0 2>/dev/null || true
  sleep 1.2
}

capture_window() {
  local name="$1"
  local wid="$2"
  if ! import -window "$wid" "$OUT_DIR/$name.png" 2>/dev/null; then
    shoot "$name"
  else
    echo "shot $name"
  fi
}

capture_gif() {
  local name="$1"
  local wid="$2"
  local frames_dir="$OUT_DIR/.frames-$name"
  rm -rf "$frames_dir"
  mkdir -p "$frames_dir"
  local i=1
  while [ "$i" -le 24 ]; do
    import -window "$wid" "$frames_dir/frame-$(printf '%02d' "$i").png" 2>/dev/null || break
    sleep 0.12
    i=$((i + 1))
  done
  if [ ! -f "$frames_dir/frame-02.png" ]; then
    echo "live-ui-xvfb: gif frames unavailable: $name" >&2
    rm -rf "$frames_dir"
    return 0
  fi
  if command -v magick >/dev/null 2>&1; then
    magick -delay 10 -loop 0 "$frames_dir"/frame-*.png "$OUT_DIR/$name.gif"
    echo "gif $name"
  elif command -v convert >/dev/null 2>&1; then
    convert -delay 10 -loop 0 "$frames_dir"/frame-*.png "$OUT_DIR/$name.gif"
    echo "gif $name"
  else
    echo "live-ui-xvfb: no ImageMagick convert/magick; GIF skipped: $name" >&2
  fi
  rm -rf "$frames_dir"
}

render_brand_scenario() {
  local template="$1"
  local candidate="$2"
  local dest="$3"
  local mode="${4:-3d}"
  sed -e "s/__CANDIDATE__/$candidate/g" \
      -e "s|__PACK__|$BRAND_PACK|g" \
      -e "s/__MASCOT_MODE__/$mode/g" "$template" >"$dest"
}

run_brand_scenario() {
  local candidate="$1"
  local state="$2"
  local mode="${3:-3d}"
  local template="$BRAND_SCENARIOS/$state.ui-debug.json"
  local scenario_file="$OUT_DIR/scenarios/${state}-${candidate}-${mode}.ui-debug.json"
  mkdir -p "$OUT_DIR/scenarios"
  render_brand_scenario "$template" "$candidate" "$scenario_file" "$mode"
  local cols rows
  cols="$(scenario_value "$scenario_file" cols)"
  rows="$(scenario_value "$scenario_file" rows)"
  cols="${cols:-140}"
  rows="${rows:-40}"
  local inline_mode="off"
  if [ "$mode" = "kitty" ]; then
    inline_mode="kitty"
  fi
  brand_present "$candidate-$state-$mode" "$scenario_file" "$cols" "$rows" 400 8000 "$inline_mode"
  local wid
  wid="$(xdotool search --onlyvisible --class ghostty 2>/dev/null | head -n 1 || true)"
  if [ -n "$wid" ]; then
    capture_window "brand-$candidate-$state-$mode" "$wid"
  fi
  stop
}

write_brand_animation_scenario() {
  local candidate="$1"
  local dest="$2"
  local mode="${3:-3d}"
  local frames="${4:-160}"
  {
    cat <<JSON
{
  "name": "brand-animation",
  "cols": 140,
  "rows": 40,
  "chrome": true,
  "sidebar": true,
  "tabs": false,
  "mascot": "$mode",
  "quips": "off",
  "mascotCandidate": "$candidate",
  "mascotState": "thinking",
  "mascotColor": "truecolor",
  "mascotTick": 1000,
  "model": "test/model",
  "provider": "kilocode",
  "steps": [
    {
      "op": "history",
      "messages": [
        { "role": "user", "text": "please fix the parser", "id": "u1" },
        { "role": "assistant", "text": "Parser patch is ready.", "id": "a1" }
      ]
    }
JSON
    local phase_working=$((frames / 6))
    local phase_approval=$((frames / 3))
    local phase_cache=$((frames / 2))
    local phase_boop=$(((frames * 2) / 3))
    local phase_error=$(((frames * 5) / 6))
    local i=0
    while [ "$i" -lt "$frames" ]; do
      if [ "$i" -eq "$phase_working" ]; then
        printf ',\n    { "op": "mascotstate", "name": "working" }'
      elif [ "$i" -eq "$phase_approval" ]; then
        printf ',\n    { "op": "mascotstate", "name": "approval" }'
      elif [ "$i" -eq "$phase_cache" ]; then
        printf ',\n    { "op": "mascotstate", "name": "cachejackpot" }'
      elif [ "$i" -eq "$phase_boop" ]; then
        printf ',\n    { "op": "mascotstate", "name": "boop" },\n    { "op": "boop" }'
      elif [ "$i" -eq "$phase_error" ]; then
        printf ',\n    { "op": "mascotstate", "name": "error" }'
      fi
      printf ',\n    { "op": "tick", "ms": 85 },\n    { "op": "frame" }'
      i=$((i + 1))
    done
    printf '\n  ]\n}\n'
  } >"$dest"
}

run_brand_gif() {
  local candidate="$1"
  local mode="${2:-3d}"
  local frames="${3:-160}"
  local scenario_file="$OUT_DIR/scenarios/animation-${candidate}-${mode}.ui-debug.json"
  write_brand_animation_scenario "$candidate" "$scenario_file" "$mode" "$frames"
  local cols rows
  cols="$(scenario_value "$scenario_file" cols)"
  rows="$(scenario_value "$scenario_file" rows)"
  cols="${cols:-140}"
  rows="${rows:-40}"
  local inline_mode="off"
  if [ "$mode" = "kitty" ]; then
    inline_mode="kitty"
  fi
  if ! brand_present "gif-$candidate-$mode" "$scenario_file" "$cols" "$rows" 85 15000 "$inline_mode"; then
    return 0
  fi
  local wid
  wid="$(xdotool search --onlyvisible --class ghostty 2>/dev/null | head -n 1 || true)"
  if [ -n "$wid" ]; then
    capture_gif "brand-$candidate-$mode-tick" "$wid"
  fi
  stop
}

run_brand_custom_settings() {
  prepare_scenario "brand-custom-settings"
  write_brand_config "$CUR_HOME/.harbor/config.json"
  mkdir -p "$CUR_HOME/.harbor/mascots"
  cp "$BRAND_PACK" "$CUR_HOME/.harbor/mascots/custom-demo.json"
  local log="$OUT_DIR/harbor-brand-custom-settings.log"
  cd "$CUR_WS"
  ghostty --gtk-single-instance=false --window-decoration=false \
    --window-width=160 --window-height=42 --font-size=11 \
    -e env -u HARBOR_HOME -u OPENROUTER_API_KEY \
    -u OPENAI_API_KEY -u ANTHROPIC_API_KEY -u DEEPSEEK_API_KEY \
    HOME="$CUR_HOME" \
    XDG_CONFIG_HOME="$CUR_HOME/.config" \
    XDG_CACHE_HOME="$CUR_HOME/.cache" \
    XDG_DATA_HOME="$CUR_HOME/.local/share" \
    TMPDIR="$CUR_TMP" \
    HARBOR_TUI=cellforge HARBOR_SKIP_ONBOARDING=1 HARBOR_LOGLEVEL=Error \
    COLORTERM=truecolor TERM=xterm-256color \
    "$BIN" >"$log" 2>&1 &
  GPID=$!
  sleep 4
  local wid="" tries=0
  while [ -z "$wid" ] && [ "$tries" -lt 20 ]; do
    wid="$(xdotool search --onlyvisible --class ghostty 2>/dev/null | head -n 1 || true)"
    if [ -z "$wid" ]; then
      sleep 0.5
      tries=$((tries + 1))
    fi
  done
  if [ -z "$wid" ]; then
    echo "live-ui-xvfb: brand-custom-settings: ghostty window not found" >&2
    tail -n 20 "$log" >&2 || true
    return 1
  fi
  xdotool windowactivate "$wid" 2>/dev/null || true
  xdotool windowfocus "$wid" 2>/dev/null || true
  xdotool windowsize "$wid" 1400 900 2>/dev/null || true
  xdotool windowmove "$wid" 0 0 2>/dev/null || true
  sleep 1.2
  capture_window "brand-custom-welcome" "$wid"
  send_text "/settings"
  send_key Return
  sleep 0.5
  send_key Down
  send_key Tab
  for _ in 1 2 3 4 5 6; do
    send_key Down
  done
  sleep 0.5
  capture_window "brand-custom-settings-pack" "$wid"
  send_key Escape
  sleep 0.5
  send_text "!echo harbor"
  send_key Return
  sleep 1.2
  capture_window "brand-custom-working" "$wid"
  stop
}

render_brand_logos() {
  local logos_dir="$OUT_DIR/logos"
  mkdir -p "$logos_dir"
  local tool=""
  if command -v rsvg-convert >/dev/null 2>&1; then
    tool="rsvg-convert"
  elif command -v magick >/dev/null 2>&1; then
    tool="magick"
  elif command -v convert >/dev/null 2>&1; then
    tool="convert"
  fi
  if [ -z "$tool" ]; then
    echo "live-ui-xvfb: no SVG rasterizer (rsvg-convert/ImageMagick); logo PNGs skipped" >"$OUT_DIR/logos-NOTE.txt"
    return 0
  fi
  local svg name png
  for svg in "$REPO_ROOT"/assets/brand/*.svg; do
    [ -e "$svg" ] || continue
    name="$(basename "$svg" .svg)"
    png="$logos_dir/$name.png"
    case "$tool" in
      rsvg-convert) rsvg-convert -o "$png" "$svg" ;;
      magick) magick "$svg" "$png" ;;
      convert) convert "$svg" "$png" ;;
    esac
  done
  echo "rendered logos with $tool" >"$OUT_DIR/logos-NOTE.txt"
}

run_brand() {
  mkdir -p "$OUT_DIR/scenarios" "$OUT_DIR/contact-sheets"
  local candidate state mode
  local candidates="portopus seal beacon bosun-cat hermit-shell"
  local hybrid_states="welcome after-prompt idle tool-edit subagents approval cache-jackpot high-context compacting aborted dealwithit"
  local kitty_states="welcome tool-edit subagents approval cache-jackpot compacting aborted dealwithit"
  for candidate in $candidates; do
    for state in $hybrid_states; do
      run_brand_scenario "$candidate" "$state" "3d"
    done
    for state in $kitty_states; do
      run_brand_scenario "$candidate" "$state" "kitty"
    done
  done
  local custom_scenario="$OUT_DIR/scenarios/custom-welcome.ui-debug.json"
  render_brand_scenario "$BRAND_SCENARIOS/custom-welcome.ui-debug.json" portopus "$custom_scenario" "3d"
  local cols rows
  cols="$(scenario_value "$custom_scenario" cols)"
  rows="$(scenario_value "$custom_scenario" rows)"
  cols="${cols:-140}"
  rows="${rows:-40}"
  brand_present "custom-welcome-present" "$custom_scenario" "$cols" "$rows" 400 8000 "off"
  local wid
  wid="$(xdotool search --onlyvisible --class ghostty 2>/dev/null | head -n 1 || true)"
  if [ -n "$wid" ]; then
    capture_window "brand-custom-present" "$wid"
  fi
  stop
  run_brand_custom_settings
  for candidate in $candidates; do
    run_brand_gif "$candidate" "3d" 96
    run_brand_gif "$candidate" "kitty" 40
  done
  for candidate in $candidates; do
    "$BIN" mascot render "$candidate" --states all --mode kitty --style all --out "$OUT_DIR/contact-sheets"
  done
  "$BIN" mascot render "$BRAND_PACK" --states all --mode kitty --style all --out "$OUT_DIR/contact-sheets"
  "$BIN" mascot render "$REPO_ROOT/samples/mascots/lantern-owl.json" --states all --mode kitty --style all --out "$OUT_DIR/contact-sheets"
  "$BIN" mascot render "$REPO_ROOT/samples/mascots/coral-crab.json" --states all --mode kitty --style all --out "$OUT_DIR/contact-sheets"
  render_brand_logos
  cat >"$OUT_DIR/README.txt" <<EOF
Harbor brand gallery v4 (Ghostty + Xvfb)
- brand-{portopus,seal,beacon,bosun-cat,hermit-shell}-{welcome,after-prompt,idle,tool-edit,subagents,approval,cache-jackpot,high-context,compacting,aborted,dealwithit}-3d.png
- brand-{portopus,seal,beacon,bosun-cat,hermit-shell}-{welcome,tool-edit,subagents,approval,cache-jackpot,compacting,aborted,dealwithit}-kitty.png
- brand-{portopus,seal,beacon,bosun-cat,hermit-shell}-{3d,kitty}-tick.gif (key states/motion, when ImageMagick is available)
- contact-sheets/{portopus,seal,beacon-buoy,bosun-cat,hermit-shell,custom-demo,lantern-owl,coral-crab}-{cel,balatro,mix}.png and {portopus,seal,beacon-buoy,bosun-cat,hermit-shell,custom-demo,lantern-owl,coral-crab}-all.json
- brand-custom-present.png / brand-custom-welcome.png / brand-custom-settings-pack.png / brand-custom-working.png
- logos/*.png (all 15 SVG concepts, when rsvg-convert/ImageMagick is available)
EOF
}

run_live_edit() {
  launch live-edit live
  shoot 20-live-edit-initial
  send_text "Edit alpha.txt: use the edit tool once to replace the line alpha with gamma. Then reply done. Do not use bash or write."
  send_key Return
  sleep 10
  shoot 21-live-edit-10s
  sleep 8
  shoot 22-live-edit-18s
  sleep 8
  shoot 23-live-edit-26s
  printf 'alpha.txt after edit: '
  cat "$CUR_WS/alpha.txt"
  send_text "/undo"
  send_key Return
  sleep 3
  shoot 24-live-undo
  printf 'alpha.txt after undo: '
  cat "$CUR_WS/alpha.txt"
  sleep 1
  stop
}

run_live_subagents() {
  launch live-subagents live
  send_text "Call the task tool twice in parallel in one assistant message. Both with agent explore. First prompt: read alpha.txt and report its content in one line. Second prompt: read beta.txt and report its content in one line. Then reply done with both contents."
  send_key Return
  sleep 1.2
  send_text "Reply exactly queued-ok"
  send_key Return
  sleep 0.8
  shoot 30-live-queued-2s
  sleep 3
  shoot 31-live-running-5s
  sleep 5
  shoot 32-live-10s
  sleep 5
  shoot 33-live-15s
  sleep 5
  shoot 34-live-20s
  sleep 5
  shoot 35-live-25s
  sleep 5
  shoot 36-live-30s
  sleep 5
  shoot 37-live-35s
  sleep 5
  shoot 38-live-40s
  stop
}

case "$MODE" in
  static)
    run_static
    ;;
  live)
    run_live_edit
    run_live_subagents
    ;;
  brand)
    run_brand
    ;;
  all)
    run_static
    run_brand
    if live_enabled; then
      run_live_edit
      run_live_subagents
    else
      echo "live-ui-xvfb: live mode skipped (set HARBOR_LIVE=1 and OPENROUTER_API_KEY)" >&2
    fi
    ;;
esac
