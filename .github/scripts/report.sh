#!/usr/bin/env bash
# Turns the smoke test results into a table in the job summary and, for new Lidarr versions, a GitHub issue.
#
# Usage: report.sh RESULTS_DIR   (holds result-<version>.json files from smoke-test.sh)
# Env: MATRIX and NEW (from lidarr-versions.sh), PLUGIN (what was tested), RUN_URL, OPEN_ISSUE (true|false),
#      GITHUB_REPOSITORY, GITHUB_REPOSITORY_OWNER, GH_TOKEN
set -euo pipefail

work=$(mktemp -d)

mapfile -t results < <(find "$1" -name 'result-*.json')

# One entry per version. A version without a result (the plugin was not built, the image did not download, the job
# died) is "not tested", which is neither a pass nor a failure of the plugin.
jq -n --argjson matrix "$MATRIX" --argjson new "$NEW" '
  [inputs | {key: (input_filename | capture("result-(?<v>[0-9.]+)\\.json$").v), value: .}] | from_entries as $results
  | $matrix | map(. as $m | $results[$m.version] as $r | $m + {
      new: any($new[]; .version == $m.version),
      runtime: ($r.runtime // "?"),
      checks: ($r.checks // {}),
      log: ($r.log // "The test did not run or did not finish; see the run."),
      tested: ($r != null),
      ok: ($r != null and all($r.checks[]; . == "pass"))
    })
  # A failure says something about a new version only if the oldest supported one passes. Otherwise Apple Music or the
  # test itself may be broken, so test again the next day.
  | .[0].ok as $sane | map(.settled = (.ok or (.tested and $sane)))' "${results[@]}" /dev/null > "$work/report.json"

jq -r --arg plugin "$PLUGIN" --arg run "$RUN_URL" --argjson new "$NEW" '
  def mark: {pass: "✅", fail: "❌", skipped: "➖"}[. // ""] // "❔";
  reverse as $rows
  | (if ($new | length) > 0 then "New Lidarr versions: " + ($new | map("**\(.version)** (\(.channel))") | join(", ")) + ".\n" else "No new Lidarr versions.\n" end),
    "Tested: \($plugin). [Full run](\($run))\n",
    "| Lidarr | Channel | .NET | Installable | Starts | Loads | Version | Reads playlist | Syncs | Result |",
    "| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |",
    ($rows[] | "| \(.version)\(if .new then " 🆕" else "" end) | \(.channels | join(", ")) | \(.runtime) | \(.checks.installable | mark) | \(.checks.starts | mark) | \(.checks.loads | mark) | \(.checks.version | mark) | \(.checks.reads | mark) | \(.checks.syncs | mark) | \(if .ok then "works" elif .tested then "**fails**" else "not tested" end) |"),
    "",
    (if .[0].ok or (.[0].tested | not) then empty else "> The oldest supported version (\(.[0].version)) fails too, so the cause may be Apple Music or the test itself rather than a Lidarr update.\n" end),
    (if any(.[]; .checks.installable == "fail") then "**Installable** fails when the plugin release has no zip for the .NET version that Lidarr runs on. Lidarr'"'"'s Plugins page then does not offer the plugin, even if the other checks pass.\n" else empty end),
    (if any(.[]; .new and (.settled | not)) then "New versions without a clear result are tried again on the next daily run, which updates this issue.\n" else empty end),
    ($rows[] | select(.ok | not) | "<details><summary>Lidarr \(.version) log</summary>\n\n```\n\(.log | gsub("```"; "") | .[-6000:])\n```\n\n</details>\n")
' "$work/report.json" > "$work/body.md"

cat "$work/body.md" >> "${GITHUB_STEP_SUMMARY:-/dev/stdout}"

if [ "$OPEN_ISSUE" != true ] || [ "$NEW" = "[]" ]; then exit 0; fi

# Markers. lidarr-versions.sh skips a version that has a "lidarr-update" marker, so each is alerted once. A version
# without a clear result gets another marker, which only this script looks for, so it is tested again and updates the same issue.
jq -r --argjson new "$NEW" '
  (map({(.version): .settled}) | add) as $settled | $new[]
  | "<!-- lidarr-update\(if $settled[.version] then "" else "-untested" end) \(.channel) \(.version) -->"
' "$work/report.json" > "$work/markers"

title=$(jq -r --argjson new "$NEW" '
  $new[-1] as $n
  | [.[] | select(.new and .settled and (.ok | not)) | .version] as $bad
  | [.[] | select(.new and (.settled | not)) | .version] as $unsettled
  | "Lidarr \($n.version) (\($n.channel)) is out: "
    + (if $unsettled | index($n.version) then "no clear test result yet"
       elif $bad | index($n.version) then "plugin fails"
       else "plugin works" end)
    + (($bad - [$n.version]) | if length > 0 then ", but fails on " + join(", ") else "" end)
    + (($unsettled - [$n.version]) | if length > 0 then ", no clear result on " + join(", ") else "" end)
' "$work/report.json")

gh api "repos/$GITHUB_REPOSITORY/labels/lidarr-update" > /dev/null 2>&1 ||
  gh api "repos/$GITHUB_REPOSITORY/labels" -f name=lidarr-update -f color=1d76db -f description="A new Lidarr version was released" > /dev/null

# The issue that already reports one of these versions, from an earlier attempt of this run or from a day when a version
# could not be tested. Update that one rather than add another.
gh api --paginate "repos/$GITHUB_REPOSITORY/issues?labels=lidarr-update&state=all&per_page=100" |
  jq -c --argjson new "$NEW" '
    .[] | select((.body // "") as $b | any($new[]; "\(.channel) \(.version) -->" as $v
      | $b | contains("<!-- lidarr-update " + $v) or contains("<!-- lidarr-update-untested " + $v)))
    | {number, title, body}' | head -1 > "$work/issue.json"

if [ -s "$work/issue.json" ]; then
  issue=$(jq .number "$work/issue.json")
  # Keep the markers of versions this run did not look at, or they would be alerted again.
  jq -r .body "$work/issue.json" | { grep -oE '<!-- lidarr-update [a-z]+ [0-9.]+ -->' || true; } >> "$work/markers"
  sort -u "$work/markers" >> "$work/body.md"
  gh api -X PATCH "repos/$GITHUB_REPOSITORY/issues/$issue" -f title="$title" -F body=@"$work/body.md" --jq .html_url
  # GitHub does not notify anyone of an edit, so say it in a comment when the outcome changed.
  if [ "$title" != "$(jq -r .title "$work/issue.json")" ]; then
    gh api "repos/$GITHUB_REPOSITORY/issues/$issue/comments" -f body="$title. The table above is updated. [Full run]($RUN_URL)" --jq .html_url
  fi
else
  cat "$work/markers" >> "$work/body.md"
  # Assigning the owner is what makes GitHub notify them.
  gh api "repos/$GITHUB_REPOSITORY/issues" -f title="$title" -F body=@"$work/body.md" \
    -f 'labels[]=lidarr-update' -f "assignees[]=$GITHUB_REPOSITORY_OWNER" --jq .html_url
fi
