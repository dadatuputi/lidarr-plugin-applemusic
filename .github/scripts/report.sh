#!/usr/bin/env bash
# Turns the smoke test results into a table in the job summary and, for new Lidarr versions, a GitHub issue.
#
# Usage: report.sh RESULTS_DIR   (holds result-<version>.json files from smoke-test.sh)
# Env: MATRIX and NEW (from lidarr-versions.sh), PLUGIN (what was tested), RUN_URL, OPEN_ISSUE (true|false),
#      GITHUB_REPOSITORY, GITHUB_REPOSITORY_OWNER, GH_TOKEN
set -euo pipefail

work=$(mktemp -d)

mapfile -t results < <(find "$1" -name 'result-*.json')

# One entry per tested version; a job that died without a result shows as "did not finish".
jq -n --argjson matrix "$MATRIX" --argjson new "$NEW" '
  [inputs | {key: (input_filename | capture("result-(?<v>[0-9.]+)\\.json$").v), value: .}] | from_entries as $results
  | $matrix | map(. as $m | $results[$m.version] as $r | $m + {
      new: any($new[]; .version == $m.version),
      runtime: ($r.runtime // "?"),
      checks: ($r.checks // {}),
      log: ($r.log // "The test job did not finish; see the run."),
      ok: ($r != null and all($r.checks[]; . == "pass"))
    })' "${results[@]}" /dev/null > "$work/report.json"

jq -r --arg plugin "$PLUGIN" --arg run "$RUN_URL" --argjson new "$NEW" '
  def mark: {pass: "✅", fail: "❌", skipped: "➖"}[. // ""] // "❔";
  reverse as $rows
  | (if ($new | length) > 0 then "New Lidarr versions: " + ($new | map("**\(.version)** (\(.channel))") | join(", ")) + ".\n" else "No new Lidarr versions.\n" end),
    "Tested: \($plugin). [Full run](\($run))\n",
    "| Lidarr | Channel | .NET | Installable | Starts | Loads | Reads playlist | Syncs | Result |",
    "| --- | --- | --- | --- | --- | --- | --- | --- | --- |",
    ($rows[] | "| \(.version)\(if .new then " 🆕" else "" end) | \(.channels | join(", ")) | \(.runtime) | \(.checks.installable | mark) | \(.checks.starts | mark) | \(.checks.loads | mark) | \(.checks.reads | mark) | \(.checks.syncs | mark) | \(if .ok then "works" else "**fails**" end) |"),
    "",
    (if .[0].ok then empty else "> The oldest supported version (\(.[0].version)) fails too, so the cause may be Apple Music or the test itself rather than a Lidarr update.\n" end),
    (if any(.[]; .checks.installable == "fail") then "**Installable** fails when the plugin release has no zip for the .NET version that Lidarr runs on. Lidarr'"'"'s Plugins page then does not offer the plugin, even if the other checks pass.\n" else empty end),
    ($rows[] | select(.ok | not) | "<details><summary>Lidarr \(.version) log</summary>\n\n```\n\(.log | gsub("```"; "") | .[-6000:])\n```\n\n</details>\n")
' "$work/report.json" > "$work/body.md"

cat "$work/body.md" >> "${GITHUB_STEP_SUMMARY:-/dev/stdout}"

if [ "$OPEN_ISSUE" != true ] || [ "$NEW" = "[]" ]; then exit 0; fi

# Markers that lidarr-versions.sh looks for, so each version is alerted once.
jq -rn --argjson new "$NEW" '$new[] | "<!-- lidarr-update \(.channel) \(.version) -->"' > "$work/markers"
cat "$work/markers" >> "$work/body.md"

title=$(jq -r --argjson new "$NEW" '
  . as $rows | $new[-1] as $n | ($new | map(.version) | unique) as $vs
  | [$rows[] | select(.version as $v | $vs | index($v)) | select(.ok | not) | .version] as $bad
  | "Lidarr \($n.version) (\($n.channel)) is out: " + (if ($bad | length) == 0 then "plugin works" elif ($bad | index($n.version)) then "plugin fails" else "plugin works, but fails on \($bad | join(", "))" end)
' "$work/report.json")

gh api "repos/$GITHUB_REPOSITORY/labels/lidarr-update" > /dev/null 2>&1 ||
  gh api "repos/$GITHUB_REPOSITORY/labels" -f name=lidarr-update -f color=1d76db -f description="A new Lidarr version was released" > /dev/null

# Re-running the workflow's failed jobs reports the same versions again: update that issue, do not add one.
issue=$(gh api --paginate "repos/$GITHUB_REPOSITORY/issues?labels=lidarr-update&state=all&per_page=100" \
  --jq ".[] | select((.body // \"\") | contains(\"$(tail -1 "$work/markers")\")) | .number" | head -1)
if [ -n "$issue" ]; then
  gh api -X PATCH "repos/$GITHUB_REPOSITORY/issues/$issue" -f title="$title" -F body=@"$work/body.md" --jq .html_url
else
  # Assigning the owner is what makes GitHub notify them.
  gh api "repos/$GITHUB_REPOSITORY/issues" -f title="$title" -F body=@"$work/body.md" \
    -f 'labels[]=lidarr-update' -f "assignees[]=$GITHUB_REPOSITORY_OWNER" --jq .html_url
fi
