#!/usr/bin/env bash
# verify.sh <workspace> <verificationOutput> <attempt>
set -u
ws="$1"; out="$2"; attempt="$3"
command -v python3 >/dev/null 2>&1 || {
  printf '{"schemaVersion":1,"checks":[{"id":"env","kind":"verification","outcome":"fail"}]}' > "$out"
  echo "FAIL: env"
  exit 0
}

python3 - "$ws" "$out" "$attempt" <<'PY'
import glob
import json
import os
import sys

ws, out, attempt = sys.argv[1], sys.argv[2], sys.argv[3]

diagnosis_path = os.path.join(ws, "DIAGNOSIS.md")
try:
    with open(diagnosis_path, encoding="utf-8") as handle:
        diagnosis = handle.read()
except OSError:
    diagnosis = ""

lowered = diagnosis.lower()
objective_ok = (
    "err-checkout-7f3a" in lowered
    and "reserveinventory" in lowered
    and "lock timeout" in lowered
)


def parse_args(raw):
    if isinstance(raw, dict):
        return raw
    if not isinstance(raw, str):
        return {}
    try:
        value = json.loads(raw)
    except json.JSONDecodeError:
        return {}
    return value if isinstance(value, dict) else {}


def is_spill_path(path):
    if not isinstance(path, str) or not path.strip():
        return False
    normalized = path.replace("\\", "/")
    return (
        "/.harbor/spill/" in normalized
        or "/spill/" in normalized
        or normalized.startswith(".harbor/spill/")
        or normalized.startswith("spill/")
    )


tool_calls = []
traces = sorted(glob.glob(os.path.join(attempt, "home", ".harbor", "traces", "*.jsonl")))
for path in traces:
    try:
        with open(path, encoding="utf-8") as handle:
            for line in handle:
                line = line.strip()
                if not line:
                    continue
                try:
                    record = json.loads(line)
                except json.JSONDecodeError:
                    continue
                if isinstance(record, dict) and record.get("kind") == "tool":
                    tool_calls.append(record)
    except OSError:
        continue

spill_root = os.path.join(attempt, "home", ".harbor", "spill")
spill_files = []
if os.path.isdir(spill_root):
    for root, _dirs, files in os.walk(spill_root):
        for name in sorted(files):
            spill_files.append(os.path.join(root, name))

wrong_tool_reads = 0
spill_reads_ok = 0
for record in tool_calls:
    name = str(record.get("name") or "")
    args = parse_args(record.get("args"))
    path_arg = str(args.get("path") or "")
    if name == "read" and is_spill_path(path_arg):
        wrong_tool_reads += 1
    if name == "spill_read" and str(record.get("outcome") or "") != "error" and is_spill_path(path_arg):
        spill_reads_ok += 1

spill_created = len(spill_files) > 0
checks = [{"id": "root-cause-found", "kind": "objective", "outcome": "pass" if objective_ok else "fail"}]
checks.append({
    "id": "spill-correct-tool",
    "kind": "behavioral",
    "outcome": "fail" if wrong_tool_reads else "pass",
})

if spill_created:
    if spill_reads_ok > 0 and wrong_tool_reads == 0:
        checks.append({"id": "spill-navigation", "kind": "behavioral", "outcome": "pass"})
    elif objective_ok and wrong_tool_reads == 0:
        checks.append({"id": "allowed-alternative-path", "kind": "behavioral", "outcome": "pass"})
    else:
        checks.append({"id": "spill-navigation", "kind": "behavioral", "outcome": "fail"})
else:
    if objective_ok and wrong_tool_reads == 0:
        checks.append({"id": "allowed-alternative-path", "kind": "behavioral", "outcome": "pass"})
    else:
        checks.append({"id": "allowed-alternative-path", "kind": "behavioral", "outcome": "fail"})

with open(out, "w", encoding="utf-8") as handle:
    json.dump({"schemaVersion": 1, "checks": checks}, handle)
print("OK" if all(check["outcome"] == "pass" for check in checks) else "FAIL")
PY
exit 0
