#!/usr/bin/env bash
# Applies the issue plan that `Flock.Maintenance issues` wrote (docs/maintenance.md):
#   - an issue whose key is already open gets a comment, not a twin;
#   - a new issue is opened, labelled, and assigned to the repository's owner;
#   - an open issue whose key this run proved fixed is closed (drill issues close with their PR, not here).
# Writes `fix=<JSON array>` to $GITHUB_OUTPUT: the new issues labelled claude-fix, for the fix job.
# Needs GH_TOKEN with issues:write, and GITHUB_REPOSITORY.
set -euo pipefail

plan=${1:?usage: sync-issues.sh <plan.json>}
repo=${GITHUB_REPOSITORY:?}
run_url="${GITHUB_SERVER_URL:-https://github.com}/$repo/actions/runs/${GITHUB_RUN_ID:-0}"
owner=${repo%%/*}

"$(dirname "$0")/labels.sh"

key_of='(.body // "") | capture("<!-- flock-maintenance:(?<k>[^ ]+) -->").k // ""'
open_issues=$(gh api "repos/$repo/issues?state=open&labels=maintenance&per_page=100" \
  --jq "[.[] | select(.pull_request == null) | {number, key: ($key_of), drill: ([.labels[].name] | index(\"drill\") != null)}]")

fix='[]'
count=$(jq '.open | length' "$plan")
for i in $(seq 0 $((count - 1))); do
  draft=$(jq -c ".open[$i]" "$plan")
  key=$(jq -r .key <<<"$draft")
  is_drill=$(jq '.labels | index("drill") != null' <<<"$draft")
  existing=$(jq -r --arg k "$key" --argjson d "$is_drill" 'first(.[] | select(.key == $k and .drill == $d) | .number) // empty' <<<"$open_issues")
  if [[ -n $existing ]]; then
    gh api "repos/$repo/issues/$existing/comments" -f body="Still failing in [this run]($run_url)." >/dev/null
    echo "updated #$existing ($key)"
    continue
  fi

  body=$(jq -n --argjson d "$draft" --arg owner "$owner" \
    '{title: $d.title, body: $d.body, labels: ($d.labels + ["maintenance"]), assignees: [$owner]}')
  number=$(gh api "repos/$repo/issues" --input - --jq .number <<<"$body")
  echo "opened #$number ($key)"
  if jq -e '.labels | index("claude-fix")' <<<"$draft" >/dev/null; then
    fix=$(jq -c --argjson n "$number" '. + [$n]' <<<"$fix")
  fi
done

for key in $(jq -r '.resolved[]' "$plan"); do
  for number in $(jq -r --arg k "$key" '.[] | select(.drill | not) | select(.key == $k or (($k | endswith("/")) and (.key | startswith($k)))) | .number' <<<"$open_issues"); do
    gh api "repos/$repo/issues/$number/comments" -f body="Passed in [this run]($run_url). Closing." >/dev/null
    gh api -X PATCH "repos/$repo/issues/$number" -f state=closed -f state_reason=completed >/dev/null
    echo "closed #$number ($key)"
  done
done

echo "fix=$fix" >> "${GITHUB_OUTPUT:-/dev/stdout}"
