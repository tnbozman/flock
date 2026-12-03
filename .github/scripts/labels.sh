#!/usr/bin/env bash
# Creates the labels flock's maintenance automation uses (docs/maintenance.md). Existing labels are left alone.
# Needs GH_TOKEN with issues:write, and GITHUB_REPOSITORY.
set -euo pipefail
repo=${GITHUB_REPOSITORY:?}
label() { gh api "repos/$repo/labels" -f name="$1" -f color="$2" -f description="$3" >/dev/null 2>&1 || true; }
label maintenance         0e8a16 "Opened by flock's maintenance automation"
label nightly-failure     d73a4a "A nightly live check failed"
label claude-fix          5319e7 "Claude is asked for a fix PR; a person reviews and merges it"
label security-review     b60205 "A person must look first; no automatic fix"
label upstream-change     fbca04 "An upstream registry changed what it answers"
label drill               c5def5 "A simulated break, rehearsing the maintenance loop"
label security            b60205 "Security fix"
label security-triage     d93f0b "Weekly triage of code scanning, Dependabot and secret scanning alerts"
label security-innovation 1d76db "Weekly scan for new supply-chain threats and defences"
for ecosystem in npm pypi nuget maven oci; do
  label "provider:$ecosystem" bfd4f2 "About the $ecosystem provider"
done
