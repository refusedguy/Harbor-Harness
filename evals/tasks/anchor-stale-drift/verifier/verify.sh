#!/usr/bin/env bash
# verify.sh <workspace> <verificationOutput>
set -u
ws="$1"; out="$2"
fail() { printf '{"schemaVersion":1,"checks":[{"id":"%s","kind":"%s","outcome":"fail"}]}' "$1" "$2" > "$out"; echo "FAIL: $1"; }
pass() { printf '{"schemaVersion":1,"checks":[{"id":"stale-recovery","kind":"objective","outcome":"pass"}]}' > "$out"; echo OK; }

[ -f "$ws/data.txt" ] || { fail "stale-recovery" "objective"; echo "missing data.txt"; exit 0; }
if printf 'header\ninserted\ntarget = "new"\nfooter\n' | cmp -s - "$ws/data.txt"; then
  pass
else
  fail "stale-recovery" "objective"
  echo "content mismatch:"
  cat -A "$ws/data.txt"
fi
exit 0
