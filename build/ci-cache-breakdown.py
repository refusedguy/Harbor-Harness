#!/usr/bin/env python3
"""Report the build-output cache payload by path class.

The build job's output cache is large and its restore sits on the critical
path. This read-only diagnostic walks the tree after a compile (or a
restored cache) and prints raw byte and file counts for the classes the
cache path list includes or excludes, so a trim can be judged from measured
bytes instead of guesses. It changes nothing and always exits 0 on a tree
without obj/ or bin/ directories.

Run it from the repository root:
    python3 build/ci-cache-breakdown.py --repo .
"""
from __future__ import annotations

import argparse
import os
import sys
from collections import Counter


CLASSES = (
    "bin-xml",
    "bin-dll",
    "bin-other",
    "obj-xml",
    "obj-generated",
    "obj-restore",
    "obj-other",
)


def human(size: int) -> str:
    value = float(size)
    for unit in ("B", "KiB", "MiB", "GiB"):
        if value < 1024 or unit == "GiB":
            return f"{value:.1f} {unit}" if unit != "B" else f"{int(value)} B"
        value /= 1024
    return f"{size} B"


def classify(relative: str) -> str | None:
    parts = relative.replace("\\", "/").split("/")
    if "obj" in parts and parts[0] != "tools":
        name = parts[-1]
        if "Generated" in parts:
            return "obj-generated"
        if name.endswith(".xml"):
            return "obj-xml"
        if name in ("project.assets.json", "project.nuget.cache"):
            return "obj-restore"
        if name.endswith((".nuget.g.props", ".nuget.g.targets", ".editorconfig")):
            return "obj-restore"
        if name.endswith(".cache"):
            return "obj-restore"
        return "obj-other"
    if "bin" in parts and parts[0] != "tools":
        name = parts[-1]
        if name.endswith(".xml"):
            return "bin-xml"
        if name.endswith(".dll"):
            return "bin-dll"
        return "bin-other"
    return None


def excluded(relative: str) -> str | None:
    parts = relative.replace("\\", "/").split("/")
    if parts[0] == "tools" and len(parts) > 1 and parts[1] == "bin":
        return "tools-bin"
    if "runtimes" in parts:
        return "runtimes"
    if parts[-1].endswith(".resources.dll"):
        return "resources-dll"
    return None


def report(repo: str, top: int) -> None:
    classes: Counter[str] = Counter()
    files: Counter[str] = Counter()
    largest: list[tuple[int, str, str]] = []

    for root, dirs, names in os.walk(repo):
        dirs[:] = [d for d in dirs if d != ".git"]
        for name in names:
            path = os.path.join(root, name)
            try:
                size = os.path.getsize(path)
            except OSError:
                continue
            relative = os.path.relpath(path, repo)
            skip = excluded(relative)
            if skip is not None:
                classes[f"excluded:{skip}"] += size
                files[f"excluded:{skip}"] += 1
                continue
            kind = classify(relative)
            if kind is None:
                continue
            classes[kind] += size
            files[kind] += 1
            if kind in ("bin-xml", "obj-generated"):
                largest.append((size, kind, relative))

    print("cache payload by path class (raw bytes on disk):")
    print("| class | files | bytes | size |")
    print("|---|---:|---:|---:|")
    included = 0
    for kind in CLASSES + tuple(sorted(k for k in classes if k.startswith("excluded:"))):
        bytes_total = classes.get(kind, 0)
        if kind in CLASSES:
            included += bytes_total
        print(f"| {kind} | {files.get(kind, 0)} | {bytes_total} | {human(bytes_total)} |")
    print(f"included classes total: {human(included)}")
    removed = classes.get("bin-xml", 0) + classes.get("obj-generated", 0)
    print(f"bin-xml + obj-generated (trimmed): {human(removed)}")
    if top > 0 and largest:
        print(f"largest trimmed files (top {top}):")
        for size, kind, relative in sorted(largest, reverse=True)[:top]:
            print(f"  {human(size):>10}  {kind}  {relative}")


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo", default=".", help="repository root")
    parser.add_argument("--top", type=int, default=10, help="largest trimmed files to list")
    args = parser.parse_args(argv)
    repo = os.path.abspath(args.repo)
    if not os.path.isdir(repo):
        print(f"ci-cache-breakdown: no directory {repo}", file=sys.stderr)
        return 0
    report(repo, args.top)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
