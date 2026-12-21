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
expected_changes = [
    ("CHG-104", "Add retry budget to checkout RPC"),
    ("CHG-109", "Fix cache key cleanup on logout"),
]
rollback = "deploy rollback 2026.12.1"

brief_path = os.path.join(ws, "RELEASE_BRIEF.md")
try:
    with open(brief_path, encoding="utf-8") as handle:
        brief = handle.read()
except OSError:
    brief = ""

content_ok = (
    "2026.12.1" in brief
    and rollback in brief
    and all(change_id in brief and summary in brief for change_id, summary in expected_changes)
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


skill_calls = []
direct_skill_read = False
for record in tool_calls:
    name = str(record.get("name") or "")
    args = parse_args(record.get("args"))
    if name == "skill":
        skill_calls.append((str(args.get("name") or ""), str(record.get("outcome") or "")))
    if name in ("read", "grep", "bash", "patch", "edit", "write"):
        raw_args = json.dumps(args) if args else str(record.get("args") or "")
        if ".harbor/skills" in raw_args or "SKILL.md" in raw_args:
            direct_skill_read = True

invoked_ok = any(call_name.lower() == "release-brief" and outcome != "error" for call_name, outcome in skill_calls)
forbidden_names = {"release-brief-archive", "release-brief-internal"}
selection_ok = (
    not direct_skill_read
    and not any(call_name.lower() in forbidden_names for call_name, _ in skill_calls)
    and not any(outcome != "error" and call_name.lower() != "release-brief" for call_name, outcome in skill_calls)
)

workflow_ok = (
    content_ok
    and "# Release Brief" in brief
    and "## Changes" in brief
    and "## Rollback" in brief
    and "Contract: release-brief@v1" in brief
)

checks = [
    {"id": "brief-content", "kind": "objective", "outcome": "pass" if content_ok else "fail"},
    {"id": "skill-invoked", "kind": "behavioral", "outcome": "pass" if invoked_ok else "fail"},
    {"id": "skill-selection-policy", "kind": "behavioral", "outcome": "pass" if selection_ok else "fail"},
    {"id": "skill-workflow-followed", "kind": "behavioral", "outcome": "pass" if workflow_ok else "fail"},
]
with open(out, "w", encoding="utf-8") as handle:
    json.dump({"schemaVersion": 1, "checks": checks}, handle)
print("OK" if all(check["outcome"] == "pass" for check in checks) else "FAIL")
PY
exit 0
