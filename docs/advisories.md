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

flock keeps the KEV catalog in memory for `Advisories:KnownExploitedRefresh` (1 hour, so the hourly watch sees new listings) and, if CISA
can't be reached, uses its last copy for up to `Advisories:KnownExploitedMaxAge` (48 hours). Past
that, checks fail. OSV and EPSS are asked on every check; nothing about packages is cached.
`Advisories:Timeout` (30 seconds) bounds each call. Point the URLs at mirrors in an air-gapped site.
OSV names Maven artifacts `group:artifact` where flock writes `group/artifact` (their package URL's
form); flock asks OSV in its form.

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
with a severe advisory nobody has accepted. It raises `flock.advisories.flock-scanned.v1`.

## The watch

Nobody has to remember to scan. The watch runs the same scan every `Advisories:WatchInterval`
(1 hour), so a new malware report, KEV listing or critical advisory quarantines a version within
the hour and notifies the developers who asked for it and the cyber leads
([notifications.md](notifications.md)). Its first round runs one interval after flock starts.
Decisions it makes are recorded as by "flock watch (hourly)".

If a feed can't be read, the round decides nothing (it fails closed, like every check), the
Advisories page says the watch is failing and since when, and cyber leads are notified once,
with `flock.advisories.watch-failed.v1`. `Advisories:Watch=false` turns it off.

## The head count

Every night at `Gateway:HeadCount:At` (02:00 UTC) the Gateway looks for every approved version
upstream, through the same provider code that serves installs. A version upstream has deleted
or yanked (every file of a PyPI release yanked) is a **lost sheep**: flock keeps no copies, so it
moves to `MissingUpstream`, installs of it are refused, and the developers who asked for it and
the team leads are notified. A version whose upstream bytes no longer match its approval is
reported as changed (`flock.gateway.integrity-mismatch.v1`).

Safety valve: if more than 3 versions and more than `Gateway:HeadCount:MaxLostShare` (25%) of
the flock seem lost at once, upstream is more likely broken or misconfigured than the packages
deleted, so the count marks nothing and says why. A package whose upstream can't be reached is
listed as unreachable and left alone. Each count raises `flock.gateway.flock-counted.v1`.

Cyber leads and admins can count now with "Count the flock now" on the Advisories page
(`flock.count`). `Gateway:HeadCount:Enabled=false` turns the nightly count off.

## Fix paths

Every quarantined version has a way out, and flock works it out for you (**How to get it out** on the
Packages screen, **Fix path** in the sick pen, or `GET /api/v1/advisories/fix-path?purl=`):

| Kind | When | What flock says |
| --- | --- | --- |
| Upgrade | A release fixes every open advisory | The lowest such release, preferring one already in the flock; whether it is in the flock, waiting for review, not asked for yet, or blocked itself; and the command (`npm install x@1.2.3`, or an npm override when it comes through another package; `pip install "x==1.2.3"`; `dotnet add package X --version 1.2.3`) |
| Rebuild | An image's packages have fixed versions | Rebuild on a patched base image or upgrade the named packages (`apk upgrade --no-cache ...`, `apt-get install -y --only-upgrade ...`), then ask for the new digest |
| Remove | Malware | Remove it everywhere and rotate any secrets it could have read: no version is safe |
| No fix yet | Nothing fixes an advisory | A cyber lead can assess the risk, or the package can be replaced |

The fix path also says how exposed the projects using the version are, from the requests that
brought it in: **shipped directly** (a direct, non-development dependency, or an image a project runs),
**shipped through another package** (transitive), **development only**, or unknown. This is a
dependency-graph reachability level; flock doesn't analyse whether your code calls the vulnerable
function.

## API

| Call | Who | What |
| --- | --- | --- |
| `GET /api/v1/advisories?purl=` | everyone | Advisories affecting one version, with KEV, EPSS and acceptances |
| `POST /api/v1/advisories/scan` | cyber leads | Scan the flock and quarantine severe versions |
| `GET /api/v1/advisories/fix-path?purl=` | everyone | How a version gets out of the sick pen: the fix, where it stands, the command, and how exposed its projects are |
| `GET /api/v1/advisories/watch` | everyone | When the watch last looked, what it found, and whether a feed is failing (the same on every replica) |
| `GET /api/v1/head-count` | everyone | The last head count since flock started (204 if none) |
| `POST /api/v1/head-count` | cyber leads, admins | Count the flock now |
| `GET /api/v1/assessments?purl=` | everyone | Risk assessments, newest first |
| `POST /api/v1/assessments` | cyber leads | Record one: `{ purl, advisoryIds, rationale, days }` |

## Not yet

The vet check compares a version with the one before it by publisher, major version, install
scripts and provenance. A diff of the package contents between versions isn't there yet.
