#!/usr/bin/env bash
# Merges Sonarr's develop branch into the current branch, keeping this fork's changes.
# Exit codes: 0 merged, 3 already up to date, 2 conflicts to resolve, 1 error.
set -euo pipefail
UPSTREAM_URL=${UPSTREAM_URL:-https://github.com/Sonarr/Sonarr}
UPSTREAM_BRANCH=${UPSTREAM_BRANCH:-develop}
cd "$(git rev-parse --show-toplevel)"

[ -z "$(git status --porcelain)" ] || { echo "Commit or stash your changes first." >&2; exit 1; }
if [ "$(git rev-parse --is-shallow-repository)" = true ]; then git fetch --unshallow origin; fi

git fetch --no-tags "$UPSTREAM_URL" "$UPSTREAM_BRANCH"
new=$(git rev-parse FETCH_HEAD)
if git merge-base --is-ancestor "$new" HEAD; then echo "Already up to date with $new."; exit 3; fi

echo "New upstream commits:"
git log --no-merges --format='  %h %ad %s' --date=short HEAD.."$new"
if ! git merge --no-edit -m "Merge Sonarr $UPSTREAM_BRANCH ($(git rev-parse --short "$new"))" "$new"; then
  echo "Conflicts:"; git diff --name-only --diff-filter=U
  exit 2
fi
"$(dirname "$0")/check-fork.sh"
