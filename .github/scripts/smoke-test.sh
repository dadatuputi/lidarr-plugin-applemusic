#!/usr/bin/env bash
# Runs the plugin in a throwaway Lidarr container and checks it works end to end.
#
# Usage: smoke-test.sh IMAGE ZIP_DIR RESULT_JSON
#   ZIP_DIR holds the plugin's release zips. Needs TEST_PLAYLIST (a public Apple Music playlist URL).
# Writes {version, runtime, checks: {name: "pass"|"fail"|"skipped"}, log} and exits 1 if any check did not pass.
# Writes nothing if the image cannot be downloaded or its container not started, because that says nothing about the plugin.
set -uo pipefail

image=$1
zips=$(realpath "$2")
result=$(realpath -m "$3")
work=$(mktemp -d)
name=lidarr-smoke-$$
base=http://localhost:8686/api/v1
version="" runtime="" key=""
checks='{"installable":"skipped","starts":"skipped","loads":"skipped","version":"skipped","reads":"skipped","syncs":"skipped"}'

record() { # check pass|fail message
  checks=$(jq -c --arg k "$1" --arg v "$2" '.[$k] = $v' <<< "$checks")
  if [ "$2" = pass ]; then echo "PASS $1: $3"; else echo "::error title=$1 failed on ${version:-$image}::$3"; fi
}

api() { curl -sS --max-time 180 -H "X-Api-Key: $key" -H 'Content-Type: application/json' "$@"; }

finish() {
  # Runs once, on every exit path.
  local log
  log=$(docker logs "$name" 2>&1 | grep -iE 'plugin|apple|error|exception|fatal' | tail -40)
  echo "::group::Lidarr log (filtered)"; echo "$log"; echo "::endgroup::"
  docker rm -f "$name" > /dev/null 2>&1
  jq -n --arg version "$version" --arg runtime "$runtime" --argjson checks "$checks" --arg log "$log" \
    '{version: $version, runtime: $runtime, checks: $checks, log: $log}' > "$result"
  jq -e 'all(.checks[]; . == "pass")' "$result" > /dev/null || exit 1
  exit 0
}

pulled=false
for i in 1 2 3; do docker pull -q "$image" && pulled=true && break; sleep $((i * 10)); done
if [ $pulled = false ]; then echo "::error title=Not tested::Could not download $image"; exit 1; fi

mkdir -p "$work/config/plugins/dadatuputi/lidarr-plugin-applemusic" "$work/music"
docker create --name "$name" -p 8686:8686 -e PUID="$(id -u)" -e PGID="$(id -g)" -e TZ=Etc/UTC \
  -v "$work/config:/config" -v "$work/music:/music" "$image" > /dev/null ||
  { echo "::error title=Not tested::Could not create a container from $image"; exit 1; }
trap finish EXIT

# installable: System > Plugins only offers a release that has a zip named for Lidarr's own .NET version.
docker cp -q "$name:/app/lidarr/bin/Lidarr.runtimeconfig.json" "$work/runtimeconfig.json"
runtime=$(jq -r '.runtimeOptions | (.includedFrameworks // [.framework])[] | select(.name == "Microsoft.NETCore.App") | .version | split(".")[0]' "$work/runtimeconfig.json")
zip=$(find "$zips" -name "*net$runtime.0.zip" | head -1)
if [ -n "$runtime" ] && [ -n "$zip" ]; then
  record installable pass "$(basename "$zip")"
else
  record installable fail "Lidarr runs .NET ${runtime:-unknown} but there is no *.net${runtime:-?}.0.zip, so its Plugins page will not offer the plugin"
  # Still run what we have, to learn whether the code itself works.
  zip=$(find "$zips" -name '*.zip' | sort | tail -1)
fi

unzip -qo "$zip" -d "$work/config/plugins/dadatuputi/lidarr-plugin-applemusic" || exit 1
docker start "$name" > /dev/null ||
  { trap - EXIT; docker rm -f "$name" > /dev/null 2>&1; echo "::error title=Not tested::Could not start a container from $image"; exit 1; }

for _ in $(seq 1 360); do
  key=$(sed -n 's:.*<ApiKey>\(.*\)</ApiKey>.*:\1:p' "$work/config/config.xml" 2> /dev/null)
  if [ -n "$key" ] && api -f "$base/system/status" > "$work/status.json" 2> /dev/null; then break; fi
  sleep 0.5
done
version=$(jq -r '.version // empty' "$work/status.json" 2> /dev/null)
if [ -z "$version" ]; then record starts fail "Lidarr did not answer within 3 minutes with the plugin installed"; exit 1; fi
record starts pass "Lidarr $version on .NET $runtime"

api "$base/importlist/schema" > "$work/schema.json"
if jq -e 'any(.[]; .implementation == "AppleMusicPlaylistImportList")' "$work/schema.json" > /dev/null; then
  record loads pass "Lidarr offers the Apple Music Playlist import list"
else
  record loads fail "Lidarr started but does not offer the Apple Music Playlist import list"; exit 1
fi

# version: what the Plugins page shows as installed. Lidarr only offers an update when that is lower than the latest release.
expected=$(basename "$zip" | sed -E 's/^.*-v(.+)\.net[0-9]+\.0\.zip$/\1/')
api "$base/system/plugins" > "$work/plugins.json"
installed=$(jq -r '.[] | select(.owner == "dadatuputi") | .installedVersion' "$work/plugins.json")
# Lidarr writes 0.1.0 as 0.1.0.0 and 0.1.0-beta as "0.1.0.0 (beta)".
shown=$(sed -E 's/^([0-9]+\.[0-9]+\.[0-9]+)\.0/\1/; s/ \((.+)\)$/-\1/' <<< "$installed")
if [ "$shown" = "$expected" ]; then
  record version pass "the Plugins page shows $installed"
else
  record version fail "the Plugins page shows version '${installed:-none}' instead of $expected, so Lidarr would offer wrong updates or none"
fi

# The list form requires an existing root folder; this one lives only in the throwaway container.
api -X POST "$base/rootfolder" -o /dev/null \
  -d '{"name":"Music","path":"/music","defaultQualityProfileId":1,"defaultMetadataProfileId":1,"defaultMonitorOption":"none","defaultNewItemMonitorOption":"none"}'
jq --arg url "$TEST_PLAYLIST" '
  .[] | select(.implementation == "AppleMusicPlaylistImportList")
  | .name = "Apple Music smoke test"
  | .enableAutomaticAdd = true
  | .shouldMonitor = "none"
  | .shouldSearch = false
  | .rootFolderPath = "/music"
  | .qualityProfileId = 1
  | .metadataProfileId = 1
  | .fields |= map(if .name == "playlistUrls" then .value = [$url] else . end)
' "$work/schema.json" > "$work/list.json"

# reads: the list's Test button, against the live playlist.
code=$(api -o "$work/test.json" -w '%{http_code}' -X POST "$base/importlist/test" -d @"$work/list.json")
if [ "$code" -ge 200 ] && [ "$code" -lt 300 ]; then
  record reads pass "the list's Test read the live playlist"
else
  record reads fail "the list's Test returned HTTP $code: $(tr '\n' ' ' < "$work/test.json" | head -c 500)"
fi

# syncs: saving the list makes Lidarr fetch it. Stop as soon as Lidarr has accepted the items, before it
# has looked them all up on its metadata server.
code=$(api -o "$work/save.json" -w '%{http_code}' -X POST "$base/importlist?forceSave=true" -d @"$work/list.json")
items=""
if [ "$code" -ge 200 ] && [ "$code" -lt 300 ]; then
  for _ in $(seq 1 240); do
    lidarr_log=$(docker logs "$name" 2>&1)
    items=$(grep -oE 'Processing [1-9][0-9]* list items' <<< "$lidarr_log" | head -1)
    [ -n "$items" ] && break
    grep -qE 'Error during Import List Sync|No list items to process' <<< "$lidarr_log" && break
    sleep 0.5
  done
fi
if [ -n "$items" ]; then
  record syncs pass "$items"
else
  record syncs fail "Lidarr did not get any items from the list (saving it returned HTTP $code)"
fi
