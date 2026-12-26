#!/usr/bin/env python3
"""Stage the build outputs `dotnet pack --no-build` actually reads.

The build job hands the pack job an artifact named `pack-inputs`. It does
not need every file under every project's `bin/Release/net11.0`: a library
package contains only its own `<AssemblyName>.dll` and `.xml`, while the
CLI's PackAsTool package copies its whole output directory. Staging the
exact set keeps the artifact under the repository's artifact-storage budget
and shortens the upload on the build job's critical path.

The caller passes `--repo` and `--out`. The staged directory is uploaded as
one artifact and extracted at the pack job's workspace root, so the relative
paths match the original tree.
"""
from __future__ import annotations

import argparse
import os
import re
import shutil
import sys
import xml.etree.ElementTree as ET
from pathlib import Path


def load_xml(path: Path) -> ET.Element:
    try:
        return ET.parse(path).getroot()
    except (OSError, ET.ParseError):
        return ET.Element("Project")


def text_of(root: ET.Element, name: str) -> str:
    for element in root.iter():
        if element.tag.rsplit("}", 1)[-1] == name:
            return (element.text or "").strip()
    return ""


def is_true(value: str) -> bool:
    return value.lower() == "true"


def solution_projects(repo: Path) -> list[Path]:
    solution = repo / "Harbor.slnx"
    if not solution.is_file():
        raise SystemExit(f"ci-pack-inputs: missing {solution}")
    text = solution.read_text(encoding="utf-8")
    return [repo / match for match in re.findall(r'<Project\s+Path="([^"]+)"', text)]


def copy_tree(source: Path, destination: Path) -> None:
    if not source.is_dir():
        return
    for path in source.rglob("*"):
        if path.is_file():
            target = destination / path.relative_to(source)
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(path, target)


def stage(repo: Path, out: Path) -> None:
    if out.exists():
        shutil.rmtree(out)
    out.mkdir(parents=True)

    shutil.copy2(repo / "Harbor.slnx", out / "Harbor.slnx")

    projects: list[Path] = []
    seen: set[Path] = set()
    queue = solution_projects(repo)
    while queue:
        project = queue.pop()
        if project in seen:
            continue
        seen.add(project)
        if not project.is_file():
            raise SystemExit(f"ci-pack-inputs: project is missing: {project}")
        projects.append(project)
        root = load_xml(project)
        for element in root.iter():
            if element.tag.rsplit("}", 1)[-1] != "ProjectReference":
                continue
            include = element.attrib.get("Include", "")
            if not include:
                continue
            referenced = (project.parent / include.replace("\\", "/")).resolve()
            if referenced.is_file() and referenced.is_relative_to(repo):
                queue.append(referenced)

    for project in projects:
        relative = project.relative_to(repo)
        if relative.parts[0] == "tests" or relative.parts[0] == "contrib":
            continue
        project_root = project.parent
        csproj = load_xml(project)
        assembly = text_of(csproj, "AssemblyName") or project.stem
        is_tool = is_true(text_of(csproj, "PackAsTool"))

        for configuration in ("Release", "Debug"):
            bin_dir = project_root / "bin" / configuration / "net11.0"
            if is_tool or configuration == "Debug":
                if bin_dir.is_dir():
                    copy_tree(bin_dir, out / bin_dir.relative_to(repo))
                obj_dir = project_root / "obj" / configuration / "net11.0"
                if is_tool and obj_dir.is_dir():
                    copy_tree(obj_dir, out / obj_dir.relative_to(repo))
                continue
            for suffix in (".dll", ".xml"):
                source = bin_dir / f"{assembly}{suffix}"
                if source.is_file():
                    target = out / source.relative_to(repo)
                    target.parent.mkdir(parents=True, exist_ok=True)
                    shutil.copy2(source, target)

    files = sum(1 for path in out.rglob("*") if path.is_file())
    if files < 2:
        raise SystemExit(f"ci-pack-inputs: staged only {files} file(s) in {out}")
    print(f"ci-pack-inputs: staged {files} file(s) in {out}")


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo", type=Path, default=Path.cwd())
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args(argv)
    stage(args.repo.resolve(), args.out.resolve())
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
