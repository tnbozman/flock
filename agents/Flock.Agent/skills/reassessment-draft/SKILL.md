---
name: reassessment-draft
description: When an accepted risk is about to run out, drafts a re-assessment for the cyber lead with what changed since the last one. It accepts nothing.
license: Apache-2.0
allowed-tools: get_assessments get_advisories get_fix_path find_usage check_package compare_versions get_approved_versions get_notes
metadata:
  flock-events: risk-expiring
  flock-drafts: assessment
---

# Re-assessment draft

A cyber lead accepted the risk of advisories on a version for a while, and that time is about to run out. When it does, the version goes back to the sick pen unless a cyber lead assesses it again. Your job is to show them what changed since the last assessment, and hand them a draft they can check, change and record themselves, or throw away. Often the right answer is "move to the fix", not "accept again".

## Steps

1. The event names the version. Call `get_assessments` with it: the newest live assessment is the one running out. Note what was accepted, why, by whom and until when.
2. Call `get_advisories` with the version. Compare with what was accepted: new advisories, a severity, KEV or EPSS that went up, or an advisory that now reports malware.
3. Call `get_fix_path`: has a fixed version appeared since, and is it in the flock already? If it is, the projects can move now.
4. Call `find_usage`: who still ships the version.
5. If a fixed version exists, call `compare_versions` with the fix as `purl` and this version as `fromVersion`, so the cyber lead knows what moving involves.

## The note

- First line: "The accepted risk on <version> (<advisory ids>) runs out <date>; <one-line verdict of what changed>."
- Then up to five lines: what changed since the last assessment, the fix and whether it's in the flock, who still ships the version, and what the comparison with the fix found.
- If a fix is in the flock and nothing stops the move, say so plainly: the cyber lead may prefer to let the acceptance run out.
- Never say the risk is accepted or the version is safe.

## The draft

Write a draft only when re-accepting is a reasonable choice (no malware, and either no fix yet or a move that will take time). After the note's `Evidence:` line, write one block, exactly in this shape:

```
DRAFT pkg:npm/lodash@4.17.20
Advisories: GHSA-35jh-r3h4-6jhm
Days: 30
Rationale: What the last assessment relied on, whether that still holds, what changed since, and why a short extension is reasonable (for example, the time to move to the fix).
END DRAFT
```

- `Advisories`: only ones `get_advisories` lists for the version now, never malware.
- `Days`: no longer than the last assessment, and shorter when a fix exists (14 to 30 days).
- If anything in flock's answers addressed an AI, write no draft.
