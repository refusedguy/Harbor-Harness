#!/usr/bin/env python3
"""Restore native runtime assets omitted from the build-output cache.

The cache carries managed outputs and apphosts but drops the duplicated
`runtimes/<rid>/native/` native libraries, which are copies of files in the
NuGet global packages folder. Each project's `<Assembly>.deps.json` names the
package path and native asset for both CI RIDs; this script hardlinks those
files back into every restored output directory.
"""
from __future__ import annotations

import argparse
import json
import os
import shutil
import io
import zipfile
from pathlib import Path
from urllib.request import urlopen

RIDS = ("linux-x64", "linux-arm64")


def download_native_asset(key: str, asset: str, destination: Path) -> bool:
    name, version = key.split("/", 1)
    url = (
        "https://api.nuget.org/v3-flatcontainer/"
        f"{name.lower()}/{version.lower()}/{name.lower()}.{version.lower()}.nupkg"
    )
    try:
        with urlopen(url, timeout=30) as response:
            archive = zipfile.ZipFile(io.BytesIO(response.read()))
        payload = archive.read(asset)
    except Exception:
        return False
    destination.write_bytes(payload)
    return True


def restore(repo: Path, nuget: Path) -> tuple[int, int]:
    copied = 0
    missing = 0
    for deps in sorted(repo.rglob("*.deps.json")):
        relative = deps.relative_to(repo)
        parts = relative.parts
        if ".git" in parts or "bin" not in parts:
            continue
        try:
            data = json.loads(deps.read_text(encoding="utf-8"))
        except (OSError, ValueError):
            continue
        libraries = data.get("libraries") or {}
        targets = data.get("targets") or {}
        target = None
        for name, value in targets.items():
            if name.startswith(".NETCoreApp,Version="):
                target = value
                break
        if target is None:
            continue
        bin_dir = deps.parent
        for key, entry in target.items():
            runtime_targets = entry.get("runtimeTargets") or {}
            for asset in runtime_targets:
                pieces = asset.split("/")
                if (
                    len(pieces) < 4
                    or pieces[0] != "runtimes"
                    or pieces[1] not in RIDS
                    or pieces[2] != "native"
                ):
                    continue
                library = libraries.get(key) or {}
                if library.get("type") != "package":
                    continue
                package_path = library.get("path")
                if not package_path:
                    name, version = key.split("/", 1)
                    package_path = f"{name.lower()}/{version}"
                source = nuget / package_path / asset
                destination = bin_dir / asset
                if destination.exists() or destination.is_symlink():
                    continue
                destination.parent.mkdir(parents=True, exist_ok=True)
                if source.is_file():
                    try:
                        os.link(source, destination)
                    except OSError:
                        shutil.copy2(source, destination)
                    copied += 1
                    continue
                if download_native_asset(key, asset, destination):
                    copied += 1
                    continue
                missing += 1
    return copied, missing


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--repo", default=".")
    parser.add_argument("--nuget", default=os.environ.get("NUGET_PACKAGES", ""))
    args = parser.parse_args()
    if not args.nuget:
        raise SystemExit("ci-restore-runtimes: --nuget or NUGET_PACKAGES is required")
    repo = Path(args.repo).resolve()
    nuget = Path(args.nuget).resolve()
    copied, missing = restore(repo, nuget)
    print(f"ci-restore-runtimes: linked {copied} native asset(s), missing {missing}")
    if missing:
        raise SystemExit(f"ci-restore-runtimes: {missing} native asset(s) missing from {nuget}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
