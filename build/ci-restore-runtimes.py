#!/usr/bin/env python3
"""Restore native runtime assets omitted from the build-output cache.

The cache carries managed outputs and apphosts but drops the duplicated
`runtimes/<rid>/native/` native libraries, which are copies of files in the
NuGet global packages folder. Each project's `<Assembly>.deps.json` names the
package path and native asset for both CI RIDs; this script hardlinks those
files back into every restored output directory. Packages the restored NuGet
cache does not hold are fetched once from nuget.org in parallel.
"""
from __future__ import annotations

import argparse
import concurrent.futures
import io
import json
import os
import shutil
import tempfile
import zipfile
from pathlib import Path
from urllib.request import urlopen

RIDS = ("linux-x64", "linux-arm64")


def collect(repo: Path, nuget: Path):
    from_cache: list[tuple[Path, Path]] = []
    from_package: list[tuple[str, str, str, Path]] = []
    needed: dict[tuple[str, str], set[str]] = {}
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
            for asset in entry.get("runtimeTargets") or {}:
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
                destination = bin_dir / asset
                if destination.exists() or destination.is_symlink():
                    continue
                source = nuget / package_path / asset
                if source.is_file():
                    from_cache.append((source, destination))
                else:
                    from_package.append((key, package_path, asset, destination))
                    needed.setdefault((key, package_path), set()).add(asset)
    return from_cache, from_package, needed


def fetch_package(key: str, package_path: str, assets: set[str], out: Path) -> int:
    name, version = key.split("/", 1)
    url = (
        "https://api.nuget.org/v3-flatcontainer/"
        f"{name.lower()}/{version.lower()}/{name.lower()}.{version.lower()}.nupkg"
    )
    try:
        with urlopen(url, timeout=30) as response:
            archive = zipfile.ZipFile(io.BytesIO(response.read()))
    except Exception:
        return 0
    written = 0
    for asset in sorted(assets):
        target = out / package_path / asset
        if target.is_file():
            written += 1
            continue
        try:
            payload = archive.read(asset)
        except KeyError:
            continue
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(payload)
        written += 1
    return written


def place(source: Path, destination: Path) -> None:
    destination.parent.mkdir(parents=True, exist_ok=True)
    try:
        os.link(source, destination)
    except OSError:
        shutil.copy2(source, destination)


def restore(repo: Path, nuget: Path, temp: Path) -> tuple[int, int, int]:
    from_cache, from_package, needed = collect(repo, nuget)
    for source, destination in from_cache:
        place(source, destination)
    downloaded_packages = 0
    if needed:
        temp.mkdir(parents=True, exist_ok=True)
        with concurrent.futures.ThreadPoolExecutor(max_workers=8) as pool:
            futures = {
                pool.submit(fetch_package, key, path, assets, temp): (key, path)
                for (key, path), assets in needed.items()
            }
            for future in concurrent.futures.as_completed(futures):
                if future.result():
                    downloaded_packages += 1
    linked = 0
    missing = 0
    for key, package_path, asset, destination in from_package:
        source = temp / package_path / asset
        if not source.is_file():
            missing += 1
            continue
        place(source, destination)
        linked += 1
    return len(from_cache), linked, missing, len(needed)


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--repo", default=".")
    parser.add_argument("--nuget", default=os.environ.get("NUGET_PACKAGES", ""))
    args = parser.parse_args()
    if not args.nuget:
        raise SystemExit("ci-restore-runtimes: --nuget or NUGET_PACKAGES is required")
    repo = Path(args.repo).resolve()
    nuget = Path(args.nuget).resolve()
    temp = Path(tempfile.mkdtemp(prefix="ci-runtimes-", dir=os.environ.get("RUNNER_TEMP") or None))
    try:
        cached, fetched, missing, packages = restore(repo, nuget, temp)
    finally:
        shutil.rmtree(temp, ignore_errors=True)
    print(
        "ci-restore-runtimes: linked "
        f"{cached} cached + {fetched} downloaded native asset(s) "
        f"from {packages} package(s), missing {missing}"
    )
    if missing:
        raise SystemExit(f"ci-restore-runtimes: {missing} native asset(s) missing from {nuget}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
