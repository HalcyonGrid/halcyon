#!/usr/bin/env bash
# Whether CI has passed on the files of the commit that is checked out: the release workflow's gate (.github/workflows/cd.yaml).
#
# It has when the check "CI passed" (.github/workflows/ci.yaml) succeeded on the commit itself, or on a parent whose files are the same. The parent is
# the usual case: a release is tagged on the merge commit of its pull request, and the check of a pull request is on the branch's last commit.
#
#   GH_TOKEN=... GITHUB_REPOSITORY=HalcyonGrid/halcyon eng/ci_passed.sh [commit]     (needs git, gh, and the commit's parents: fetch-depth 2)
set -euo pipefail

commit="$(git rev-parse --verify "${1:-HEAD}^{commit}")"
tree="$(git rev-parse "${commit}^{tree}")"
candidates=("${commit}")
for parent in $(git rev-parse "${commit}^@"); do
  if [ "$(git rev-parse "${parent}^{tree}")" = "${tree}" ]; then
    candidates+=("${parent}")
  fi
done

for candidate in "${candidates[@]}"; do
  passed="$(gh api --method GET "repos/${GITHUB_REPOSITORY}/commits/${candidate}/check-runs" -f check_name="CI passed" -f filter=latest \
    --jq '[.check_runs[] | select(.app.slug == "github-actions" and .conclusion == "success")] | length')"
  if [ "${passed}" -gt 0 ]; then
    echo "CI passed on ${candidate}, which has the files of ${commit}."
    exit 0
  fi
  echo "CI has not passed on ${candidate}."
done

echo "::error::CI has not passed on the files of ${commit}. Let CI pass on it (re-run what failed), then re-run this workflow."
exit 1
