#!/usr/bin/env python3
"""Verify that a restored NuGet global-packages folder holds every package
named by project.assets.json files.

Stdlib only, no network, no dotnet. The build job runs this before it decides
to skip the Restore target: a cache hit only says the cache entry exists, not
that it contains every package folder the restored assets reference.

Exit codes: 0 = every package folder exists, 1 = incomplete/unreadable,
2 = bad invocation.

Usage:
  python3 build/verify-nuget-cache.py --nuget /home/runner/.nuget/packages
  python3 build/verify-nuget-cache.py --nuget PATH samples/foo/obj/project.assets.json
"""
from __future__ import annotations

import argparse
import json
import os
import sys


def find_assets(root: str) -> list[str]:
    found: list[str] = []
    for current, dirs, files in os.walk(root):
        dirs[:] = [name for name in dirs if name != ".git"]
        if os.path.basename(current) == "obj" and "project.assets.json" in files:
            found.append(os.path.join(current, "project.assets.json"))
    return sorted(found)


def package_folder(name: str, entry: dict) -> str:
    folder = entry.get("path")
    if isinstance(folder, str) and folder:
        return folder
    package, separator, version = name.partition("/")
    if not separator:
        raise ValueError(f"package library {name!r} has no path and no id/version key")
    return f"{package.lower()}/{version.lower()}"


def verify(nuget: str, root: str, assets: list[str]) -> tuple[bool, str]:
    if not nuget or not os.path.isdir(nuget):
        return False, f"NuGet package folder does not exist: {nuget!r}"
    paths = assets if assets else find_assets(root)
    if not paths:
        return False, f"no obj/project.assets.json files found under {root!r}"
    missing: list[str] = []
    checked = 0
    for path in paths:
        if not os.path.isfile(path):
            return False, f"assets file does not exist: {path}"
        try:
            with open(path, encoding="utf-8") as handle:
                data = json.load(handle)
        except (OSError, ValueError) as error:
            return False, f"assets file is unreadable: {path}: {error}"
        libraries = data.get("libraries")
        if not isinstance(libraries, dict):
            return False, f"assets file has no .libraries object: {path}"
        for name, entry in libraries.items():
            if not isinstance(entry, dict) or entry.get("type") != "package":
                continue
            try:
                folder = package_folder(name, entry)
            except ValueError as error:
                return False, f"{error} in {path}"
            if os.path.isabs(folder) or ".." in folder.split("/"):
                return False, f"package folder escapes the NuGet folder: {name!r} ({folder!r}) in {path}"
            checked += 1
            full = os.path.join(nuget, *folder.split("/"))
            if not os.path.isdir(full):
                missing.append(f"{name} ({full})")
    if checked == 0:
        return False, f"no package entries found in {len(paths)} assets file(s)"
    if missing:
        sample = ", ".join(missing[:5])
        suffix = f" (+{len(missing) - 5} more)" if len(missing) > 5 else ""
        return False, f"{len(missing)} missing package folder(s) in {nuget}: {sample}{suffix}"
    return True, f"validated {checked} package folder(s) across {len(paths)} assets file(s)"


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--nuget", required=True, help="NuGet global-packages folder (NUGET_PACKAGES)")
    parser.add_argument("--root", default=".", help="repository root to search for obj/project.assets.json")
    parser.add_argument("assets", nargs="*", help="specific assets files (default: find all under --root)")
    try:
        args = parser.parse_args(argv)
    except SystemExit as error:
        return 0 if error.code == 0 else 2
    ok, message = verify(args.nuget, args.root, args.assets)
    print(message)
    return 0 if ok else 1


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
