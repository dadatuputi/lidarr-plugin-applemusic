#!/usr/bin/env bash
# Lists the Lidarr versions to test and which of them have not been alerted on yet.
#
# Versions come from linuxserver/docker-lidarr's git tags, one per published image, because an image is
# what gets tested. (Docker Hub refuses to page through this many tags anonymously.)
#   X-lsN          Lidarr's stable (master) release X, image tag version-X
#   develop-X-lsN  Lidarr's develop release X, image tag develop-version-X
# A version counts as already alerted when an issue labelled lidarr-update carries its marker (see
# report.sh), so there is no state file to maintain. A develop release that is later promoted to
# stable is alerted again, since that is when most people get it.
#
# Env: MIN_LIDARR_VERSION, CHANNELS (space separated: stable develop nightly), KEEP_NEWEST,
#      GITHUB_REPOSITORY, GH_TOKEN
# Prints, as GITHUB_OUTPUT lines:
#   matrix=[{"version","channels":[...],"image"}]   oldest supported version plus the newest KEEP_NEWEST
#   new=[{"version","channel"}]                     not alerted yet, oldest first
set -euo pipefail

image=lscr.io/linuxserver/lidarr

tags=$(git ls-remote --tags --refs https://github.com/linuxserver/docker-lidarr.git | sed 's:.*refs/tags/::')

# "channel version" for every published version of the watched channels
listed=$(for channel in $CHANNELS; do
  if [ "$channel" = stable ]; then prefix=""; else prefix=$channel-; fi
  sed -nE "s/^$prefix([0-9]+(\.[0-9]+){3})-ls[0-9]+\$/$channel \1/p" <<< "$tags"
done | sort -u)

alerted=$(gh api --paginate "repos/$GITHUB_REPOSITORY/issues?labels=lidarr-update&state=all&per_page=100" --jq '.[].body // ""' |
  { grep -oE '<!-- lidarr-update [a-z]+ [0-9.]+ -->' || true; } | awk '{print $3 ":" $4}' | sort -u | jq -Rn '[inputs]')

result=$(jq -Rn --arg min "$MIN_LIDARR_VERSION" --argjson keep "$KEEP_NEWEST" --argjson alerted "$alerted" --arg image "$image" '
  def num: split(".") | map(tonumber);
  [inputs | select(. != "") | split(" ") | {channel: .[0], version: .[1]} | select((.version | num) >= ($min | num))]
  | sort_by(.version | num)
  | {
      matrix: (
        group_by(.version | num)
        | map({version: .[0].version, channels: map(.channel)})
        | map(. + {image: ($image + ":" + (if .channels | index("stable") then "" else .channels[0] + "-" end) + "version-" + .version)})
        | if length > $keep + 1 then .[:1] + .[-$keep:] else . end),
      new: map(select(.version != $min and (("\(.channel):\(.version)") as $k | $alerted | index($k) | not)))
    }' <<< "$listed")

# If the oldest supported version is missing, the listing is broken: say so rather than report "nothing new".
jq -e --arg min "$MIN_LIDARR_VERSION" '.matrix[0].version == $min' <<< "$result" > /dev/null ||
  { echo "Lidarr $MIN_LIDARR_VERSION not found among the linuxserver tags; the tag scheme may have changed" >&2; exit 1; }

jq -r '"matrix=\(.matrix | tojson)", "new=\(.new | tojson)"' <<< "$result"
