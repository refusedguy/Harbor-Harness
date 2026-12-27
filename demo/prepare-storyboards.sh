#!/usr/bin/env bash
# demo/prepare-storyboards.sh — build the prepared real-shell storyboards and
# their coalesced GIF schedules into assets/demo/storyboard/ (scratch, ignored).
#
# Each scene is written as a ui-debug scenario. A dry headless render of that
# scenario gives the real screen grid for every painted frame; consecutive
# identical frames are collapsed into one scheduled screen (summing their frame
# holds) so the schedule describes exactly the visual screen sequence VHS
# captures. Recording itself then only runs the prepared scenario.
#
#   demo/prepare-storyboards.sh [--compat-installed] [hero markdown approval plain]
set -euo pipefail

REPO_ROOT="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$REPO_ROOT"

CLI="${HARBOR_DEMO_CLI:-$REPO_ROOT/apps/Harbor.App.Cli/bin/Release/net11.0/Harbor.App.Cli}"
OUT_DIR="${HARBOR_STORYBOARD_DIR:-$REPO_ROOT/assets/demo/storyboard}"
COMPAT=()
SCENES=()

for arg in "$@"; do
  case "$arg" in
    --compat-installed) COMPAT=(--compat-installed) ;;
    -h|--help) sed -n '2,13p' "${BASH_SOURCE[0]}"; exit 0 ;;
    -*) echo "prepare-storyboards: unknown option '$arg'" >&2; exit 2 ;;
    *) SCENES+=("$arg") ;;
  esac
done

if [[ ${#SCENES[@]} -eq 0 ]]; then
  SCENES=(hero markdown approval plain)
fi

[[ -x "$CLI" ]] || { echo "prepare-storyboards: CLI not found at $CLI — run: dotnet build apps/Harbor.App.Cli -c Release" >&2; exit 1; }
command -v python3 >/dev/null || { echo "prepare-storyboards: python3 is required" >&2; exit 1; }

mkdir -p "$OUT_DIR"
tmp="$(mktemp -d "${TMPDIR:-/tmp}/harbor-storyboards-XXXXXX")"
trap 'rm -rf "$tmp"' EXIT

for scene in "${SCENES[@]}"; do
  python3 demo/storyboards.py --scene "$scene" \
    --scenario "$OUT_DIR/$scene.json" \
    --schedule "$OUT_DIR/$scene.initial.json" \
    "${COMPAT[@]}"
  python3 - "$OUT_DIR/$scene.json" "$tmp/$scene.dry.json" <<'PY'
import json, sys
data = json.load(open(sys.argv[1], encoding="utf-8"))
data["cellGrid"] = True
data["grid"] = False
json.dump(data, open(sys.argv[2], "w", encoding="utf-8"))
PY
  HARBOR_LOGLEVEL=Warning "$CLI" ui-debug "$tmp/$scene.dry.json" \
    --output "$tmp/$scene.jsonl" >/dev/null 2>"$tmp/$scene.err" \
    || { echo "prepare-storyboards: dry render failed for $scene" >&2; cat "$tmp/$scene.err" >&2; exit 1; }
  python3 demo/storyboards.py --scene "$scene" \
    --scenario "$OUT_DIR/$scene.json" \
    --schedule "$OUT_DIR/$scene.schedule.json" \
    --snapshots "$tmp/$scene.jsonl" \
    "${COMPAT[@]}"
  rm -f "$OUT_DIR/$scene.initial.json"
done
echo "storyboards prepared in $OUT_DIR"
