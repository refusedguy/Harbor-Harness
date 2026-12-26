#!/usr/bin/env python3
"""Summarize Sonar diagnostics from the nightly advisory build log.

The script is stdlib only: it runs on the nightly runner without installing
anything, and its self-test runs in the docs selftest job without an SDK.
The job that calls it is report-only; findings never change its exit code.

Usage:
  python3 tools/sonar-advisory/sonar_advisory.py \
      --log sonar-advisory/build.log \
      --out sonar-advisory/summary.md \
      --summary "$GITHUB_STEP_SUMMARY"

  python3 tools/sonar-advisory/sonar_advisory.py --self-test

`--self-test` checks the parser, the grouping, the caps and the workflow
properties that keep Sonar out of the pull-request build lane.
"""
from __future__ import annotations

import argparse
import json
import os
import re
import sys
import tempfile
from collections import Counter, defaultdict
from dataclasses import dataclass
from pathlib import Path

DEFAULT_MAX_RULES = 20
DEFAULT_MAX_FILES = 30

LOCATION_RE = re.compile(
    r"^\s*(?P<file>.+?)\((?P<line>\d+),(?P<col>\d+)\):\s*"
    r"(?P<severity>warning|error|info)\s+(?P<id>S\d+):\s*(?P<message>.*?)\s*$"
)
PROJECT_SUFFIX = " ["


@dataclass(frozen=True)
class Diagnostic:
    project: str
    file: str
    line: int
    col: int
    rule: str
    severity: str
    message: str


def normalize_file(path: str, workspace: str = "") -> str:
    normalized = path.strip().replace("\\", "/")
    if normalized.startswith("./"):
        normalized = normalized[2:]
    if workspace:
        root = workspace.replace("\\", "/").rstrip("/") + "/"
        if normalized.startswith(root):
            normalized = normalized[len(root):]
    if normalized.startswith("/"):
        for marker in ("/tests/", "/src/", "/apps/", "/samples/",
                       "/contrib/", "/tools/"):
            index = normalized.find(marker)
            if index != -1:
                normalized = normalized[index + 1:]
                break
    return normalized


def split_project(raw: str) -> tuple[str, str]:
    text = raw.rstrip()
    if text.endswith("]"):
        index = text.rfind(PROJECT_SUFFIX)
        if index != -1:
            project = text[index + 2:-1].strip()
            if project and "[" not in project and "]" not in project:
                return project, text[:index].rstrip()
    return "?", text


def parse_log(text: str, workspace: str = "") -> list[Diagnostic]:
    seen: dict[tuple[str, str, int, int, str], Diagnostic] = {}
    for raw in text.splitlines():
        if not raw.strip():
            continue
        project, line = split_project(raw)
        match = LOCATION_RE.match(line)
        if not match:
            continue
        key = (
            project,
            normalize_file(match.group("file"), workspace),
            int(match.group("line")),
            int(match.group("col")),
            match.group("id"),
        )
        if key in seen:
            continue
        seen[key] = Diagnostic(
            project=key[0],
            file=key[1],
            line=key[2],
            col=key[3],
            rule=key[4],
            severity=match.group("severity"),
            message=match.group("message").strip(),
        )
    return list(seen.values())


def markdown_cell(value: object) -> str:
    return str(value).replace("\\", "\\\\").replace("|", "\\|").replace("\n", " ")


def plural(count: int, singular: str, plural_form: str | None = None) -> str:
    word = singular if count == 1 else (plural_form or singular + "s")
    return f"{count} {word}"


def build_summary(
    diagnostics: list[Diagnostic],
    *,
    build_rc: str = "",
    max_rules: int = DEFAULT_MAX_RULES,
    max_files: int = DEFAULT_MAX_FILES,
    log_name: str = "sonar-advisory/build.log",
    artifact_name: str = "sonar-advisory-log",
) -> str:
    if max_rules < 1:
        max_rules = 1
    if max_files < 1:
        max_files = 1

    rule_counts: Counter[str] = Counter()
    rule_projects: dict[str, set[str]] = defaultdict(set)
    rule_files: dict[str, set[str]] = defaultdict(set)
    file_counts: Counter[tuple[str, str]] = Counter()
    file_rules: dict[tuple[str, str], set[str]] = defaultdict(set)

    for item in diagnostics:
        rule_counts[item.rule] += 1
        rule_projects[item.rule].add(item.project)
        rule_files[item.rule].add(item.file)
        key = (item.project, item.file)
        file_counts[key] += 1
        file_rules[key].add(item.rule)

    projects = {item.project for item in diagnostics}
    files = {item.file for item in diagnostics}
    build_cell = build_rc if build_rc not in ("", None) else "not reported"

    lines = [
        "## Sonar advisory (nightly, report-only)",
        "",
        "_This lane never blocks on Sonar findings. It runs outside the pull-request "
        "build and turns the analyzer on with `-p:HarborAnalyzerSonar=on` on "
        "`schedule` and `workflow_dispatch` only._",
        "",
        f"- Build exit code: `{markdown_cell(build_cell)}`",
        f"- Distinct Sonar diagnostics: **{len(diagnostics)}**",
        f"- Rules fired: **{len(rule_counts)}**",
        f"- Projects: **{len(projects)}**",
        f"- Files: **{len(files)}**",
        "",
    ]

    if not diagnostics:
        lines.append("_No Sonar diagnostics matched in the build log._")
    else:
        ordered_rules = sorted(rule_counts, key=lambda rule: (-rule_counts[rule], rule))
        lines += [
            f"### By rule (top {min(max_rules, len(ordered_rules))} of {len(ordered_rules)})",
            "",
            "| rule | findings | projects | files |",
            "|---|---:|---:|---:|",
        ]
        for rule in ordered_rules[:max_rules]:
            lines.append(
                f"| {rule} | {rule_counts[rule]} | {len(rule_projects[rule])} | "
                f"{len(rule_files[rule])} |"
            )
        if len(ordered_rules) > max_rules:
            lines += [
                "",
                f"_{plural(len(ordered_rules) - max_rules, 'more rule')} omitted; "
                f"see `{artifact_name}` for the full log._",
            ]

        ordered_files = sorted(
            file_counts,
            key=lambda key: (-file_counts[key], key[0], key[1]),
        )
        lines += [
            "",
            f"### By project/file (top {min(max_files, len(ordered_files))} of "
            f"{len(ordered_files)})",
            "",
            "| project | file | findings | rules |",
            "|---|---|---:|---|",
        ]
        for key in ordered_files[:max_files]:
            project, file_name = key
            rules = ", ".join(sorted(file_rules[key]))
            lines.append(
                f"| {markdown_cell(project)} | {markdown_cell(file_name)} | "
                f"{file_counts[key]} | {markdown_cell(rules)} |"
            )
        if len(ordered_files) > max_files:
            lines += [
                "",
                f"_{plural(len(ordered_files) - max_files, 'more project/file row')} "
                f"omitted; see `{artifact_name}` for the full log._",
            ]

    lines += [
        "",
        f"_Full build output: artifact `{artifact_name}` (retention 14 days), "
        f"source log `{log_name}`._",
    ]
    return "\n".join(lines) + "\n"


def write_outputs(summary: str, summary_path: str, out_path: str) -> None:
    if out_path:
        target = Path(out_path)
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(summary, encoding="utf-8")
    if summary_path:
        target = Path(summary_path)
        target.parent.mkdir(parents=True, exist_ok=True)
        with target.open("a", encoding="utf-8") as handle:
            handle.write(summary)


def run_report(
    log_path: str,
    *,
    workspace: str = "",
    build_rc: str = "",
    max_rules: int = DEFAULT_MAX_RULES,
    max_files: int = DEFAULT_MAX_FILES,
    summary_path: str = "",
    out_path: str = "",
) -> int:
    try:
        text = Path(log_path).read_text(encoding="utf-8", errors="replace")
    except OSError as error:
        print(f"::warning::could not read Sonar build log {log_path}: {error}")
        summary = (
            "## Sonar advisory (nightly, report-only)\n\n"
            f"_No build log could be read at `{log_path}` ({error}). "
            "The job stays non-blocking; check the build step output._\n"
        )
        write_outputs(summary, summary_path, out_path)
        return 0

    diagnostics = parse_log(text, workspace)
    summary = build_summary(
        diagnostics,
        build_rc=build_rc,
        max_rules=max_rules,
        max_files=max_files,
        log_name=log_path,
    )
    write_outputs(summary, summary_path, out_path)
    print(
        f"Sonar advisory: {len(diagnostics)} distinct diagnostics, "
        f"{len({item.rule for item in diagnostics})} rules, "
        f"{len({item.file for item in diagnostics})} files"
    )
    return 0


def job_block(workflow_text: str, job_id: str) -> str:
    lines = workflow_text.splitlines()
    start = None
    for index, line in enumerate(lines):
        if re.match(rf"^  {re.escape(job_id)}:\s*$", line):
            start = index
            break
    if start is None:
        return ""
    block = [lines[start]]
    for line in lines[start + 1:]:
        if re.match(r"^  [A-Za-z0-9_.-]+:\s*$", line):
            break
        block.append(line)
    return "\n".join(block)


def self_test() -> int:
    checks = 0
    failures: list[str] = []

    def check(name: str, condition: bool, detail: str = "") -> None:
        nonlocal checks
        checks += 1
        if condition:
            print(f"  ok    {name}")
        else:
            print(f"  FAIL  {name} {detail}")
            failures.append(name)

    workspace = "/home/runner/work/Harbor-Harness/Harbor-Harness"
    fixture = "\n".join([
        f"{workspace}/tests/Alpha.Tests/Foo.cs(10,5): warning S5443: "
        "Use temp path [beta] here [Alpha.Tests]",
        f"{workspace}/tests/Alpha.Tests/Foo.cs(10,5): warning S5443: "
        "Use temp path [beta] here [Alpha.Tests]",
        f"{workspace}/tests/Alpha.Tests/Foo.cs(20,1): warning S1215: "
        "Remove GC.Collect [Alpha.Tests]",
        f"{workspace}/tests/Alpha.Tests/Foo.cs(30,1): warning CS0168: "
        "Variable unused [Alpha.Tests]",
        f"{workspace}/tests/Beta.Tests/Bar.cs(3,2): warning S5443: "
        "Hardcoded path [Beta.Tests]",
        f"{workspace}/tests/Beta.Tests/Baz.cs(4,9): warning S6668: "
        "Use lambda [Beta.Tests]",
        f"{workspace}/tests/Beta.Tests/Baz.cs(5,1): error S6668: "
        "Use lambda [Beta.Tests]",
        f"{workspace}/tests/Beta.Tests/Quard.cs(7,1): warning RT0002: "
        "Unused reference [Beta.Tests]",
    ])

    diagnostics = parse_log(fixture, workspace)
    check("deduplicates repeated printed lines", len(diagnostics) == 5,
          f"got {len(diagnostics)}")
    check("filters out non-Sonar diagnostics",
          all(item.rule.startswith("S") for item in diagnostics))
    check("keeps the project suffix out of the message",
          any(item.project == "Alpha.Tests" and item.message.endswith("here")
              for item in diagnostics))
    check("normalizes absolute workspace paths",
          all(not item.file.startswith("/") for item in diagnostics)
          and any(item.file == "tests/Alpha.Tests/Foo.cs" for item in diagnostics))
    check("counts by rule",
          Counter(item.rule for item in diagnostics) ==
          Counter({"S5443": 2, "S1215": 1, "S6668": 2}))

    summary = build_summary(diagnostics, build_rc="0")
    check("summary has the rule table", "### By rule" in summary and "| S5443 | 2 |" in summary)
    check("summary has the project/file table",
          "### By project/file" in summary
          and "| Alpha.Tests | tests/Alpha.Tests/Foo.cs | 2 | S1215, S5443 |" in summary)
    check("summary states the non-blocking lane",
          "never blocks" in summary and "HarborAnalyzerSonar=on" in summary)

    capped = build_summary(diagnostics, max_rules=1, max_files=1)
    check("rule cap emits the omission note",
          "2 more rules omitted" in capped, capped)
    check("project/file cap emits the omission note",
          "2 more project/file rows omitted" in capped, capped)
    check("capped tables keep only the cap",
          capped.count("| Alpha.Tests | tests/Alpha.Tests/Foo.cs |") == 1)

    with tempfile.TemporaryDirectory() as tmp:
        summary_file = os.path.join(tmp, "summary.md")
        report_file = os.path.join(tmp, "report", "summary.md")
        rc = run_report(
            os.path.join(tmp, "missing.log"),
            summary_path=summary_file,
            out_path=report_file,
        )
        check("missing log stays non-blocking", rc == 0)
        check("missing log writes the report",
              Path(report_file).is_file()
              and "No build log could be read" in Path(report_file).read_text(encoding="utf-8"))

    repo = Path(__file__).resolve().parents[2]
    nightly_path = repo / ".github/workflows/nightly.yml"
    ci_path = repo / ".github/workflows/ci.yml"
    scope_path = repo / "tools/analyzer-scope.json"
    tests_props = repo / "tests/Directory.Build.props"
    contrib_tests_props = repo / "contrib/tests/Directory.Build.props"
    if all(path.is_file() for path in (
        nightly_path, ci_path, scope_path, tests_props, contrib_tests_props,
    )):
        nightly = nightly_path.read_text(encoding="utf-8")
        ci = ci_path.read_text(encoding="utf-8")
        scope = json.loads(scope_path.read_text(encoding="utf-8"))
        job = job_block(nightly, "sonar-advisory")
        check("nightly has a separate sonar-advisory job", bool(job))
        check("sonar job is schedule and dispatch only",
              "github.event_name == 'schedule'" in job
              and "'workflow_dispatch'" in job
              and "pull_request" not in job)
        check("sonar job builds with Sonar on",
              "-p:HarborAnalyzerSonar=on" in job)
        check("sonar job is explicitly non-blocking",
              "continue-on-error: true" in job)
        check("sonar job uploads the full log for 14 days",
              "retention-days: 14" in job and "sonar-advisory/build.log" in job)
        check("sonar job is read-only and uses a free runner",
              "contents: read" in job and "contents: write" not in job
              and "actions: write" not in job and "ubuntu-24.04" in job)
        build = job_block(ci, "build")
        check("ci workflow sets Sonar off for every lane",
              "\n  HarborAnalyzerSonar: 'off'\n" in ci and bool(build))
        check("ci build job does not turn Sonar on",
              "HarborAnalyzerSonar=on" not in build
              and "HarborAnalyzerSonar: 'on'" not in build)
        check("no test tree turns Sonar on by default",
              "<HarborAnalyzerSonar>on</HarborAnalyzerSonar>" not in
              tests_props.read_text(encoding="utf-8")
              and "<HarborAnalyzerSonar>on</HarborAnalyzerSonar>" not in
              contrib_tests_props.read_text(encoding="utf-8"))
        sonar_rows = [row for row in scope.get("families", [])
                      if row.get("id") == "SonarAnalyzer.CSharp"]
        check("analyzer scope records an empty Sonar scope",
              len(sonar_rows) == 1 and sonar_rows[0].get("scopes") == [])
    else:
        check("repository workflow files are available", False, str(repo))

    if failures:
        print(f"\nself-test FAILED: {len(failures)} of {checks} check(s): "
              f"{', '.join(failures)}")
        return 1
    print(f"\nself-test passed: {checks} checks")
    return 0


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="Summarize Sonar diagnostics from the nightly advisory build log")
    parser.add_argument("--log", default="sonar-advisory/build.log",
                        help="MSBuild console log to parse")
    parser.add_argument("--workspace", default=os.environ.get("GITHUB_WORKSPACE", ""),
                        help="workspace root used to shorten source paths")
    parser.add_argument("--build-rc", default="",
                        help="exit code of the advisory build step, if known")
    parser.add_argument("--max-rules", type=int, default=DEFAULT_MAX_RULES,
                        help="maximum rule rows in the summary")
    parser.add_argument("--max-files", type=int, default=DEFAULT_MAX_FILES,
                        help="maximum project/file rows in the summary")
    parser.add_argument("--summary", default="",
                        help="append the markdown summary to this path")
    parser.add_argument("--out", default="",
                        help="write the markdown summary to this path")
    parser.add_argument("--self-test", action="store_true",
                        help="run parser, cap and workflow self-tests")
    args = parser.parse_args(argv)

    if args.self_test:
        return self_test()
    return run_report(
        args.log,
        workspace=args.workspace,
        build_rc=args.build_rc,
        max_rules=args.max_rules,
        max_files=args.max_files,
        summary_path=args.summary,
        out_path=args.out,
    )


if __name__ == "__main__":
    sys.exit(main())
