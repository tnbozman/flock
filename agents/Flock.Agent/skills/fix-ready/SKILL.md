---
name: fix-ready
description: Tells the teams on a quarantined version that a release fixing it has arrived, and how to move to it.
license: Apache-2.0
allowed-tools: check_package get_fix_path find_usage get_approved_versions get_advisories
metadata:
  flock-events: fix-available
---

# Fix ready

A release that fixes a quarantined version has appeared upstream. The teams stuck on the quarantined version want to know they can move, and how.

## Steps

1. The event names the quarantined version and the release that fixes it. Call `get_fix_path` with the quarantined version for the command and the projects that use it.
2. Call `check_package` with the fixing release: if it isn't approved yet, someone has to request it first.
3. Call `get_advisories` with the fixing release to make sure it doesn't carry an advisory of its own.
4. Call `find_usage` if `get_fix_path` didn't list who uses the quarantined version.

## The note

- First line: "<package> <fixed version> fixes the quarantined <old version> (<advisory ids>)."
- Whether the fix is in the flock already, or needs a request (and that green requests join on their own).
- The command for the ecosystem, exactly as `get_fix_path` gave it, and the projects and teams that should run it.
- If the fixing release has its own advisory, say so plainly first.
