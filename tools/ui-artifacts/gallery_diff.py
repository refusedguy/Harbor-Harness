#!/usr/bin/env python3
"""Compare two harbor ui-debug --all output directories.

Usage:
  python3 tools/ui-artifacts/gallery_diff.py --baseline DIR --candidate DIR
      [--json] [--max N]
  python3 tools/ui-artifacts/gallery_diff.py --self-test

Compares manifest.json semantically (fields, counts, scenario frame
fingerprints), SHA-256 sets for screenshots/*.png and contact-sheets/*.png,
and frame text/ANSI dumps under frames/ (*.txt, *.ansi). Frame JSONL dumps are
skipped because they carry non-deterministic renderer frameMs timings.

Exit codes: 0 equal, 1 differences, 2 invalid/missing directory or usage error.
Stdlib only (argparse, hashlib, json, pathlib, subprocess, sys, tempfile).
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import subprocess
import sys
import tempfile
from pathlib import Path


def _scratch_root() -> str | None:
    root = os.environ.get("HARBOR_SCRATCH_ROOT", "/home/nbook/Projects/tmp")
    if os.path.isdir(root) and os.access(root, os.W_OK):
        return root
    return None


class InvalidBundle(Exception):
    pass


def _sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def _file_hash_map(directory: Path, suffixes: tuple[str, ...] | None = None) -> dict[str, str]:
    hashes: dict[str, str] = {}
    if not directory.is_dir():
        return hashes
    for entry in sorted(directory.iterdir(), key=lambda p: p.name):
        if not entry.is_file():
            continue
        if suffixes is not None and entry.suffix not in suffixes:
            continue
        hashes[entry.name] = _sha256(entry)
    return hashes


def load_bundle(directory: str) -> dict:
    root = Path(directory)
    if not root.is_dir():
        raise InvalidBundle(f"not a directory: {directory}")
    manifest_path = root / "manifest.json"
    if not manifest_path.is_file():
        raise InvalidBundle(f"missing manifest.json in {directory}")
    try:
        manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    except (OSError, UnicodeDecodeError, json.JSONDecodeError) as exc:
        raise InvalidBundle(f"invalid manifest.json in {directory}: {exc}") from exc
    if not isinstance(manifest, dict):
        raise InvalidBundle(f"manifest.json in {directory} is not a JSON object")
    return {
        "root": root,
        "manifest": manifest,
        "screenshots": _file_hash_map(root / "screenshots", (".png",)),
        "contact_sheets": _file_hash_map(root / "contact-sheets", (".png",)),
        "frames": _file_hash_map(root / "frames", (".txt", ".ansi")),
    }


def _preview(value: object, limit: int = 100) -> str:
    if isinstance(value, str):
        text = value
    else:
        text = json.dumps(value, sort_keys=True, separators=(",", ":"), ensure_ascii=False)
    if len(text) > limit:
        text = text[: limit - 3] + "..."
    return text


def _hash_diff(kind: str, baseline: dict[str, str], candidate: dict[str, str]) -> list[dict]:
    diffs: list[dict] = []
    for name in sorted(set(baseline) | set(candidate)):
        if name not in candidate:
            diffs.append({"kind": kind, "change": "missing", "path": name, "baselineSha256": baseline[name]})
        elif name not in baseline:
            diffs.append({"kind": kind, "change": "extra", "path": name, "candidateSha256": candidate[name]})
        elif baseline[name] != candidate[name]:
            diffs.append({
                "kind": kind,
                "change": "changed",
                "path": name,
                "baselineSha256": baseline[name],
                "candidateSha256": candidate[name],
            })
    return diffs


def _json_diffs(prefix: str, baseline: object, candidate: object, out: list[dict], depth: int = 0) -> None:
    if len(out) >= 200 or depth > 32:
        return
    if type(baseline) is not type(candidate):
        out.append({
            "kind": "manifest",
            "change": "changed",
            "path": prefix,
            "baseline": _preview(baseline),
            "candidate": _preview(candidate),
        })
        return
    if isinstance(baseline, dict):
        for key in sorted(set(baseline) | set(candidate)):
            path = f"{prefix}/{key}" if prefix else key
            if key not in candidate:
                out.append({"kind": "manifest", "change": "missing", "path": path, "baseline": _preview(baseline[key])})
            elif key not in baseline:
                out.append({"kind": "manifest", "change": "extra", "path": path, "candidate": _preview(candidate[key])})
            else:
                _json_diffs(path, baseline[key], candidate[key], out, depth + 1)
        return
    if isinstance(baseline, list):
        if len(baseline) != len(candidate):
            out.append({
                "kind": "manifest",
                "change": "changed",
                "path": prefix,
                "baseline": f"len={len(baseline)}",
                "candidate": f"len={len(candidate)}",
            })
            return
        for index, (left, right) in enumerate(zip(baseline, candidate)):
            _json_diffs(f"{prefix}[{index}]", left, right, out, depth + 1)
        return
    if baseline != candidate:
        out.append({
            "kind": "manifest",
            "change": "changed",
            "path": prefix,
            "baseline": _preview(baseline),
            "candidate": _preview(candidate),
        })


def _scenario_map(manifest: dict) -> dict[str, object]:
    scenarios = manifest.get("scenarios")
    if not isinstance(scenarios, list):
        return {}
    mapped: dict[str, object] = {}
    for index, scenario in enumerate(scenarios):
        if isinstance(scenario, dict) and isinstance(scenario.get("id"), str):
            mapped[scenario["id"]] = scenario
        else:
            mapped[f"#{index}"] = scenario
    return mapped


def _manifest_diffs(baseline: dict, candidate: dict) -> list[dict]:
    diffs: list[dict] = []
    base_meta = {k: v for k, v in baseline.items() if k != "scenarios"}
    cand_meta = {k: v for k, v in candidate.items() if k != "scenarios"}
    _json_diffs("manifest", base_meta, cand_meta, diffs)
    if isinstance(baseline.get("scenarios"), list) and isinstance(candidate.get("scenarios"), list):
        base_scenarios = _scenario_map(baseline)
        cand_scenarios = _scenario_map(candidate)
        for scene_id in sorted(set(base_scenarios) | set(cand_scenarios)):
            path = f"scenarios/{scene_id}"
            if scene_id not in cand_scenarios:
                diffs.append({"kind": "manifest", "change": "missing", "path": path})
            elif scene_id not in base_scenarios:
                diffs.append({"kind": "manifest", "change": "extra", "path": path})
            else:
                _json_diffs(path, base_scenarios[scene_id], cand_scenarios[scene_id], diffs)
    elif "scenarios" in baseline or "scenarios" in candidate:
        _json_diffs("manifest/scenarios", baseline.get("scenarios"), candidate.get("scenarios"), diffs)
    return diffs


def compare_directories(baseline_dir: str, candidate_dir: str) -> dict:
    baseline = load_bundle(baseline_dir)
    candidate = load_bundle(candidate_dir)
    manifest_diffs = _manifest_diffs(baseline["manifest"], candidate["manifest"])
    screenshot_diffs = _hash_diff("screenshot", baseline["screenshots"], candidate["screenshots"])
    sheet_diffs = _hash_diff("contact-sheet", baseline["contact_sheets"], candidate["contact_sheets"])
    frame_diffs = _hash_diff("frame", baseline["frames"], candidate["frames"])
    differences = manifest_diffs + screenshot_diffs + sheet_diffs + frame_diffs

    def counts(bundle: dict) -> dict:
        return {
            "scenarios": len(_scenario_map(bundle["manifest"])),
            "screenshots": len(bundle["screenshots"]),
            "contactSheets": len(bundle["contact_sheets"]),
            "frames": len(bundle["frames"]),
        }

    return {
        "baseline": str(Path(baseline_dir)),
        "candidate": str(Path(candidate_dir)),
        "identical": not differences,
        "counts": {
            "baseline": counts(baseline),
            "candidate": counts(candidate),
        },
        "sections": {
            "manifest": len(manifest_diffs),
            "screenshots": len(screenshot_diffs),
            "contactSheets": len(sheet_diffs),
            "frames": len(frame_diffs),
        },
        "differencesTotal": len(differences),
        "differences": differences,
    }


def _format_diff(diff: dict) -> str:
    kind = diff["kind"]
    change = diff["change"]
    path = diff["path"]
    if "baselineSha256" in diff or "candidateSha256" in diff:
        left = diff.get("baselineSha256", "-")[:12]
        right = diff.get("candidateSha256", "-")[:12]
        return f"[{kind}] {change} {path}: {left} -> {right}"
    if "baseline" in diff or "candidate" in diff:
        left = diff.get("baseline", "-")
        right = diff.get("candidate", "-")
        return f"[{kind}] {change} {path}: {left} -> {right}"
    return f"[{kind}] {change} {path}"


def format_text(result: dict, max_diffs: int) -> str:
    lines: list[str] = []
    lines.append(f"baseline: {result['baseline']}")
    lines.append(f"candidate: {result['candidate']}")
    base_counts = result["counts"]["baseline"]
    cand_counts = result["counts"]["candidate"]
    lines.append(
        "counts baseline: "
        f"scenarios={base_counts['scenarios']} screenshots={base_counts['screenshots']} "
        f"contact-sheets={base_counts['contactSheets']} frames={base_counts['frames']}"
    )
    lines.append(
        "counts candidate: "
        f"scenarios={cand_counts['scenarios']} screenshots={cand_counts['screenshots']} "
        f"contact-sheets={cand_counts['contactSheets']} frames={cand_counts['frames']}"
    )
    sections = result["sections"]
    lines.append(
        "diff counts: "
        f"manifest={sections['manifest']} screenshots={sections['screenshots']} "
        f"contact-sheets={sections['contactSheets']} frames={sections['frames']}"
    )
    shown = result["differences"][:max_diffs]
    lines.append(f"differences: {result['differencesTotal']} (showing {len(shown)})")
    for diff in shown:
        lines.append("  " + _format_diff(diff))
    lines.append("RESULT: EQUAL" if result["identical"] else "RESULT: DIFFERENT")
    return "\n".join(lines)


def run_cli(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description="Compare two harbor ui-debug gallery directories.")
    parser.add_argument("--baseline", help="baseline ui-debug --out directory")
    parser.add_argument("--candidate", help="candidate ui-debug --out directory")
    parser.add_argument("--json", action="store_true", help="emit JSON instead of text")
    parser.add_argument("--max", type=int, default=20, help="show at most N differences (default 20)")
    parser.add_argument("--self-test", action="store_true", help="run synthetic self-tests")
    args = parser.parse_args(argv)
    if args.self_test:
        return self_test()
    if not args.baseline or not args.candidate:
        parser.error("--baseline and --candidate are required")
    if args.max < 0:
        parser.error("--max must be >= 0")
    try:
        result = compare_directories(args.baseline, args.candidate)
    except InvalidBundle as exc:
        print(f"gallery_diff: {exc}", file=sys.stderr)
        return 2
    shown = result["differences"][: args.max]
    if args.json:
        payload = dict(result)
        payload["differencesTotal"] = result["differencesTotal"]
        payload["differencesShown"] = len(shown)
        payload["differencesTruncated"] = len(shown) < result["differencesTotal"]
        payload["differences"] = shown
        print(json.dumps(payload, indent=2, sort_keys=True))
    else:
        print(format_text(result, args.max))
    return 0 if result["identical"] else 1


def _write_bundle(
    root: Path,
    *,
    manifest: dict | None = None,
    screenshots: dict[str, bytes] | None = None,
    sheets: dict[str, bytes] | None = None,
    frames: dict[str, bytes] | None = None,
) -> None:
    root.mkdir(parents=True, exist_ok=True)
    (root / "screenshots").mkdir(exist_ok=True)
    (root / "contact-sheets").mkdir(exist_ok=True)
    (root / "frames").mkdir(exist_ok=True)
    if manifest is None:
        manifest = {
            "version": 1,
            "tool": "harbor ui-debug",
            "scenarios": [
                {
                    "id": "welcome-140x40",
                    "group": "welcome",
                    "frames": [{"frame": 1, "cols": 140, "rows": 40, "fingerprint": "abc123", "image": "screenshots/welcome-140x40-f01.png"}],
                }
            ],
            "groups": [{"name": "welcome", "scenarios": 1}],
            "contactSheets": [{"group": "welcome", "pages": ["contact-sheets/welcome-01.png"]}],
            "validation": {"ok": True, "errors": []},
        }
    (root / "manifest.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    for name, data in (screenshots or {"welcome-140x40-f01.png": b"png-one"}).items():
        (root / "screenshots" / name).write_bytes(data)
    for name, data in (sheets or {"welcome-01.png": b"sheet-one"}).items():
        (root / "contact-sheets" / name).write_bytes(data)
    for name, data in (frames or {"welcome-140x40.txt": b"frame text\n"}).items():
        (root / "frames" / name).write_bytes(data)


def self_test() -> int:
    script = str(Path(__file__).resolve())
    failures: list[str] = []
    checks = 0

    def invoke(baseline: Path, candidate: Path, *extra: str) -> tuple[int, str, str]:
        proc = subprocess.run(
            [sys.executable, script, "--baseline", str(baseline), "--candidate", str(candidate), *extra],
            capture_output=True,
            text=True,
        )
        return proc.returncode, proc.stdout, proc.stderr

    def check(name: str, condition: bool, detail: str = "") -> None:
        nonlocal checks
        checks += 1
        if not condition:
            failures.append(f"{name}: {detail}")

    with tempfile.TemporaryDirectory(prefix="harbor-gallery-diff-selftest-", dir=_scratch_root()) as tmp:
        root = Path(tmp)
        base = root / "base"
        _write_bundle(base)

        # Equal
        equal = root / "equal"
        _write_bundle(equal)
        code, out, err = invoke(base, equal, "--json")
        payload = json.loads(out) if out.strip().startswith("{") else {}
        check("equal exit", code == 0, f"code={code} err={err}")
        check("equal payload", payload.get("identical") is True, out[:200])

        # Changed screenshot
        changed_shot = root / "changed-shot"
        _write_bundle(changed_shot, screenshots={"welcome-140x40-f01.png": b"png-two"})
        code, out, err = invoke(base, changed_shot, "--json")
        payload = json.loads(out) if out.strip().startswith("{") else {}
        diffs = payload.get("differences", [])
        check("changed screenshot exit", code == 1, f"code={code} err={err}")
        check(
            "changed screenshot diff",
            any(d.get("kind") == "screenshot" and d.get("change") == "changed" and d.get("path") == "welcome-140x40-f01.png" for d in diffs),
            str(diffs),
        )

        # Missing and extra screenshots/contact sheets
        moved = root / "moved"
        _write_bundle(
            moved,
            screenshots={"extra-shot.png": b"png-extra"},
            sheets={"welcome-01.png": b"sheet-one", "extra-sheet.png": b"sheet-extra"},
        )
        code, out, err = invoke(base, moved, "--json")
        payload = json.loads(out) if out.strip().startswith("{") else {}
        diffs = payload.get("differences", [])
        check("missing/extra exit", code == 1, f"code={code} err={err}")
        check(
            "missing screenshot",
            any(d.get("kind") == "screenshot" and d.get("change") == "missing" and d.get("path") == "welcome-140x40-f01.png" for d in diffs),
            str(diffs),
        )
        check(
            "extra screenshot",
            any(d.get("kind") == "screenshot" and d.get("change") == "extra" and d.get("path") == "extra-shot.png" for d in diffs),
            str(diffs),
        )
        check(
            "extra contact sheet",
            any(d.get("kind") == "contact-sheet" and d.get("change") == "extra" and d.get("path") == "extra-sheet.png" for d in diffs),
            str(diffs),
        )

        # Manifest mismatch + changed frame text
        manifest_mismatch = root / "manifest-mismatch"
        mismatch_manifest = {
            "version": 1,
            "tool": "harbor ui-debug",
            "scenarios": [
                {
                    "id": "welcome-140x40",
                    "group": "welcome",
                    "frames": [{"frame": 1, "cols": 140, "rows": 40, "fingerprint": "different", "image": "screenshots/welcome-140x40-f01.png"}],
                }
            ],
            "groups": [{"name": "welcome", "scenarios": 1}],
            "contactSheets": [{"group": "welcome", "pages": ["contact-sheets/welcome-01.png"]}],
            "validation": {"ok": True, "errors": []},
        }
        _write_bundle(
            manifest_mismatch,
            manifest=mismatch_manifest,
            frames={"welcome-140x40.txt": b"different frame text\n"},
        )
        code, out, err = invoke(base, manifest_mismatch, "--json")
        payload = json.loads(out) if out.strip().startswith("{") else {}
        diffs = payload.get("differences", [])
        check("manifest exit", code == 1, f"code={code} err={err}")
        check(
            "manifest fingerprint diff",
            any(
                d.get("kind") == "manifest"
                and d.get("change") == "changed"
                and d.get("path") == "scenarios/welcome-140x40/frames[0]/fingerprint"
                for d in diffs
            ),
            str(diffs),
        )
        check(
            "frame diff",
            any(d.get("kind") == "frame" and d.get("change") == "changed" and d.get("path") == "welcome-140x40.txt" for d in diffs),
            str(diffs),
        )

        # --max caps shown differences but total stays complete
        code, out, err = invoke(base, moved, "--json", "--max", "1")
        payload = json.loads(out) if out.strip().startswith("{") else {}
        check("max exit", code == 1, f"code={code} err={err}")
        check("max shown", payload.get("differencesShown") == 1 and len(payload.get("differences", [])) == 1, out[:200])
        check(
            "max total",
            payload.get("differencesTotal", 0) > 1 and payload.get("differencesTruncated") is True,
            out[:200],
        )

        # Invalid/missing directories and manifests
        code, _, _ = invoke(root / "missing", equal)
        check("missing baseline dir exit 2", code == 2, f"code={code}")
        code, _, _ = invoke(base, root / "missing")
        check("missing candidate dir exit 2", code == 2, f"code={code}")
        no_manifest = root / "no-manifest"
        no_manifest.mkdir()
        code, _, _ = invoke(base, no_manifest)
        check("missing manifest exit 2", code == 2, f"code={code}")
        bad_manifest = root / "bad-manifest"
        bad_manifest.mkdir()
        (bad_manifest / "manifest.json").write_text("{not json", encoding="utf-8")
        code, _, _ = invoke(base, bad_manifest)
        check("invalid manifest exit 2", code == 2, f"code={code}")

    if failures:
        for failure in failures:
            print(f"FAIL {failure}", file=sys.stderr)
        print(f"gallery_diff --self-test: {len(failures)} failure(s), {checks} checks", file=sys.stderr)
        return 1
    print(f"gallery_diff --self-test: OK ({checks} checks)")
    return 0


if __name__ == "__main__":
    sys.exit(run_cli(sys.argv[1:]))
