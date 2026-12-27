#!/usr/bin/env bash
# tools/worktree-ops.sh — safe worktree lifecycle helper for Harbor agents.
#
# Creates agent worktrees under ${HARBOR_WORKTREE_ROOT:-/home/nbook/Projects/tmp}
# as harbor-<slug>, reports their state, and removes only clean worktrees whose
# branch is merged into origin/dev (or whose --pr N is MERGED).
#
# Default branch name for `new <slug>` is `work/<slug>`; override with
# --branch B. Base ref defaults to origin/dev.
#
# Usage:
#   tools/worktree-ops.sh new <slug> [--branch B] [--base origin/dev]
#   tools/worktree-ops.sh clean <path|slug> [--dry-run] [--force]
#       [--pr N] [--delete-remote]
#   tools/worktree-ops.sh sweep [--dry-run] [--apply]
#
# new:
#   Fetches origin dev, refuses an existing worktree path or branch (local or
#   origin/<branch>), adds the worktree, and prints its path and branch.
#
# clean:
#   Refuses the main worktree, detached HEAD, dirty/untracked worktrees (unless
#   --force), and branches not merged into origin/dev (unless --pr N is MERGED
#   and its headRefName matches). Deletes the local branch, prunes worktree
#   metadata, and only deletes the merged remote branch with --delete-remote.
#   --force overrides only the dirty/untracked guard, never the merge proof.
#   --dry-run prints the plan and mutates nothing (no fetch/remove/delete).
#   Re-running after a clean removal is a no-op success.
#
# sweep:
#   Lists every worktree under the worktree root with path, branch, HEAD,
#   dirty state, merged state, and eligibility. --dry-run (or no flag) only
#   reports; --apply removes eligible ones with the same safety checks as
#   clean. The current worktree is never removed.
#
# Environment: HARBOR_WORKTREE_ROOT (default /home/nbook/Projects/tmp),
#   HARBOR_REPO_DIR (default: git root of the current directory),
#   HARBOR_GITHUB_REPO (default refusedguy/Harbor-Harness, for --pr).
# Exit codes: 0 success/eligible, 1 refused or failed, 2 usage error.
set -euo pipefail

ROOT="${HARBOR_WORKTREE_ROOT:-/home/nbook/Projects/tmp}"
ROOT="${ROOT%/}"
ROOT="$(realpath -m "$ROOT" 2>/dev/null || printf '%s\n' "$ROOT")"
GITHUB_REPO="${HARBOR_GITHUB_REPO:-refusedguy/Harbor-Harness}"
BASE_DEFAULT="origin/dev"
BRANCH_PREFIX="work/"
PRIMARY_WORKTREE=""
declare -a WT_PATHS=()
declare -A WT_BRANCH=()
declare -A WT_IS_MAIN=()

usage() {
  cat <<'EOF'
worktree-ops.sh — safe worktree lifecycle helper.

Usage:
  worktree-ops.sh new <slug> [--branch B] [--base origin/dev]
  worktree-ops.sh clean <path|slug> [--dry-run] [--force] [--pr N] [--delete-remote]
  worktree-ops.sh sweep [--dry-run] [--apply]

new:
  Fetch origin dev and create <root>/harbor-<slug> on branch work/<slug>
  (override with --branch B) from --base (default origin/dev).
  Refuses an existing path or branch.

clean:
  Remove a clean worktree whose branch is merged into origin/dev (or whose
  --pr N is MERGED), delete the local branch, and prune. --force overrides
  only the dirty/untracked refusal. --delete-remote also deletes the merged
  origin/<branch>. --dry-run prints the plan without mutating anything.

sweep:
  Report all worktrees under the root. --apply removes eligible ones;
  --dry-run or no flag reports only. The current worktree is never removed.

Environment:
  HARBOR_WORKTREE_ROOT  worktree root (default /home/nbook/Projects/tmp)
  HARBOR_REPO_DIR       repository to operate on (default: current git root)
  HARBOR_GITHUB_REPO    repo for --pr lookup (default refusedguy/Harbor-Harness)

Exit codes: 0 success/eligible, 1 refused or failed, 2 usage error.
EOF
}

die_usage() {
  echo "worktree-ops: $*" >&2
  echo "try: worktree-ops.sh --help" >&2
  exit 2
}

die() {
  echo "worktree-ops: $*" >&2
  exit 1
}

resolve_repo() {
  if [ -n "${HARBOR_REPO_DIR:-}" ]; then
    REPO="$HARBOR_REPO_DIR"
  else
    REPO="$(git rev-parse --show-toplevel 2>/dev/null || true)"
  fi
  if [ -z "$REPO" ] || [ ! -d "$REPO" ]; then
    die "not inside a git repository (set HARBOR_REPO_DIR)"
  fi
  REPO="$(realpath -m "$REPO")"
}

normalize_path() {
  realpath -m "$1" 2>/dev/null || printf '%s\n' "$1"
}

load_worktrees() {
  WT_PATHS=()
  WT_BRANCH=()
  WT_IS_MAIN=()
  local cur="" branch="" first=1
  while IFS= read -r line || [ -n "$line" ]; do
    if [[ "$line" == "worktree "* ]]; then
      if [ -n "$cur" ]; then
        WT_PATHS+=("$cur")
        WT_BRANCH["$cur"]="$branch"
        WT_IS_MAIN["$cur"]="$first"
        first=0
      fi
      cur="${line#worktree }"
      branch=""
    elif [[ "$line" == "branch "* ]]; then
      branch="${line#branch }"
      branch="${branch#refs/heads/}"
    fi
  done < <(git -C "$REPO" worktree list --porcelain)
  if [ -n "$cur" ]; then
    WT_PATHS+=("$cur")
    WT_BRANCH["$cur"]="$branch"
    WT_IS_MAIN["$cur"]="$first"
  fi
  if [ "${#WT_PATHS[@]}" -gt 0 ]; then
    PRIMARY_WORKTREE="${WT_PATHS[0]}"
  else
    PRIMARY_WORKTREE=""
  fi
}

validate_slug() {
  local slug="$1"
  if [[ ! "$slug" =~ ^[A-Za-z0-9][A-Za-z0-9._-]*$ ]]; then
    die_usage "invalid slug '$slug' (use letters, digits, dot, underscore, hyphen; no slashes)"
  fi
}

branch_exists_anywhere() {
  local branch="$1"
  if git -C "$REPO" show-ref --verify --quiet "refs/heads/$branch"; then
    return 0
  fi
  if git -C "$REPO" show-ref --verify --quiet "refs/remotes/origin/$branch"; then
    return 0
  fi
  return 1
}

cmd_new() {
  local slug="" branch="" base="$BASE_DEFAULT"
  while [ "$#" -gt 0 ]; do
    case "$1" in
      --branch)
        [ "$#" -ge 2 ] || die_usage "new: --branch needs a value"
        branch="$2"; shift 2 ;;
      --branch=*) branch="${1#--branch=}"; shift ;;
      --base)
        [ "$#" -ge 2 ] || die_usage "new: --base needs a value"
        base="$2"; shift 2 ;;
      --base=*) base="${1#--base=}"; shift ;;
      -h|--help) usage; exit 0 ;;
      -*) die_usage "new: unknown option '$1'" ;;
      *)
        if [ -n "$slug" ]; then die_usage "new: unexpected argument '$1'"; fi
        slug="$1"; shift ;;
    esac
  done
  [ -n "$slug" ] || die_usage "new: <slug> is required"
  validate_slug "$slug"
  resolve_repo
  if [ -z "$branch" ]; then
    branch="${BRANCH_PREFIX}${slug}"
  fi
  local path
  path="$(normalize_path "$ROOT/harbor-$slug")"
  if [ -e "$path" ]; then
    die "worktree path already exists: $path"
  fi
  if branch_exists_anywhere "$branch"; then
    die "branch already exists: $branch"
  fi
  echo "worktree-ops: fetching origin dev"
  if ! git -C "$REPO" fetch origin dev --quiet; then
    die "git fetch origin dev failed"
  fi
  if branch_exists_anywhere "$branch" || git -C "$REPO" ls-remote --exit-code --heads origin "$branch" >/dev/null 2>&1; then
    die "branch already exists: $branch"
  fi
  if ! git -C "$REPO" rev-parse --verify --quiet "${base}^{commit}" >/dev/null; then
    die "base ref does not exist: $base"
  fi
  if ! mkdir -p "$ROOT"; then
    die "cannot create worktree root: $ROOT"
  fi
  if ! git -C "$REPO" worktree add -b "$branch" "$path" "$base"; then
    die "git worktree add failed for $path ($branch from $base)"
  fi
  echo "created worktree: $path"
  echo "branch: $branch (from $base)"
}

fetch_origin_dev() {
  if ! git -C "$REPO" fetch origin dev --quiet; then
    die "git fetch origin dev failed"
  fi
}

require_origin_dev() {
  if ! git -C "$REPO" rev-parse --verify --quiet "origin/dev^{commit}" >/dev/null; then
    die "origin/dev ref is missing; run without --dry-run or fetch origin dev first"
  fi
}

worktree_dirty_state() {
  local path="$1"
  if [ ! -d "$path" ]; then
    printf 'missing\n'
    return 0
  fi
  local status
  if ! status="$(git -C "$path" status --porcelain=v1 2>/dev/null)"; then
    printf 'unknown\n'
    return 0
  fi
  if [ -n "$status" ]; then
    printf 'dirty\n'
  else
    printf 'clean\n'
  fi
}

branch_merged_into_dev() {
  local branch="$1"
  if git -C "$REPO" merge-base --is-ancestor "$branch" origin/dev 2>/dev/null; then
    return 0
  fi
  return 1
}

pr_is_merged() {
  local pr="$1" branch="$2"
  if ! command -v gh >/dev/null 2>&1; then
    die "gh CLI is required for --pr $pr"
  fi
  local out
  if ! out="$(gh pr view "$pr" --repo "$GITHUB_REPO" --json state,headRefName --jq '[.state, .headRefName] | @tsv' 2>&1)"; then
    die "gh pr view $pr failed: $out"
  fi
  local state head
  state="$(printf '%s\n' "$out" | head -n 1 | cut -f1)"
  head="$(printf '%s\n' "$out" | head -n 1 | cut -f2- || true)"
  if [ "$state" != "MERGED" ]; then
    echo "worktree-ops: PR #$pr state is '$state' (not MERGED)" >&2
    return 1
  fi
  if [ -n "$head" ] && [ "$head" != "$branch" ]; then
    echo "worktree-ops: PR #$pr head branch '$head' does not match worktree branch '$branch'" >&2
    return 1
  fi
  return 0
}

# clean_target TARGET DRY_RUN FORCE PR DELETE_REMOTE SKIP_FETCH [quiet]
clean_target() {
  local target="$1" dry_run="$2" force="$3" pr="$4" delete_remote="$5" skip_fetch="$6" quiet="${7:-0}"
  local slug="" path="" branch="" found=0 is_main=0
  if [[ "$target" != */* ]] && [ ! -d "$target" ]; then
    slug="$target"
    path="$(normalize_path "$ROOT/harbor-$slug")"
  else
    path="$(normalize_path "$target")"
  fi

  load_worktrees
  local entry
  for entry in "${WT_PATHS[@]}"; do
    if [ "$entry" = "$path" ]; then
      found=1
      branch="${WT_BRANCH[$entry]}"
      if [ "${WT_IS_MAIN[$entry]}" = "1" ]; then is_main=1; fi
      break
    fi
  done

  if [ "$is_main" = "1" ]; then
    echo "worktree-ops: refusing main/primary worktree: $path" >&2
    return 1
  fi

  if [ "$found" = "1" ]; then
    if [ -z "$branch" ]; then
      echo "worktree-ops: refusing detached HEAD worktree (no local branch to track): $path" >&2
      return 1
    fi
  else
    # Re-runnable path: metadata may already be gone. Try the default branch
    # for harbor-<slug> paths when no worktree entry remains.
    local base
    base="$(basename "$path")"
    if [ -z "$slug" ] && [[ "$base" == harbor-* ]]; then
      slug="${base#harbor-}"
    fi
    if [ -n "$slug" ]; then
      branch="${BRANCH_PREFIX}${slug}"
    fi
    if [ -z "$branch" ] || ! git -C "$REPO" show-ref --verify --quiet "refs/heads/$branch"; then
      if [ "$quiet" = "1" ]; then
        echo "worktree-ops: nothing to clean for $target (already removed)"
      else
        echo "worktree-ops: nothing to clean for $target (worktree and branch already gone)"
      fi
      return 0
    fi
    echo "worktree-ops: worktree metadata absent; cleaning merged local branch $branch only"
  fi

  local dirty
  dirty="$(worktree_dirty_state "$path")"
  if [ "$dirty" = "dirty" ] || [ "$dirty" = "unknown" ]; then
    if [ "$dirty" = "unknown" ]; then
      echo "worktree-ops: refusing worktree with unreadable git status: $path" >&2
      return 1
    fi
    if [ "$force" = "1" ]; then
      echo "worktree-ops: warning: worktree is dirty/untracked; --force allows removal: $path"
    else
      echo "worktree-ops: refusing dirty/untracked worktree: $path (commit/stash or pass --force)" >&2
      return 1
    fi
  fi

  if [ -n "$pr" ]; then
    if ! pr_is_merged "$pr" "$branch"; then
      return 1
    fi
  else
    if [ "$dry_run" != "1" ] && [ "$skip_fetch" != "1" ]; then
      fetch_origin_dev
    fi
    require_origin_dev
    if ! branch_merged_into_dev "$branch"; then
      echo "worktree-ops: refusing unmerged branch '$branch' (not merged into origin/dev; pass --pr N if the PR is MERGED)" >&2
      return 1
    fi
  fi

  if [ "$found" = "1" ]; then
    if [ "$dry_run" = "1" ]; then
      echo "dry-run: would remove worktree $path"
    else
      echo "removing worktree: $path"
      if [ -d "$path" ]; then
        if [ "$dirty" = "dirty" ] && [ "$force" = "1" ]; then
          if ! git -C "$REPO" worktree remove --force "$path"; then
            echo "worktree-ops: git worktree remove failed for $path" >&2
            return 1
          fi
        else
          if ! git -C "$REPO" worktree remove "$path"; then
            echo "worktree-ops: git worktree remove failed for $path" >&2
            return 1
          fi
        fi
      else
        if ! git -C "$REPO" worktree prune; then
          echo "worktree-ops: git worktree prune failed" >&2
          return 1
        fi
      fi
    fi
  fi

  if git -C "$REPO" show-ref --verify --quiet "refs/heads/$branch"; then
    if [ "$dry_run" = "1" ]; then
      echo "dry-run: would delete local branch $branch"
    else
      echo "deleting local branch: $branch"
      if ! git -C "$REPO" branch -D "$branch"; then
        echo "worktree-ops: git branch -D failed for $branch" >&2
        return 1
      fi
    fi
  fi

  if [ "$dry_run" != "1" ]; then
    if ! git -C "$REPO" worktree prune; then
      echo "worktree-ops: git worktree prune failed" >&2
      return 1
    fi
    if [ "$delete_remote" = "1" ]; then
      if git -C "$REPO" show-ref --verify --quiet "refs/remotes/origin/$branch"; then
        echo "deleting remote branch: origin/$branch"
        if ! git -C "$REPO" push origin --delete "$branch"; then
          echo "worktree-ops: failed to delete remote branch origin/$branch" >&2
          return 1
        fi
      else
        echo "remote branch origin/$branch not present; skipping"
      fi
    fi
  elif [ "$delete_remote" = "1" ]; then
    if git -C "$REPO" show-ref --verify --quiet "refs/remotes/origin/$branch"; then
      echo "dry-run: would delete remote branch origin/$branch"
    else
      echo "dry-run: remote branch origin/$branch not present; would skip"
    fi
  fi

  if [ "$dry_run" = "1" ]; then
    echo "dry-run: eligible to clean $branch"
  else
    echo "cleaned worktree/branch: $branch"
  fi
  return 0
}

cmd_clean() {
  local target="" dry_run=0 force=0 pr="" delete_remote=0
  while [ "$#" -gt 0 ]; do
    case "$1" in
      --dry-run) dry_run=1; shift ;;
      --force) force=1; shift ;;
      --pr)
        [ "$#" -ge 2 ] || die_usage "clean: --pr needs a value"
        pr="$2"; shift 2 ;;
      --pr=*) pr="${1#--pr=}"; shift ;;
      --delete-remote) delete_remote=1; shift ;;
      -h|--help) usage; exit 0 ;;
      -*) die_usage "clean: unknown option '$1'" ;;
      *)
        if [ -n "$target" ]; then die_usage "clean: unexpected argument '$1'"; fi
        target="$1"; shift ;;
    esac
  done
  [ -n "$target" ] || die_usage "clean: <path|slug> is required"
  if [ -n "$pr" ] && [[ ! "$pr" =~ ^[0-9]+$ ]]; then
    die_usage "clean: --pr expects a pull request number, got '$pr'"
  fi
  resolve_repo
  if ! clean_target "$target" "$dry_run" "$force" "$pr" "$delete_remote" 0; then
    exit 1
  fi
}

cmd_sweep() {
  local dry_run=1 apply=0 dry_seen=0 apply_seen=0
  while [ "$#" -gt 0 ]; do
    case "$1" in
      --dry-run) dry_run=1; dry_seen=1; shift ;;
      --apply) apply=1; apply_seen=1; shift ;;
      -h|--help) usage; exit 0 ;;
      *) die_usage "sweep: unknown argument '$1'" ;;
    esac
  done
  if [ "$dry_seen" = "1" ] && [ "$apply_seen" = "1" ]; then
    die_usage "sweep: choose --dry-run or --apply, not both"
  fi
  resolve_repo
  if [ "$apply" = "1" ]; then
    fetch_origin_dev
  fi
  require_origin_dev
  load_worktrees
  local current
  current="$(normalize_path "$(git rev-parse --show-toplevel)")"
  local mode="dry-run"
  if [ "$apply" = "1" ]; then mode="apply"; fi
  echo "worktree sweep ($mode) under $ROOT"
  printf '%-50s %-32s %-10s %-7s %-7s %s\n' "PATH" "BRANCH" "HEAD" "DIRTY" "MERGED" "STATUS"
  declare -a eligible=()
  local path branch head dirty merged status
  for path in "${WT_PATHS[@]}"; do
    case "$path" in
      "$ROOT"/*) ;;
      *) continue ;;
    esac
    branch="${WT_BRANCH[$path]}"
    head="$(git -C "$REPO" rev-parse --short "$path" 2>/dev/null || printf 'missing')"
    dirty="$(worktree_dirty_state "$path")"
    merged="no"
    status="eligible"
    if [ "$path" = "$current" ]; then
      status="current"
    elif [ "${WT_IS_MAIN[$path]}" = "1" ]; then
      status="main"
    elif [ -z "$branch" ]; then
      status="detached"
    else
      if branch_merged_into_dev "$branch"; then
        merged="yes"
      fi
      if [ "$dirty" = "dirty" ] || [ "$dirty" = "unknown" ]; then
        status="dirty"
      elif [ "$merged" != "yes" ]; then
        status="unmerged"
      fi
    fi
    if [ "$status" = "eligible" ]; then
      eligible+=("$path")
    fi
    printf '%-50s %-32s %-10s %-7s %-7s %s\n' \
      "$path" "${branch:--}" "${head:-missing}" "$dirty" "$merged" "$status"
  done
  if [ "${#eligible[@]}" -eq 0 ]; then
    echo "eligible worktrees: 0"
    return 0
  fi
  echo "eligible worktrees: ${#eligible[@]}"
  if [ "$apply" != "1" ]; then
    for path in "${eligible[@]}"; do
      if ! clean_target "$path" 1 0 "" 0 1 0; then
        echo "worktree-ops: sweep dry-run could not clean $path" >&2
      fi
    done
    return 0
  fi
  local failed=0
  for path in "${eligible[@]}"; do
    if ! clean_target "$path" 0 0 "" 0 1 0; then
      failed=$((failed + 1))
    fi
  done
  if [ "$failed" -gt 0 ]; then
    echo "worktree-ops: sweep apply failed for $failed worktree(s)" >&2
    return 1
  fi
  return 0
}

cmd="${1:-}"
if [ -z "$cmd" ]; then
  usage >&2
  exit 2
fi
case "$cmd" in
  new) shift; cmd_new "$@" ;;
  clean) shift; cmd_clean "$@" ;;
  sweep) shift; cmd_sweep "$@" ;;
  -h|--help|help) usage; exit 0 ;;
  *) die_usage "unknown command '$cmd'" ;;
esac
