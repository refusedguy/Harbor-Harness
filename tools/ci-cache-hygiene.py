#!/usr/bin/env python3
"""Prune stale GitHub Actions caches that do not belong to protected branches.

Stdlib only - no pip, no network beyond the GitHub REST API, no dotnet.
Wired into the scheduled cache-hygiene workflow and safe to run by hand.

The rule:

  * caches on dev and master are never deleted;
  * caches on a branch named by an open pull request are never deleted;
  * caches on refs/pull/<n>/... for an open pull request are never deleted;
  * caches on refs/pull/<n>/... for a closed or merged pull request are
    deleted;
  * caches on a branch that no longer exists are deleted;
  * caches on any other branch are deleted when their last activity is older
    than --stale-days (default 7);
  * caches on any other ref (for example tags) are left alone.

Dry-run is the default. Pass --apply to delete. The fetch of caches, open
pull requests and branches happens before any delete; a failed fetch stops
the run without deleting anything.

Usage:
  python3 tools/ci-cache-hygiene.py
  python3 tools/ci-cache-hygiene.py --apply --stale-days 7
  python3 tools/ci-cache-hygiene.py --self-test

Environment:
  GITHUB_TOKEN       token with actions:write, contents:read,
                     pull-requests:read
  GITHUB_REPOSITORY  owner/repo (overridden by --repository)
  GITHUB_API_URL     API base URL (overridden by --api-url)

Exit codes: 0 = clean or applied, 1 = API or delete failure, 2 = bad
invocation or failed self-test.
"""
from __future__ import annotations

import argparse
import json
import os
import re
import sys
import threading
import urllib.error
import urllib.parse
import urllib.request
from dataclasses import dataclass
from datetime import datetime, timedelta, timezone
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

PER_PAGE = 100
MAX_PAGES = 50
PROTECTED_BRANCHES = ("dev", "master")
PULL_REF_RE = re.compile(r"^refs/pull/(\d+)/")
REPOSITORY_RE = re.compile(r"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$")


class ApiError(Exception):
    """A GitHub API call failed or returned an unexpected shape."""


@dataclass(frozen=True)
class Deletion:
    cache_id: int
    ref: str
    key: str
    size: int
    reason: str


class GitHubCacheClient:
    def __init__(self, api_url: str, repository: str, token: str):
        self.api_url = api_url.rstrip("/")
        self.repository = repository
        self.token = token

    def _url(self, path: str, query: dict | None = None) -> str:
        url = f"{self.api_url}/repos/{self.repository}{path}"
        if query:
            url += "?" + urllib.parse.urlencode(query)
        return url

    def request(self, method: str, path: str, query: dict | None = None,
                allow_404: bool = False):
        url = self._url(path, query)
        headers = {
            "Accept": "application/vnd.github+json",
            "Authorization": f"Bearer {self.token}",
            "User-Agent": "harbor-ci-cache-hygiene",
            "X-GitHub-Api-Version": "2022-11-28",
        }
        request = urllib.request.Request(url, method=method, headers=headers)
        try:
            with urllib.request.urlopen(request, timeout=60) as response:
                body = response.read()
                status = response.status
        except urllib.error.HTTPError as error:
            if allow_404 and error.code == 404:
                return None, 404
            detail = error.read().decode("utf-8", errors="replace")[:400]
            raise ApiError(f"{method} {path} returned HTTP {error.code}: {detail}") from error
        except urllib.error.URLError as error:
            raise ApiError(f"{method} {path} failed: {error.reason}") from error
        if not body:
            return None, status
        try:
            return json.loads(body.decode("utf-8")), status
        except ValueError as error:
            raise ApiError(f"{method} {path} returned invalid JSON") from error

    def _pages(self, path: str, params: dict | None = None) -> list:
        items: list = []
        for page in range(1, MAX_PAGES + 1):
            query = dict(params or {})
            query["per_page"] = str(PER_PAGE)
            query["page"] = str(page)
            data, _ = self.request("GET", path, query)
            if not isinstance(data, list):
                raise ApiError(f"GET {path} did not return a list")
            items.extend(data)
            if len(data) < PER_PAGE:
                return items
        raise ApiError(f"GET {path} exceeded {MAX_PAGES} pages of {PER_PAGE}")

    def list_caches(self) -> list[dict]:
        caches: list[dict] = []
        for page in range(1, MAX_PAGES + 1):
            data, _ = self.request(
                "GET", "/actions/caches",
                {"per_page": str(PER_PAGE), "page": str(page)})
            if not isinstance(data, dict) or not isinstance(data.get("actions_caches"), list):
                raise ApiError("GET /actions/caches did not return actions_caches")
            caches.extend(data["actions_caches"])
            if len(data["actions_caches"]) < PER_PAGE:
                return caches
        raise ApiError(f"GET /actions/caches exceeded {MAX_PAGES} pages of {PER_PAGE}")

    def open_pulls(self) -> tuple[set[int], set[str]]:
        pulls = self._pages("/pulls", {"state": "open"})
        numbers: set[int] = set()
        heads: set[str] = set()
        for pull in pulls:
            if not isinstance(pull, dict):
                raise ApiError("GET /pulls returned a non-object entry")
            number = pull.get("number")
            head = pull.get("head") or {}
            ref = head.get("ref") if isinstance(head, dict) else None
            if not isinstance(number, int):
                raise ApiError("GET /pulls returned a pull without a number")
            numbers.add(number)
            if isinstance(ref, str) and ref:
                heads.add(ref)
        return numbers, heads

    def branches(self) -> set[str]:
        items = self._pages("/branches")
        names: set[str] = set()
        for item in items:
            if not isinstance(item, dict) or not isinstance(item.get("name"), str):
                raise ApiError("GET /branches returned a branch without a name")
            names.add(item["name"])
        return names

    def delete_cache(self, cache_id: int) -> str:
        _, status = self.request(
            "DELETE", f"/actions/caches/{cache_id}", allow_404=True)
        if status == 404:
            return "missing"
        if status not in (200, 204):
            raise ApiError(f"DELETE /actions/caches/{cache_id} returned HTTP {status}")
        return "deleted"


def parse_time(value) -> datetime | None:
    if not isinstance(value, str) or not value:
        return None
    text = value.strip()
    if text.endswith("Z"):
        text = text[:-1] + "+00:00"
    try:
        parsed = datetime.fromisoformat(text)
    except ValueError:
        return None
    if parsed.tzinfo is None:
        parsed = parsed.replace(tzinfo=timezone.utc)
    return parsed.astimezone(timezone.utc)


def last_activity(cache: dict) -> datetime | None:
    stamps = [
        stamp for stamp in (
            parse_time(cache.get("last_accessed_at")),
            parse_time(cache.get("created_at")),
        ) if stamp is not None
    ]
    return max(stamps) if stamps else None


def plan_deletions(caches: list[dict], open_pull_numbers: set[int],
                   open_pull_heads: set[str], branches: set[str],
                   now: datetime, stale_days: int) -> tuple[list[Deletion], int]:
    protected = set(PROTECTED_BRANCHES)
    deletions: list[Deletion] = []
    kept = 0
    for cache in caches:
        try:
            cache_id = int(cache["id"])
            size = int(cache.get("size_in_bytes") or 0)
        except (KeyError, TypeError, ValueError) as error:
            raise ApiError("cache entry has no valid id or size") from error
        ref = str(cache.get("ref") or "")
        key = str(cache.get("key") or "")
        reason = None
        if ref.startswith("refs/heads/"):
            branch = ref[len("refs/heads/"):]
            if branch in protected or branch in open_pull_heads:
                kept += 1
                continue
            if branch not in branches:
                reason = "branch deleted"
            else:
                activity = last_activity(cache)
                if activity is None:
                    kept += 1
                    continue
                if now - activity > timedelta(days=stale_days):
                    reason = f"stale branch cache (older than {stale_days}d)"
                else:
                    kept += 1
                    continue
        else:
            match = PULL_REF_RE.match(ref)
            if not match:
                kept += 1
                continue
            number = int(match.group(1))
            if number in open_pull_numbers:
                kept += 1
                continue
            reason = f"PR #{number} is not open"
        deletions.append(Deletion(cache_id, ref, key, size, reason))
    deletions.sort(key=lambda item: (item.ref, item.cache_id))
    return deletions, kept


def human_bytes(value: int) -> str:
    size = float(value)
    for unit in ("B", "KiB", "MiB", "GiB", "TiB"):
        if size < 1024 or unit == "TiB":
            return f"{size:.2f} {unit}"
        size /= 1024
    return f"{value} B"


def run_hygiene(client: GitHubCacheClient, stale_days: int, apply: bool,
                now: datetime | None = None) -> tuple[list[Deletion], int, int, int]:
    # Fetch everything before deleting: a partial view could misclassify a
    # protected branch or an open pull request.
    caches = client.list_caches()
    open_numbers, open_heads = client.open_pulls()
    branches = client.branches()
    current = now or datetime.now(timezone.utc)
    deletions, kept = plan_deletions(
        caches, open_numbers, open_heads, branches, current, stale_days)

    total_bytes = sum(int(cache.get("size_in_bytes") or 0) for cache in caches)
    delete_bytes = sum(item.size for item in deletions)
    print(
        f"cache hygiene: {len(caches)} cache(s), {total_bytes} bytes "
        f"({human_bytes(total_bytes)}); plan: delete {len(deletions)} "
        f"cache(s), {delete_bytes} bytes ({human_bytes(delete_bytes)}), "
        f"keep {kept}")

    for item in deletions:
        action = "delete" if apply else "would delete"
        print(f"{action} id={item.cache_id} ref={item.ref} bytes={item.size} "
              f"reason={item.reason} key={item.key}")

    if not apply:
        print("dry-run: no caches deleted; pass --apply to delete")
        return deletions, kept, len(caches), total_bytes

    deleted_bytes = 0
    deleted_count = 0
    for item in deletions:
        outcome = client.delete_cache(item.cache_id)
        if outcome == "missing":
            print(f"already gone id={item.cache_id} ref={item.ref}")
            continue
        deleted_count += 1
        deleted_bytes += item.size
        print(f"deleted id={item.cache_id} ref={item.ref} bytes={item.size}")

    remaining = client.list_caches()
    remaining_bytes = sum(int(cache.get("size_in_bytes") or 0) for cache in remaining)
    print(
        f"deleted {deleted_count} cache(s), {deleted_bytes} bytes "
        f"({human_bytes(deleted_bytes)}); remaining {len(remaining)} cache(s), "
        f"{remaining_bytes} bytes ({human_bytes(remaining_bytes)})")
    return deletions, kept, len(remaining), remaining_bytes


def fail(message: str) -> int:
    print(f"::error::{message}", file=sys.stderr)
    return 2


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(
        description="Delete stale non-protected GitHub Actions caches.")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--apply", action="store_true",
                      help="delete the planned caches (default is dry-run)")
    mode.add_argument("--dry-run", action="store_true",
                      help="print the plan without deleting (default)")
    parser.add_argument("--stale-days", type=int, default=7,
                        help="delete caches on branches without an open PR after this many days (default 7)")
    parser.add_argument("--api-url",
                        default=os.environ.get("GITHUB_API_URL", "https://api.github.com"))
    parser.add_argument("--repository", default=os.environ.get("GITHUB_REPOSITORY", ""))
    parser.add_argument("--token", default=os.environ.get("GITHUB_TOKEN", ""))
    parser.add_argument("--self-test", action="store_true",
                        help="run the offline self-test and exit")
    args = parser.parse_args(argv)

    if args.self_test:
        return self_test()
    if args.stale_days < 1:
        return fail("--stale-days must be at least 1")
    if not REPOSITORY_RE.match(args.repository):
        return fail("--repository or GITHUB_REPOSITORY must be owner/repo")
    if not args.token:
        return fail("--token or GITHUB_TOKEN is required")

    client = GitHubCacheClient(args.api_url, args.repository, args.token)
    try:
        run_hygiene(client, args.stale_days, args.apply)
    except ApiError as error:
        return fail(str(error))
    return 0


# ---------------------------------------------------------------------------
# Self-test: an in-process fake GitHub API proves the protection rules and
# that a failed fetch stops before any DELETE.
# ---------------------------------------------------------------------------

SELF_TEST_NOW = datetime(2026, 12, 26, 16, 0, 0, tzinfo=timezone.utc)


def self_test_caches() -> list[dict]:
    def stamp(days: int) -> str:
        return (SELF_TEST_NOW - timedelta(days=days)).isoformat().replace("+00:00", "Z")

    def cache(cache_id: int, ref: str, key: str, days: int, size: int = 1000) -> dict:
        return {
            "id": cache_id,
            "ref": ref,
            "key": key,
            "size_in_bytes": size,
            "created_at": stamp(days),
            "last_accessed_at": stamp(days),
        }

    return [
        cache(101, "refs/heads/dev", "dotnet-cache-Linux-dev", 30),
        cache(102, "refs/heads/master", "dotnet-cache-Linux-master", 30),
        cache(103, "refs/heads/w16/ui-artifacts", "cache-open-pr-branch", 30),
        cache(104, "refs/heads/w16/open-branch", "cache-second-open-pr", 30),
        cache(105, "refs/heads/w16/deleted-branch", "cache-deleted-branch", 0),
        cache(106, "refs/heads/w16/stale-branch", "cache-stale-branch", 10),
        cache(107, "refs/heads/w16/fresh-branch", "cache-fresh-branch", 1),
        cache(108, "refs/pull/4364/merge", "setup-go-open-pr", 0),
        cache(109, "refs/pull/4360/merge", "setup-go-merged-pr", 0),
        cache(110, "refs/tags/v1", "cache-tag", 30),
        cache(111, "refs/heads/w16/stale-branch", "cache-stale-branch-second", 10),
    ]


class FakeGitHub:
    def __init__(self, fail_path: str = ""):
        self.caches = self_test_caches()
        self.deleted: list[int] = []
        self.fail_path = fail_path
        outer = self

        class Handler(BaseHTTPRequestHandler):
            def log_message(self, format, *args):
                pass

            def _send(self, status: int, payload=None):
                body = b"" if payload is None else json.dumps(payload).encode("utf-8")
                self.send_response(status)
                self.send_header("Content-Type", "application/json")
                self.send_header("Content-Length", str(len(body)))
                self.end_headers()
                if body:
                    self.wfile.write(body)

            def do_GET(self):
                parsed = urllib.parse.urlparse(self.path)
                query = urllib.parse.parse_qs(parsed.query)
                page = int(query.get("page", ["1"])[0])
                if parsed.path == "/repos/test/repo/pulls":
                    if page > 1:
                        self._send(200, [])
                        return
                    self._send(200, [
                        {"number": 4364, "head": {"ref": "w16/ui-artifacts"}},
                        {"number": 4368, "head": {"ref": "w16/open-branch"}},
                    ])
                    return
                if parsed.path == "/repos/test/repo/branches":
                    if outer.fail_path == "branches":
                        self._send(503, {"message": "unavailable"})
                        return
                    if page > 1:
                        self._send(200, [])
                        return
                    names = [
                        "dev", "master", "w16/ui-artifacts", "w16/open-branch",
                        "w16/stale-branch", "w16/fresh-branch",
                    ]
                    self._send(200, [{"name": name} for name in names])
                    return
                if parsed.path == "/repos/test/repo/actions/caches":
                    if page > 1:
                        self._send(200, {"total_count": len(outer.caches),
                                         "actions_caches": []})
                        return
                    self._send(200, {"total_count": len(outer.caches),
                                     "actions_caches": list(outer.caches)})
                    return
                self._send(404, {"message": "not found"})

            def do_DELETE(self):
                parsed = urllib.parse.urlparse(self.path)
                match = re.match(r"^/repos/test/repo/actions/caches/(\d+)$", parsed.path)
                if not match:
                    self._send(404, {"message": "not found"})
                    return
                cache_id = int(match.group(1))
                outer.caches = [c for c in outer.caches if int(c["id"]) != cache_id]
                outer.deleted.append(cache_id)
                self.send_response(204)
                self.end_headers()

        self.server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        self.thread = threading.Thread(target=self.server.serve_forever, daemon=True)

    @property
    def api_url(self) -> str:
        host, port = self.server.server_address
        return f"http://{host}:{port}"

    def __enter__(self):
        self.thread.start()
        return self

    def __exit__(self, exc_type, exc, tb):
        self.server.shutdown()
        self.server.server_close()
        self.thread.join(timeout=5)


def self_test() -> int:
    failures: list[str] = []

    def expect(condition: bool, message: str) -> None:
        if not condition:
            failures.append(message)

    with FakeGitHub() as fake:
        dry_client = GitHubCacheClient(fake.api_url, "test/repo", "token")
        deletions, kept, _, _ = run_hygiene(
            dry_client, 7, apply=False, now=SELF_TEST_NOW)
        expect(fake.deleted == [], "dry-run must not delete any cache")
        expect({d.cache_id for d in deletions} == {105, 106, 109, 111},
               f"dry-run plan mismatch: {[d.cache_id for d in deletions]}")
        expect(kept == 7, f"dry-run kept count mismatch: {kept}")
        expect(all(d.cache_id not in {101, 102, 103, 104, 107, 108, 110}
                   for d in deletions), "protected or fresh cache was planned for deletion")

    with FakeGitHub() as fake:
        client = GitHubCacheClient(fake.api_url, "test/repo", "token")
        deletions, kept, remaining_count, remaining_bytes = run_hygiene(
            client, 7, apply=True, now=SELF_TEST_NOW)
        expect(fake.deleted == [105, 106, 111, 109],
               f"apply deleted the wrong ids: {fake.deleted}")
        expect({d.cache_id for d in deletions} == {105, 106, 109, 111},
               "apply plan mismatch")
        expect(remaining_count == 7, f"remaining count mismatch: {remaining_count}")
        expect(remaining_bytes == 7000, f"remaining bytes mismatch: {remaining_bytes}")

    with FakeGitHub(fail_path="branches") as fake:
        client = GitHubCacheClient(fake.api_url, "test/repo", "token")
        try:
            run_hygiene(client, 7, apply=True, now=SELF_TEST_NOW)
            failures.append("failed branches fetch did not raise")
        except ApiError:
            pass
        expect(fake.deleted == [], "failed fetch must not delete any cache")

    if failures:
        for failure in failures:
            print(f"self-test: FAIL: {failure}", file=sys.stderr)
        print(f"self-test: {len(failures)} failure(s)", file=sys.stderr)
        return 1
    print("self-test: OK (4 planned deletions, 7 protected/fresh caches kept, "
          "failed fetch deletes nothing)")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
