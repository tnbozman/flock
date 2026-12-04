---
name: advisory-heads-up
description: Gives the teams on an approved version a heads-up about a milder advisory, suggesting an upgrade before it turns severe.
license: Apache-2.0
allowed-tools: get_advisories check_package get_fix_path find_usage get_approved_versions
metadata:
  flock-events: advisory-found
---

# Advisory heads-up

An advisory affects an approved version, but it isn't severe enough to quarantine it. Nothing is blocked. The teams using it get a calm heads-up, so they can move at their own pace before it gets worse.

## Steps

1. Call `get_advisories` with the package URL. Find the advisory the event names: its summary, severity, and EPSS score if there is one.
2. Call `get_fix_path` for the version to move to. If there isn't a fix yet, say so.
3. Call `find_usage` for the projects that use it, and whether they ship it.
4. If the fixed version isn't in the flock, `get_approved_versions` shows the nearest approved one.

## The note

- First line: "<advisory id> (<severity>) affects <package> <version>; it isn't blocked."
- One or two lines on what the advisory is about, in plain words, from its summary. Don't add detail it doesn't give.
- The upgrade: the version and command from `get_fix_path`, or "no fixed release yet".
- Who uses it. Keep the tone proportionate: this is a heads-up, not an alarm.
- If the advisory has been withdrawn or no longer affects the version, answer NO NOTE.
