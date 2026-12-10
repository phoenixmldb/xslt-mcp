#!/usr/bin/env bash
# Refuses to pack a release whose engine pin is not the release version.
#
# Ported from phoenixmldb-xslt, where it exists because published PhoenixmlDb.Xslt 1.6.13
# depends on PhoenixmlDb.XQuery 1.6.12 — the XSLT tag was cut before the XQuery push. Nothing
# was "wrong" at pack time, since the pin was the latest published version, so a staleness
# check cannot catch it. Only an equality check can:
#
#   if this train is 1.8.0, every train-locked pin must read 1.8.0.
#
# A server-only patch is allowed on the same engine: tag vX.Y.Z is valid when every
# train-locked pin is X.Y.W with W <= Z. v3.3.1 on PhoenixmlDb.Xslt 3.3.0 ships a server fix
# without an engine release; v3.3.0 on 3.3.1, or v3.4.0 on 3.3.x, still fails. Major and minor
# must match exactly, because the server's major.minor names the engine train it carries.
#
# Why this repo needs it. `xslt-mcp` ships an MCP server that EMBEDS the engine: a user who
# installs xslt-mcp 1.8.0 is running whatever PhoenixmlDb.Xslt this pin names. Without an
# equality check the tool and the engine drift silently, which is exactly what happened — this
# repo sat pinned at 1.6.14 through the entire 1.7.0 train and nothing said so. check-pins.sh
# catches a pin that has fallen behind what is PUBLISHED; only this catches a pin that has
# fallen behind the train being released.
#
# Mark a pin with "check-pins: train-locked" in the comment above it to opt in. Packages on
# their own cadence are deliberately not locked.
set -uo pipefail

version="${1:-}"
props="${2:-Directory.Packages.props}"
[ -n "$version" ] || { echo "usage: check-release-train.sh <release-version> [props]"; exit 2; }
version="${version#v}"
# X.Y.Z with no leading zeros: "3.3.01" is not a version NuGet or git sorts the same way.
[[ "$version" =~ ^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$ ]] \
  || { echo "check-release-train: '$version' is not X.Y.Z (numbers without leading zeros)"; exit 2; }
[ -f "$props" ] || { echo "check-release-train: no $props here"; exit 2; }

# Which pins are train-locked. A marker locks the NEXT PhoenixmlDb PackageVersion line and
# nothing else. This used to be `grep -B8` above each pin, which also locked any pin landing
# within eight lines AFTER a marker — so adding a pin below a locked one would silently lock it
# too, and the release would then fail on a package that runs its own cadence. Anchoring to the
# following line removes a trap that only fires when someone edits this file months from now.
locked_ids=$(awk '
  /check-pins: train-locked/ { pending = 1 }
  /<PackageVersion Include="PhoenixmlDb[^"]*"/ {
    if (pending) { match($0, /Include="[^"]+"/); print substr($0, RSTART + 9, RLENGTH - 10); pending = 0 }
  }
' "$props")

# X.Y.W against X.Y.Z: true when major and minor are equal and W <= Z. Plain numeric parts only;
# anything else (a prerelease suffix, a 4-part CI version) is not a match, so it fails closed.
same_train_not_ahead() {
  local pin="$1" tag="$2"
  [[ "$pin" =~ ^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$ ]] || return 1
  local pmaj="${BASH_REMATCH[1]}" pmin="${BASH_REMATCH[2]}" ppat="${BASH_REMATCH[3]}"
  [[ "$tag" =~ ^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$ ]] || return 1
  local tmaj="${BASH_REMATCH[1]}" tmin="${BASH_REMATCH[2]}" tpat="${BASH_REMATCH[3]}"
  [ "$pmaj" -eq "$tmaj" ] && [ "$pmin" -eq "$tmin" ] && [ "$ppat" -le "$tpat" ]
}

fail=0 locked=0
while read -r id ver; do
  if ! printf '%s\n' "$locked_ids" | grep -qx -- "$id"; then
    echo "free  $id $ver (not train-locked)"
    continue
  fi
  locked=$((locked+1))
  if [ "$ver" = "$version" ]; then
    echo "ok    $id $ver == train $version"
  elif same_train_not_ahead "$ver" "$version"; then
    echo "ok    $id $ver: same train as $version, patch not ahead of it"
  else
    echo "FAIL  $id is pinned $ver but this release is $version (needs $version, or the same major.minor with a patch <= it)"
    echo "      Packing now ships a server whose engine is not the one this release tested."
    fail=1
  fi
done < <(grep -oE '<PackageVersion Include="(PhoenixmlDb[^"]*)" Version="([^"]+)"' "$props" \
         | sed -E 's/.*Include="([^"]+)" Version="([^"]+)".*/\1 \2/')

# Fails CLOSED: finding no train-locked pins is an error, not a pass. A check that silently
# verifies nothing is worse than no check, because it occupies the place where one would go.
if [ "$locked" -eq 0 ]; then
  echo "check-release-train: no train-locked pins found — mark them with 'check-pins: train-locked'"
  exit 2
fi
exit $fail
