#!/usr/bin/env bash
# Moves a branch that still has tests/fixtures/golden.lock.json onto the lock of one file per golden
# file (#2085), in one go:
#   1. merges origin/main (or the ref given as $1) without committing;
#   2. takes main's deletion of tests/fixtures/golden.lock.json;
#   3. seals exactly the golden files the branch changes compared with main, which are the ones whose
#      lock file disagrees after the merge;
#   4. runs `integrity check --base <main>`;
#   5. commits the merge, signed.
# Any other conflict stops the script before the commit; resolve it, then run the script again with
# --continue to do steps 2 to 5 on the merge in progress.
#
# Usage, from anywhere in the working tree of the branch:
#   tooling/golden/migrate-lock.sh [<main ref>]           # default origin/main
#   tooling/golden/migrate-lock.sh --continue [<main ref>]
set -euo pipefail

continue=0
if [ "${1:-}" = "--continue" ]; then
  continue=1
  shift
fi
main=${1:-origin/main}
lock=tests/fixtures/golden.lock.json

cd "$(git rev-parse --show-toplevel)"

if [ $continue = 0 ]; then
  if [ -n "$(git status --porcelain --untracked-files=no)" ]; then
    echo "migrate-lock: the working tree has uncommitted changes; commit or stash them first" >&2
    exit 1
  fi

  [ "$main" = "origin/main" ] && git fetch --quiet origin main
  git merge --no-commit --no-ff "$main" >/dev/null 2>&1 || true
  if ! git rev-parse --quiet --verify MERGE_HEAD >/dev/null; then
    echo "migrate-lock: nothing to merge; $main is already part of $(git branch --show-current)" >&2
    exit 0
  fi
else
  git rev-parse --quiet --verify MERGE_HEAD >/dev/null || { echo "migrate-lock: no merge in progress to continue" >&2; exit 1; }
fi

# Main deleted the single lock; the branch's changes to it are replaced by the lock files sealed below.
if git ls-files --error-unmatch "$lock" >/dev/null 2>&1 || [ -e "$lock" ]; then
  git rm --quiet --force "$lock"
fi

others=$(git diff --name-only --diff-filter=U)
if [ -n "$others" ]; then
  echo "migrate-lock: resolve these conflicts, git add them, then run: $0 --continue $main" >&2
  echo "$others" | sed 's/^/  /' >&2
  exit 1
fi

echo "migrate-lock: building the tooling"
dotnet build Polypiler.Tooling -c Release --nologo -v q >/dev/null
tooling() { dotnet run --project Polypiler.Tooling -c Release --no-build -- "$@"; }

# After the merge, main's lock files are right for main's golden files, so a golden file whose lock
# file disagrees - changed, added or removed - is one the branch changes.
mapfile -t goldens < <(tooling integrity check 2>&1 \
  | sed -n "s/.*golden file '\(.*\)' was modified: \(not in the golden lock\|hash differs from the golden lock\|missing on disk\)$/\1/p" \
  | sort -u)

changed=$(git diff --name-only --cached "$main" -- tests/fixtures tests/vectors)
for path in "${goldens[@]}"; do
  if ! grep -qxF "$path" <<<"$changed"; then
    echo "migrate-lock: '$path' disagrees with its lock but the branch does not change it; is $main up to date?" >&2
    exit 1
  fi
done

if [ ${#goldens[@]} -gt 0 ]; then
  tooling integrity seal "${goldens[@]}"
  git add --all tests/fixtures/golden.lock
fi

tooling integrity check --base "$main"
git -c core.commentChar=";" commit --quiet -S --no-edit
echo "migrate-lock: merged $main and sealed ${#goldens[@]} golden files; push when ready"
