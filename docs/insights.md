# Insights: the dashboard, replaying a rule, and the audit trail

The Insights module watches the flock. It reads nothing from the other modules' tables: it listens to
their integration events (a request submitted, a tree approved or rejected, a version quarantined, a
lost sheep found, a review policy changed) and keeps its own record of them in the `insights` schema.
Because events go through the outbox ([scaling.md](scaling.md#events-survive-a-crash)), a replica that
dies doesn't leave a hole in the record, and recording is idempotent, so an event delivered twice is
recorded once.

## The dashboard

**Insights** in the web app, for everyone with a role (`GET /api/v1/insights/dashboard?days=30`,
1 to 365 days). It shows:

- **Requests**: submitted, approved (and how many by policy), rejected and waiting, and the median
  wait for a decision.
- **By ecosystem**: the same, for npm, PyPI, NuGet, Maven and images.
- **Tiers**: how many requested versions were green, amber and red.
- **What sent trees to review**: the signals found most often (install scripts, a new publisher,
  a look-alike name, advisories).
- **Keeping the flock safe**: quarantines, risks accepted, lost sheep, integrity mismatches, watch
  failures, scans and head counts.
- **Day by day**: requests and decisions over the window.
- **Worth knowing**: a few highlights in sentences, such as which ecosystem waits longest.

The same counts go to OpenTelemetry as metrics (`flock.requests.submitted`, `flock.requests.decided`,
`flock.versions.changed`, `flock.lost_sheep`, `flock.integrity_mismatches`), so Grafana shows them too
([operations.md](operations.md#monitoring)).

## Replaying a rule

Before an admin changes the review policy, they can ask what it would have done.
`POST /api/v1/insights/replay` (admins only), or **Try a rule before you turn it on** on the Insights page:

```json
{ "tiers": ["green", "amber"], "ecosystems": ["npm"], "holdSignals": ["install-scripts"], "days": 90 }
```

reads as "auto-approve npm trees whose versions are all green or amber, unless one has install
scripts". flock replays the rule against every request of the last `days` (up to 365) and answers:

- how many requests the rule would have auto-approved, and how many of those a person approved
  anyway, with the **hours of waiting** it would have saved;
- **what it would have let in**: every tree a team lead rejected that the rule would have
  auto-approved, with who rejected it and why. This is the list to read before changing anything;
- what it would send back to review that today's policy approved on its own;
- a verdict in a sentence.

A tree with anything blocked (malware, a version flock can't verify) is never auto-approved, whatever
the rule says. Replaying changes nothing; changing the policy is still a separate, audited step in
**Settings**.

## The audit trail

**Audit trail** in the web app, for cyber leads, admins and super admins (the `flock.audit`
permission). Every event that changed the flock is recorded as it happened, in words, with who did
it, when, what it was about, its correlation id and the whole event. Nothing in it can be edited.

`GET /api/v1/insights/audit` takes:

| Parameter | Meaning |
| --- | --- |
| `type` | A type, or the start of one: `flock.review.` for every review event |
| `actor` | Part of a name, such as `shepherd` |
| `subject` | A request id or a package URL, exactly |
| `from` | The earliest time, ISO 8601 |
| `before` | The `next` of the previous page, for the page after it |
| `limit` | Entries per page, up to 500 (100 by default) |

`GET /api/v1/insights/audit.csv` takes the same filters and exports up to 10,000 entries as CSV for
a spreadsheet or SIEM. Cells that a spreadsheet would read as a formula are quoted so they can't run.

Who did it is the person's name as their identity provider sent it, `flock policy (green tier)` for
a tree the policy approved, `SCIM provisioning` for changes the identity provider sent, and flock's
own workers (`the hourly watch`, `the gate`, the head count) for what they found.

## Events it records

| Event | Becomes |
| --- | --- |
| `flock.intake.request-submitted.v1`, `flock.intake.request-reassessed.v1` | A request, with its versions, tiers and signals, and each later re-check |
| `flock.review.tree-approved.v1`, `flock.review.tree-rejected.v1` | The request's decision, by whom and why |
| `flock.review.policy-changed.v1` | A change to the review policy |
| `flock.catalogue.versions-changed.v1` | Versions joining, leaving or changing state |
| `flock.advisories.*` | Quarantines, risk assessments, scans and watch failures |
| `flock.gateway.*` | Lost sheep, integrity mismatches and head counts |
| `flock.identity.*` | People signing in for the first time, and teams and people provisioned or removed |
