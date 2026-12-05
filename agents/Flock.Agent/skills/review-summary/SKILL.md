---
name: review-summary
description: Summarises a request waiting for review, so the team lead (or the cyber lead, for a red tree) sees at a glance what is new, why it waits and what to check.
license: Apache-2.0
allowed-tools: get_request get_advisories get_notes check_package get_approved_versions find_usage compare_versions
metadata:
  flock-events: request-waiting
---

# Review summary

A request for packages is waiting for a person. Write the note a busy team lead reads first, before they open the tree.

## Steps

1. Call `get_request` with the request id. Note the project, the justification, the tier (green, amber or red), and which versions are new to the flock.
2. For the versions that hold the request back (amber or red signals, or any advisory), call `get_advisories` with their package URL.
3. If a package is new to the flock, `get_approved_versions` tells you whether other versions of it are already approved. A jump from an approved version is less of a leap than a brand-new package.
4. For a version that holds the request back and has an approved version, call `compare_versions` with it and the approved version as `fromVersion`: a new install script, network host, process, encoded payload or native binary since the approved version is worth a line of its own.
5. Call `get_notes` with the request id. If people or agents already said something, don't repeat it.

## The note

- First line: what the request is, in one sentence. For example: "billing-web asks for 3 new packages; 1 is red (a high-severity advisory) and needs a cyber lead's assessment first."
- Then up to five short lines, most important first: each version that needs a look, and why, in the vet check's own words (signal codes such as `new-publisher` or `install-scripts`, advisory ids, and the comparison's finding codes such as `install-script-added` or `network-endpoint`).
- Then one line on what to check, such as "Check whether the install script only builds native code."
- Don't recommend approving or rejecting. Say what the evidence shows and what is unknown; the person decides.
- If the request is green and nothing stands out, answer NO NOTE.
