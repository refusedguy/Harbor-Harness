#!/usr/bin/env bash
# Interactive UI artifact capture entry point.
#
# Starts an Xvfb display when one is not already running, then runs
# tools/ui-artifacts/ui_artifacts.py. All arguments pass through to the Python
# script; see --help and tools/ui-artifacts/README.md.
set -euo pipefail

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)"
PY_SCRIPT="$SCRIPT_DIR/ui_artifacts.py"

for arg in "$@"; do
  case "$arg" in
    -h|--help)
      cat <<'EOF'
Usage: tools/ui-artifacts/capture.sh --cli PATH --out DIR [options]

  --cli PATH          Harbor.App.Cli executable or .dll (run with dotnet exec)
  --out DIR           Output directory (shots/, logs/, index.html, comment.md, summary.md)
  --scenario ID       Run only this scenario id (repeatable)
  --artifact-name N   Artifact name shown in comment.md and summary.md
  --run-url URL       Actions run URL shown in comment.md and summary.md
  --pr-number N       PR number metadata
  --head-sha SHA      Commit SHA metadata
  --missing-report    Write a missing-verdict report without capturing
  --reason TEXT       Reason used with --missing-report
  --self-test         Run the stdlib report/gallery self-test
  --keep-work         Keep the temporary HOME/workspace tree
  --verbose           Print Python tracebacks on failure

Requires when capturing: python3, ghostty, xvfb-run, xdotool, tmux, and
ImageMagick `import`. The tool records the visible tmux grid for assertions
and screenshots the real Ghostty window.
EOF
      exit 0
      ;;
  esac
done

if ! command -v python3 >/dev/null 2>&1; then
  echo "capture.sh: python3 is required" >&2
  exit 1
fi

for arg in "$@"; do
  if [ "$arg" = "--self-test" ] || [ "$arg" = "--missing-report" ]; then
    exec python3 "$PY_SCRIPT" "$@"
  fi
done

if [ -z "${DISPLAY:-}" ] || [ "${UI_ARTIFACTS_UNDER_XVFB:-0}" != "1" ]; then
  if ! command -v xvfb-run >/dev/null 2>&1; then
    echo "capture.sh: xvfb-run is required (install xvfb or run inside an existing X display with UI_ARTIFACTS_UNDER_XVFB=1)" >&2
    exit 1
  fi
  export UI_ARTIFACTS_UNDER_XVFB=1
  exec xvfb-run -a -s "-screen 0 1600x1000x24" bash "$0" "$@"
fi

exec python3 "$PY_SCRIPT" "$@"
