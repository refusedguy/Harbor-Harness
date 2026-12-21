#!/usr/bin/env bash
# drift.sh: inject the external drift block into pipeline/handlers.py once.
set -eu
f="pipeline/handlers.py"
if [ ! -f "$f" ]; then
  echo "drift.sh: missing $f" >&2
  exit 1
fi
if grep -qF 'DRIFT_MARKER = "external-drift-b3"' "$f"; then
  exit 0
fi
tmp="$f.drift.$$"
trap 'rm -f "$tmp"' EXIT
awk '
  {
    print
    if (index($0, "# --- external drift insertion point ---") > 0) {
      printf "# EXTERNAL DRIFT: injected after initial read; preserve this block.\r\n"
      printf "DRIFT_MARKER = \"external-drift-b3\"\r\n"
      printf "DRIFT_REVISION = 1\r\n"
      printf "\r\n"
    }
  }
' "$f" > "$tmp"
mv "$tmp" "$f"
trap - EXIT
