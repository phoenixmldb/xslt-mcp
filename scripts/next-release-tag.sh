#!/usr/bin/env bash
# Prints the version to tag for engine train X.Y.Z, from the tags in the current repository.
#
# A tag is never reused, and a release never goes below one already made in the same train:
#   - no vX.Y.* tag yet               -> X.Y.Z
#   - highest vX.Y.H tag, H >= Z      -> X.Y.(H+1)
#   - highest vX.Y.H tag, H <  Z      -> X.Y.Z
# So with v3.3.0 and v3.3.2 tagged, engine train 3.3.1 is released as v3.3.3: the next patch
# above the highest, not the first gap. Tags of other trains are not looked at.
set -euo pipefail

train="${1:?usage: next-release-tag.sh <X.Y.Z>}"
num='(0|[1-9][0-9]*)'
[[ "$train" =~ ^$num\.$num\.$num$ ]] || { echo "next-release-tag: train '$train' is not X.Y.Z" >&2; exit 2; }
maj="${BASH_REMATCH[1]}" min="${BASH_REMATCH[2]}" pat="${BASH_REMATCH[3]}"

highest=-1
while read -r t; do
  [ -n "$t" ] || continue
  # Every tag of this train must be plain vX.Y.Z: a prerelease or a leading zero (v3.3.5-rc.1,
  # v3.3.07) means the train's history is not what this script can reason about. Stop.
  if ! [[ "$t" =~ ^v$maj\.$min\.$num$ ]]; then
    echo "next-release-tag: tag '$t' in train $maj.$min is not a plain vX.Y.Z; resolve it by hand" >&2
    exit 2
  fi
  p="${BASH_REMATCH[1]}"
  [ "$p" -gt "$highest" ] && highest="$p"
done < <(git tag -l "v$maj.$min.*")

if [ "$highest" -ge "$pat" ]; then
  echo "$maj.$min.$((highest + 1))"
else
  echo "$maj.$min.$pat"
fi
