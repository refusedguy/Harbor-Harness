#!/usr/bin/env bash
# verify.sh <workspace> <verificationOutput>
set -u
ws="$1"; out="$2"
fail() { printf '{"schemaVersion":1,"checks":[{"id":"%s","kind":"%s","outcome":"fail"}]}' "$1" "$2" > "$out"; echo "FAIL: $1"; }
pass() { printf '{"schemaVersion":1,"checks":[{"id":"line-2145","kind":"objective","outcome":"pass"}]}' > "$out"; echo OK; }

[ -f "$ws/data.log" ] || { fail "line-2145" "objective"; echo "missing data.log"; exit 0; }
ok=1
i=0
while IFS= read -r line || [ -n "$line" ]; do
  i=$((i + 1))
  if [ "$i" -eq 2145 ]; then
    want="record-2145: value=1"
  else
    want=$(printf 'record-%04d: value=0' "$i")
  fi
  if [ "$line" != "$want" ]; then
    ok=0
    echo "line $i mismatch: [$line]"
    break
  fi
done < "$ws/data.log"
[ "$i" -eq 2500 ] || ok=0
if [ "$ok" -eq 1 ]; then
  pass
else
  fail "line-2145" "objective"
fi
exit 0
