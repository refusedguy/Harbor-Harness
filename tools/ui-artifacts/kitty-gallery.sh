#!/usr/bin/env bash
# Real Ghostty Kitty gallery capture wrapper.
#
# Starts an Xvfb display when one is not already running, then runs
# tools/ui-artifacts/kitty-gallery.py.
set -euo pipefail

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)"
PY_SCRIPT="$SCRIPT_DIR/kitty-gallery.py"

for arg in "$@"; do
  case "$arg" in
    -h|--help)
      cat <<'EOF'
Usage: tools/ui-artifacts/kitty-gallery.sh --cli PATH --out DIR [options]

  --cli PATH           Harbor.App.Cli executable or .dll (run with dotnet exec)
  --out DIR            Output directory (screenshots/, logs/, manifest.json, index.html)
  --shard-index N      Shard index (default 0)
  --shard-count N      Total shards (default 1)
  --scenario ID|GLOB   Limit to a scenario id/glob (repeatable; default all)
  --linger-ms MS       Hold the final frame for this long (default 1500)
  --self-test          Run the stdlib parser/gallery self-test
  --keep-work          Keep the temporary per-scenario HOME/workspace tree
  --verbose            Print Python tracebacks and per-scenario errors

Runs every selected `harbor ui-debug --scenario <id> --present` directly in
Ghostty under Xvfb (no tmux) and screenshots the real window.
EOF
      exit 0
      ;;
  esac
done

if ! command -v python3 >/dev/null 2>&1; then
  echo "kitty-gallery.sh: python3 is required" >&2
  exit 1
fi

for arg in "$@"; do
  if [ "$arg" = "--self-test" ]; then
    exec python3 "$PY_SCRIPT" "$@"
  fi
done

if [ -z "${DISPLAY:-}" ] || [ "${UI_ARTIFACTS_UNDER_XVFB:-0}" != "1" ]; then
  if ! command -v xvfb-run >/dev/null 2>&1; then
    echo "kitty-gallery.sh: xvfb-run is required (install xvfb or run inside an existing X display with UI_ARTIFACTS_UNDER_XVFB=1)" >&2
    exit 1
  fi
  export UI_ARTIFACTS_UNDER_XVFB=1
  exec xvfb-run -a -s "-screen 0 1920x1200x24" bash "$0" "$@"
fi

exec python3 "$PY_SCRIPT" "$@"
