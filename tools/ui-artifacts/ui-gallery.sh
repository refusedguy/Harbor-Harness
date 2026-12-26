#!/usr/bin/env bash
# One-command wrapper for the headless UI debug/gallery matrix.
# Usage: tools/ui-artifacts/ui-gallery.sh [--cli <harbor-binary>] [--out <dir>] [extra ui-debug args]
set -euo pipefail

CLI="${HARBOR_CLI:-harbor}"
OUT="${HARBOR_UI_GALLERY_OUT:-harbor-ui-debug}"

while [ "$#" -gt 0 ]; do
  case "$1" in
    --cli)
      if [ "$#" -lt 2 ]; then
        echo "ui-gallery: --cli needs a binary path" >&2
        exit 2
      fi
      CLI="$2"
      shift 2
      ;;
    --out)
      if [ "$#" -lt 2 ]; then
        echo "ui-gallery: --out needs a directory" >&2
        exit 2
      fi
      OUT="$2"
      shift 2
      ;;
    --help|-h)
      echo "Usage: tools/ui-artifacts/ui-gallery.sh [--cli <harbor-binary>] [--out <dir>] [extra ui-debug args]"
      echo "Runs: <cli> ui-debug --all --out <out> [extra]"
      exit 0
      ;;
    *)
      break
      ;;
  esac
done

exec "$CLI" ui-debug --all --out "$OUT" "$@"
