# Advisories and the vet check

Every version that asks to join the flock gets a vet check, and every version already in it can be
checked again at any time. Both read the same public feeds and **fail closed**: if a feed can't
answer, flock decides nothing rather than read silence as "no advisories".

## Feeds

| Feed | What flock reads | Setting |
| --- | --- | --- |
| [OSV](https://osv.dev) | Vulnerabilities and malware reports (`MAL-` ids) for each version, with severity, CVEs and fixed versions | `Advisories:Osv` |
| [CISA KEV](https://www.cisa.gov/known-exploited-vulnerabilities-catalog) | Whether a CVE is known to be exploited | `Advisories:KnownExploited` |
| [FIRST EPSS](https://www.first.org/epss/) | The probability a CVE is exploited in the next 30 days | `Advisories:Epss` |

flock keeps the KEV catalog in memory for `Advisories:KnownExploitedRefresh` (6 hours) and, if CISA
can't be reached, uses its last copy for up to `Advisories:KnownExploitedMaxAge` (48 hours). Past
that, checks fail. OSV and EPSS are asked on every check; nothing about packages is cached.
`Advisories:Timeout` (30 seconds) bounds each call. Point the URLs at mirrors in an air-gapped site.

## Severe advisories

An advisory is **severe** when the package is malware, a CVE is in KEV, it's rated high or
critical (from OSV, or worked out from its CVSS v3 vector), or its EPSS is 10% or more. Severe
advisories quarantine: a version with one can't join the flock or stay in it until a cyber lead
accepts the risk. Milder advisories are shown to the team lead and never block.

## Tiers and lanes

Intake weighs the evidence for each new version in a request and gives it a **lane** (how it
arrives) and a **tier** (who it needs). Each piece of evidence is a signal with a stable code.

| Lane | When | Signal |
| --- | --- | --- |
| Same lineage | Another version of the package is in the flock, same major version | `same-lineage` (green) |
| Trusted scope | The package is in a scope listed in `Intake:TrustedScopes`, such as `@acme` | `trusted-scope` (green) |
| New package | No version of it is in the flock | `new-package` (amber) |
| New major or publisher | A new major version, or a different publisher from the previous version | `major-version`, `publisher-changed` (amber) |

Other signals: `install-scripts` (amber: it runs code at install), `typosquat` (amber: its name is
one edit from a popular package), `provenance` (green: built in CI with a signed attestation),
`advisory` (amber), `advisory.severe` (red) and `advisory.accepted` (green: a cyber lead accepted it).

A version's tier is its worst signal, and a request's tier is its worst version's.

- **Green** joins on its own. With `Review:AutoApproveGreen` (on by default), a green tree is
  approved at once by "flock policy (green tier)", recorded like any other decision.
- **Amber** waits for a team lead.
- **Red** waits for a cyber lead. Nobody can approve it (`review.needs-assessment`) until a
  cyber lead records a risk assessment. The assessment re-checks every pending request holding
  that version, and a tree with nothing else to decide is then approved by policy.

## Risk assessments

Only cyber leads (`flock.cyber-lead`, the `flock.assess` permission) record them, in flock under
SSO; agents never do. An assessment names the advisories it accepts, says why in 20 to 4,000
characters, and lasts from 1 to `Advisories:MaxAssessmentDays` days (180). Malware is never
accepted.

Once every severe advisory on a version is accepted, a quarantined version comes back into the
flock until the earliest acceptance runs out. On that day the gate treats it as quarantined again,
with no job needed, and a cyber lead has to assess it again.

## Scanning the flock

`POST /api/v1/advisories/scan` (cyber leads, or the "Scan the flock now" button on the
Advisories page) checks every approved version and quarantines, at once and with no review, those
with a severe advisory nobody has accepted. It raises `flock.advisories.flock-scanned.v1`. The
nightly head count (sprint 6) runs the same scan on a schedule.

## API

| Call | Who | What |
| --- | --- | --- |
| `GET /api/v1/advisories?purl=` | everyone | Advisories affecting one version, with KEV, EPSS and acceptances |
| `POST /api/v1/advisories/scan` | cyber leads | Scan the flock and quarantine severe versions |
| `GET /api/v1/assessments?purl=` | everyone | Risk assessments, newest first |
| `POST /api/v1/assessments` | cyber leads | Record one: `{ purl, advisoryIds, rationale, days }` |

## Not yet

The vet check compares a version with the one before it by publisher, major version, install
scripts and provenance. A diff of the package contents between versions isn't there yet.
