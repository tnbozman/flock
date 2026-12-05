---
name: quarantine-explainer
description: Explains a quarantined or lost (deleted upstream) package version to the teams that use it, with how exposed they are and the way out.
license: Apache-2.0
allowed-tools: check_package get_advisories find_usage get_fix_path get_approved_versions
metadata:
  flock-events: quarantined lost
---

# Quarantine explainer

A version that was approved can no longer be installed through flock: it was quarantined (a severe advisory) or is a lost sheep (deleted or yanked upstream). The teams using it need to know what happened, how much it matters to them, and what to do.

## Steps

1. Call `check_package` with the package URL to see where it stands now and why.
2. For a quarantine, call `get_advisories` for the advisory ids, severity, and whether it is known to be exploited (CISA KEV) or likely to be (EPSS).
3. Call `find_usage` to see which projects and teams use it, directly or through another package, and whether they ship it or only use it in development.
4. Call `get_fix_path` for the version to move to and the command that makes the change. If the fix isn't in the flock yet, `get_approved_versions` shows what is.

## The note

- First line: what happened, in one sentence. For example: "lodash 4.17.20 is quarantined: GHSA-35jh-r3h4-6jhm (high, known exploited)."
- Who is exposed: the projects and teams, shipping before development-only.
- The way out: the version to move to, whether it is already in the flock or must be requested, and the command, exactly as `get_fix_path` gave it.
- For a lost sheep, say that the version is gone upstream, so it can't come back, and builds that use it will fail until they move.
- Don't play down the advisory, and don't suggest accepting the risk: that is a cyber lead's call.
