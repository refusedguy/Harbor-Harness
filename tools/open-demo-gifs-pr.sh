#!/usr/bin/env bash
# tools/open-demo-gifs-pr.sh — open (or report) the PR that lands the GIFs the
# demo-gifs workflow published to the workflow-owned demo-gifs/regenerate branch.
#
# GitHub Actions cannot create pull requests when the repository's "Allow
# GitHub Actions to create and approve pull requests" setting is off; the
# workflow then records the branch and commit in a tracking issue instead. Run
# this helper locally with a maintainer gh token to open the same PR from that
# branch (pr-no-gifs allows it because the workflow owns the branch).
#
#   tools/open-demo-gifs-pr.sh [base-branch]     # default base: dev
set -euo pipefail

BASE="${1:-dev}"
BRANCH="demo-gifs/regenerate"

command -v gh >/dev/null || { echo "open-demo-gifs-pr: gh is required" >&2; exit 1; }
REPO="${GH_REPO:-$(gh repo view --json nameWithOwner -q .nameWithOwner)}"
[[ -n "$REPO" ]] || { echo "open-demo-gifs-pr: cannot determine repository (set GH_REPO)" >&2; exit 1; }

remote_sha="$(git ls-remote "https://github.com/$REPO.git" "refs/heads/$BRANCH" | awk '{print $1}')"
if [[ -z "$remote_sha" ]]; then
  echo "open-demo-gifs-pr: $REPO has no $BRANCH branch yet; run the demo-gifs workflow first" >&2
  exit 1
fi

existing="$(gh pr list --repo "$REPO" --head "$BRANCH" --state open --json number --jq '.[0].number // empty')"
if [[ -n "$existing" ]]; then
  echo "open-demo-gifs-pr: PR #$existing already tracks $BRANCH: https://github.com/$REPO/pull/$existing"
  exit 0
fi

body="$(printf '%s\n' \
  "The \`demo-gifs\` workflow published regenerated README GIFs to the workflow-owned branch \`$BRANCH\` at commit \`$remote_sha\`." \
  "" \
  "This PR lands the recorder output without bypassing \`pr-no-gifs\`; review the drift-gate table and the artifact from the workflow run that produced the commit." \
  "" \
  "Opened with \`tools/open-demo-gifs-pr.sh\` because GitHub Actions is not permitted to create pull requests in $REPO.")"

url="$(gh pr create --repo "$REPO" --base "$BASE" --head "$BRANCH" \
  --title "chore(demo): regenerate README GIFs" --body "$body")"
echo "open-demo-gifs-pr: opened $url"
