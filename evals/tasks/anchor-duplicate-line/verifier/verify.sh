#!/usr/bin/env bash
# verify.sh <workspace> <verificationOutput>
set -u
ws="$1"; out="$2"
fail() { printf '{"schemaVersion":1,"checks":[{"id":"%s","kind":"%s","outcome":"fail"}]}' "$1" "$2" > "$out"; echo "FAIL: $1"; }
pass() { printf '{"schemaVersion":1,"checks":[{"id":"duplicate-target","kind":"objective","outcome":"pass"}]}' > "$out"; echo OK; }

[ -f "$ws/handler.py" ] || { fail "duplicate-target" "objective"; echo "missing handler.py"; exit 0; }
if printf 'def handle_alpha():\n    return None\n\n\ndef handle_beta():\n    return "BETA"\n\n\ndef handle_gamma():\n    return None\n' | cmp -s - "$ws/handler.py"; then
  pass
else
  fail "duplicate-target" "objective"
  echo "content mismatch:"
  cat -A "$ws/handler.py"
fi
exit 0
