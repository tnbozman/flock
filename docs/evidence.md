# Evidence and groups: proving the supply chain is governed

Auditors and GRC platforms (CISO Assistant, Eramba, Vanta, a spreadsheet) want to know that the controls
around third-party code actually ran, every day, without reading flock's database. The Assurance module
gives them that, and stays GRC-agnostic: no plugin for any one platform, just a documented, versioned read
API with its own schema. A collector (such as evidence-hound) maps it to its platform.

It moves **results, not records**. Each UTC day flock evaluates twelve checks, seals the day's results as a
signed statement of about 10 KB, and links it to the day before. Who approved what, and why, stays in flock
(Requests, the audit trail); the evidence says *that* every control held, with counts, never names.

## Groups: applications and portfolios

GRC platforms track assets: applications, and the business units or portfolios that own them. Groups give
flock the same shape, so evidence, Insights and Requests can report per application.

- An **application** gathers the projects (as named on requests) and repositories that ship as one
  product. A shared project can be in several applications.
- A **portfolio** gathers applications and other portfolios (nest them as deep as your organisation is).
- Each group has a **key**, set once: use the id your GRC platform knows the asset by, such as CISO
  Assistant's `ref_id` (`APP-0042`). Letters, digits, `.`, `_` and `-`, up to 64 characters.
- It has an **owning team**, a **criticality** (low, medium, high, critical), an **internet-facing** flag
  and the **environments** it deploys to. These describe the asset for risk; flock doesn't change its
  gate decisions by them (yet).

Everyone with a role sees groups (**Groups** in the web app). Admins create, delete and change anything;
a team lead of the owning team changes their application's name, members, criticality, flag and
environments, but not its kind, portfolio or owner. A group that still contains others can't be deleted.
Every change is in the audit trail (`flock.assurance.group-changed.v1`, with what changed in words).

Requests and request pages show the applications a project ships in. **Insights** has a **For** picker
(`GET /api/v1/insights/dashboard?days=30&group=APP-0042`) that counts only that group's projects; for a
portfolio, every application inside it.

| Call | Who | What |
| --- | --- | --- |
| `GET /api/v1/groups` | everyone with a role | Every group, with `allProjects` (a portfolio's projects, through its applications) and `canManage` |
| `GET /api/v1/groups/{key}` | everyone with a role | One group |
| `POST /api/v1/groups` | admins | `{ key, name, kind, parent, ownerTeamId, criticality, internetFacing, environments, projects, repositories }` |
| `PUT /api/v1/groups/{key}` | admins; leads of the owning team | The same, without `key` |
| `DELETE /api/v1/groups/{key}` | admins | Only when nothing sits inside it |

## The risk profile

The checks need a baseline: what the organisation decided its review policy should be. That's the **risk
profile**: the review policy in force (green auto-approval, self-approval) plus Assurance's thresholds
(`Assurance:ReviewSla:MedianHours` 24, `P95Hours` 72, `MaxAcceptanceDays` 180, `DriftGraceHours` 24) and the
patch windows (`Assurance:Patching:CriticalHours` 48, `InternetFacingDays` 14, `OtherDays` 30; see
[Products](#products-releases-patch-windows-and-vex)), as canonical JSON, hashed with SHA-256.

Upgrading from a flock without patch windows (before sprint 13) changes the document, so a cyber lead approves
the risk profile again; until then the day counts it as drift, like any other change.

A cyber lead approves the policy in force as the risk profile (**Evidence**, or
`POST /api/v1/evidence/risk-profile`); no one else can, so an admin who changes the policy can't also bless
the change. Until a cyber lead approves the new policy, the day counts it as drift; a change approved
within `DriftGraceHours` is fine.

## The checks

Every check has a stable id, an outcome (`pass`, `fail`, or `manual` for what flock can't see), a
one-line observation and the counts behind it. A new check gets a new id; an id never changes meaning.

| Id | Passes when |
| --- | --- |
| `supplychain.gate.decision_for_every_download` | Every version that joined the flock did so through a recorded decision (a request approved by a person or by policy, or a cyber lead's risk acceptance). The gate serves nothing else |
| `supplychain.gate.hash_verified` | Every download matched the hash recorded at approval. A mismatch is refused and fails the day |
| `supplychain.policy.matches_profile` | The review policy matched the approved risk profile, apart from changes awaiting approval within the grace period |
| `supplychain.policy.changes_approved` | Each review policy change was approved as the risk profile by a cyber lead other than the person who made it |
| `supplychain.review.separation_of_duties` | No tree was approved by the person who asked for it |
| `supplychain.review.within_sla` | The median and 95th percentile wait from request to decision were within the risk profile's |
| `supplychain.advisories.watch_current` | The flock was scanned for advisories at least once, and no feed failed |
| `supplychain.advisories.severe_quarantined` | Every approved version found with a severe advisory was quarantined by the scan that found it |
| `supplychain.risk.acceptances_current` | No risk acceptance was longer than `MaxAcceptanceDays` |
| `supplychain.upstream.lost_sheep_removed` | Every version that went missing upstream left the flock |
| `supplychain.access.leavers_removed` | Nobody acted in flock after being deprovisioned |
| `supplychain.egress.bypass_blocked` | Always `manual`: flock can't see installs that go around it. Attest it from your egress controls ([egress-lockdown.md](egress-lockdown.md)) |

The checks are evaluated from facts the Assurance module records as other modules' events arrive (the
outbox delivers each one at least once, and recording is idempotent). Evaluation is pure, so a sealed day
can be re-derived from its facts and compared.

## Sealed days

The sealer (one replica at a time, by lease) seals each finished UTC day, oldest first, a few minutes after
midnight. A sealed day is an [in-toto Statement v1](https://github.com/in-toto/attestation/blob/main/spec/v1/statement.md):

- `subject`: one entry, `flock/<instance>/governance-day/<date>`, with the SHA-256 of the predicate.
- `predicateType`: `https://github.com/tnbozman/flock/blob/main/docs/evidence.md#governance-day-v1`.
- `predicate`: the day's checks in the `flock.evidence.checks/v1` schema
  (`GET /api/v1/evidence/schemas/checks-v1.json`): instance, date, scope, the policy and risk profile hashes
  in force, the summary, the checks, the day's counts, and `previous` (the date and SHA-256 of the day
  before), which chains the days so a missing or altered day shows.

It is signed in a [DSSE envelope](https://github.com/secure-systems-lab/dsse/blob/master/envelope.md)
(`payloadType` `application/vnd.in-toto+json`) with ECDSA P-256 over SHA-256, DER signatures. The `keyid`
is the first 16 hex characters of the SHA-256 of the public key (SubjectPublicKeyInfo).

### governance-day-v1

The predicate type above names this section. Its fields are the checks schema; a breaking change gets a
new predicate type and schema, and the old ones stay served.

### Fetching only what changed

`GET /api/v1/evidence/days` lists sealed days with their hashes, pass and fail counts, and `changed`: true
when any check's outcome differs from the day before. A collector fetches the signed file
(`GET /api/v1/evidence/days/{date}`) when a day changed, plus one each month for continuity, and reads the
rest from the list. Turn on the opt-in `evidence-sealed` webhook kind to be told when a day is sealed
([notifications.md](notifications.md#webhooks)); cyber leads are told in flock (`evidence-failed`) when a
sealed day has a failed check.

### Verifying a day

Fetch the public key (`GET /api/v1/evidence/keys`, no sign-in needed) and check the signature over DSSE's
pre-authentication encoding:

```sh
curl -s https://flock.example.com/api/v1/evidence/keys | jq -r '.[0].publicKeyPem' > flock-evidence.pub
jq -r .payload flock-evidence-2026-12-01.dsse.json | base64 -d > payload.json
jq -r '.signatures[0].sig' flock-evidence-2026-12-01.dsse.json | base64 -d > payload.sig
printf 'DSSEv1 28 application/vnd.in-toto+json %s ' "$(wc -c < payload.json | tr -d ' ')" | cat - payload.json > pae.bin
openssl dgst -sha256 -verify flock-evidence.pub -signature payload.sig pae.bin
```

`cosign verify-blob-attestation --key flock-evidence.pub --type <predicateType>` verifies it too. The
**Download signed day** button on the Evidence page saves the envelope exactly as served.

### Verifying a period

`flock evidence pull` saves every sealed day of a period, and `flock evidence verify` checks them offline: each
signature, each statement's digest, and the chain, so a missing, replaced or edited day shows and the command
fails. [auditing.md](auditing.md) is the auditor's guide.

### The signing key

The super admin owns it, like flock's other keys. Give an ECDSA P-256 private key in PEM:

```sh
openssl ecparam -name prime256v1 -genkey -noout | openssl pkcs8 -topk8 -nocrypt -out flock-evidence.key
```

and mount it as a file (a Kubernetes secret, or a Key Vault secret through the CSI driver) named by
`Assurance:Signing:KeyFile`, or give it inline as `Assurance:Signing:Key`. Without a key no day is sealed
(the facts are kept, and the days seal once a key is given). `Assurance:Signing:Ephemeral=true` makes a
throwaway key at start-up, for development and the journey tests only: days it signs can't be verified
after a restart. Rotating the key: keep the old public key with your auditor; days already sealed keep the
old `keyid`.

## Scopes

`GET /api/v1/evidence/days/{date}/checks?group=APP-0042` (or `?project=payments-web`) evaluates the same
checks over the facts that concern that group's projects (requests, decisions and integrity mismatches for
them), plus the flock-wide ones (policy, advisory watch, leavers). Scoped results are computed when asked
and are not signed: the sealed enterprise day is the signed record, and a scope is a view onto it.
Today's checks so far are available the same way, unsealed (`"sealed": false, "final": false`).

## Products: releases, patch windows and VEX

The platform checks say the gate held. Products answer the question patch policies actually run on: **how long
has a fix been available that this application's release hasn't taken?** Each application is checked against
what it ships, and a GRC platform can show one line per product instead of a list of CVEs.

### Recording releases from CI

After the build, CI sends the release's [CycloneDX](https://cyclonedx.org/) JSON SBOM (spec 1.4 to 1.6, as Syft,
cdxgen, Trivy or the CycloneDX tools write it) with the version and the environment it's deployed to:

```yaml
# .github/workflows/release.yml
permissions:
  contents: read
  id-token: write          # the job's own OIDC token signs it in to flock: no secret to store
steps:
  - run: syft . -o cyclonedx-json=bom.json
  - uses: tnbozman/flock/.github/actions/sbom-push@main   # pin to a release tag or commit
    with:
      url: https://flock.example.com
      app: APP-0042
      environment: production
      file: bom.json
```

Outside GitHub, install the CLI (`dotnet tool install --global Flock.Cli`) and run
`flock sbom push --url … --app APP-0042 --environment production --file bom.json`, with an OIDC token your CI
minted for flock in `FLOCK_ID_TOKEN` (GitLab: an `id_tokens:` entry). The call underneath is
`POST /api/v1/applications/{key}/sboms?version=&environment=` with the SBOM as the body. The environment may be
left out when the application deploys to one (or names none, which means `production`).

The job signs in as a **workload identity** ([identity.md](identity.md#ci-workload-identities)): a token that names
its repository and no person. flock grants it no role; it may record releases only for applications whose
**repositories** list that repository (`github.com/acme/payments-api`), and nothing else, not even a look at the
flock. Admins, and leads of the owning team, can send an SBOM by hand too (**Groups**, *Record a release*).

flock keeps **package URLs, never the SBOM**: each component's `purl` (without qualifiers) and the SBOM's SHA-256,
so a collector can match the file it holds. It keeps the current and the previous release per environment;
sending the same version again replaces it. An SBOM with no package URLs is refused (`assurance.sbom-invalid`):
generate it from the lockfile or the built image, not from source alone.

**Lean start.** An application with no releases recorded is judged from the lockfiles its projects sent flock
(the latest request per project and ecosystem that wasn't rejected). `supplychain.app.sbom_current` is then
`manual`, and the status says `"source": "lockfile"`. Add SBOMs for the products a customer or regulator asks
about.

### The application checks

| Id | Passes when |
| --- | --- |
| `supplychain.app.sbom_current` | Every environment the application deploys to has its deployed release's SBOM (`manual` with no SBOMs) |
| `supplychain.app.components_approved` | Every component from an ecosystem flock gates is in the flock. One that isn't came in another way (a bypass: see [egress-lockdown.md](egress-lockdown.md)) or was quarantined, rejected or lost since. Components of other ecosystems (OS packages, Go modules) and your own packages (`Assurance:Products:FirstParty`, package URL prefixes such as `pkg:npm/%40acme/`) are counted, not failed |
| `supplychain.app.fixes_in_window` | No fix has been available longer than its patch window without being deployed |
| `supplychain.app.no_unsupported_components` | No component is a lost sheep (deleted or yanked upstream) or deprecated by its maintainers ([below](#deprecated-components)) |
| `supplychain.app.exceptions_current` | Every known vulnerability with no fix has an in-date risk acceptance by a cyber lead |

**Patch windows** come from the risk profile: 48 hours for a critical, known exploited (CISA KEV) or malicious
advisory; otherwise two weeks for an internet-facing application and a month for the rest (the ISM's
ISM-1876, ISM-1690 and ISM-1693 defaults). The window starts **when flock first sees a fix listed** for that
advisory on that package, and that start is shared by every application and version: flock doesn't record
when upstream published the fixed version, so for history before flock watched an application the window
runs from the first time flock evaluated it. Applications are evaluated every hour
(`Assurance:Products:EvaluateInterval`) and whenever a release is recorded. A finding closes when every
environment's current release has left the vulnerable version.

A malware report has no fix: remove the package within the critical window. A risk acceptance stops the
clock until it ends.

### Deprecated components

A deprecated version is still served: deprecation is its maintainers' warning, not a withdrawal, and builds
shouldn't break overnight. The nightly head count reads what upstream says while it looks for every approved
version, and records it in the Catalogue (the package's status shows `deprecated` with upstream's message, and the
audit trail has `flock.catalogue.version-deprecated.v1`). An application that ships a deprecated version fails
`supplychain.app.no_unsupported_components` until it moves off it, or upstream lifts the deprecation and the next
head count clears it.

| Ecosystem | What counts as deprecated |
| --- | --- |
| npm | The version's `deprecated` message (`npm deprecate`) |
| PyPI | The project's status ([PEP 792](https://peps.python.org/pep-0792/)): `deprecated`, `archived` or `quarantined`, for every version |
| NuGet, Maven, container images | Not read yet: NuGet's deprecation is in its registration, which the head count doesn't fetch; Maven and OCI registries don't publish one |

End of life of runtimes, frameworks and operating systems on a vendor's schedule (Node 18, .NET 6, a base image's
distribution) isn't tracked: it isn't in the package registries flock reads.

### Reading an application's status

`GET /api/v1/evidence/applications/{key}/status` (schema `flock.evidence.application/v1`,
`GET /api/v1/evidence/schemas/application-v1.json`) returns the five checks, the releases, the `unsupported`
components (each with `why`, `lost` or `deprecated`, and upstream's message), and every finding:
the component, the advisory and its aliases, severity, `fixedIn`, the state (`overdue`, `in-window`, `no-fix`,
`accepted`), when the window started and closes, an acceptance's end, and the environments that ship it.
It's computed when asked and not signed. If the advisory feeds don't answer, it's a 503
(`assurance.advisories-unavailable`), never an empty list.

A collector turns findings into its platform's records: an `overdue` finding into a finding on the asset that
closes when it leaves the list, an `accepted` one into a security exception with its end date. When an
application's exposure changes, flock raises `flock.assurance.application-exposure-changed.v1`; a fix that
goes overdue notifies the owning team and its leads, and webhooks (`fix-overdue`,
[notifications.md](notifications.md)).

### VEX per release

`GET /api/v1/evidence/applications/{key}/releases/{version}/vex` (optionally `?environment=`) returns a
[CycloneDX 1.6](https://cyclonedx.org/capabilities/vex/) VEX document for a kept release. Each vulnerability
`affects` components by package URL, as the release's SBOM names them, and its `analysis` says:

| flock's state | `analysis.state` | `response` |
| --- | --- | --- |
| overdue, in-window | `exploitable` | `update`, with the fixed version and the window in `detail` |
| no-fix | `exploitable` | none |
| accepted | `exploitable` | `will_not_fix`, with the acceptance's end in `detail` |
| in the previous release, gone from this one | `resolved` | none |

`exploitable` means the version is affected: flock doesn't know whether the vulnerable code is reached. The
EU Cyber Resilience Act's vulnerability handling, and many customer questionnaires, ask for this per release.

People with any role read the same at `/api/v1/applications/{key}/status` and
`/api/v1/applications/{key}/releases/{version}/vex`, and on the **Groups** page.

## The check catalogue

`GET /api/v1/evidence/catalogue` (public, `flock.evidence.catalogue/v1`) describes every check: its scope (platform
or application), a theme (allowlist gate, integrity, vulnerability watch, patch windows, unsupported components, risk
acceptance, governed decisions, access, egress), when it passes, what it **proves**, and what it **leaves out** for a
person to assess. Every check is `coverage: part`: flock evidences the dependency slice of a control, never all of
it.

It names no framework. A collector maps checks to its platform's requirements (ISO 27001, NIST SSDF, SOC 2, NIST
800-53, Essential Eight, CMMC), with `leavesOut` as the part still to assess, so a new framework never needs a
change to flock.

## The committee and board report

`GET /api/v1/evidence/report` (schema `flock.evidence.report/v1`, `GET /api/v1/evidence/schemas/report-v1.json`)
summarises a period, the last 30 finished days unless `?from=&to=` say otherwise (up to 400 days):

- **continuity**: how many days were expected (from the first day flock sealed), how many are sealed, which are
  missing, and which don't name the sealed day before them;
- **checks**: for each check, the days it passed, failed or was attested, and the last failure with its
  observation;
- **totals** and **days**: the day counts (requests, decisions, quarantines, acceptances…) summed and day by day;
- **products**: one line per application, with its five checks, fixes overdue, in window and with no fix,
  accepted risks, unsupported components and how many days the latest fix is past its window; and the
  **portfolio** roll-up: applications inside their windows, the oldest late fix, accepted risks by criticality.

`?group=` reports for a portfolio (every application inside it) or an application, up to 92 days, with the
checks evaluated over that group's projects. The report is computed when asked and not signed: the sealed days are
the record. If the advisory feeds don't answer, `products` is empty and `productsUnavailable` says why (no answer is
never "nothing found"). In the web app: **Evidence → Report for the committee or board**, with **Print** and
**Download CSV**.

## Retention

Facts and sealed days are kept for `Assurance:RetentionDays` (730: two years, an audit period plus a
year), then deleted. The review policy's history is kept, because drift is measured against it. The
oldest kept day's `previous` points at a day that's gone, by design.

## The collector role

`flock.evidence-collector` is for a GRC platform's service account: it reads the evidence API and nothing
else (no requests, no packages, no audit trail). Cyber leads, admins and super admins read the evidence too
(**Evidence** in the web app). In Keycloak, give a confidential client a service account with the role
(the development realm has `flock-evidence`, secret `flock-evidence-secret`); in Entra ID, assign the app
role to the collector's service principal ([identity.md](identity.md#roles)).

| Call | Who | What |
| --- | --- | --- |
| `GET /api/v1/evidence` | evidence readers | Schema, predicate type, instance, retention, whether a key is set, the latest sealed day |
| `GET /api/v1/evidence/days` | evidence readers | Sealed days with their hashes and `changed`; `?from=&to=` (`yyyy-MM-dd`, up to 400 days; the last 90 by default) |
| `GET /api/v1/evidence/days/{date}` | evidence readers | The signed DSSE envelope, exactly as stored (404 `assurance.day-not-sealed` until sealed) |
| `GET /api/v1/evidence/days/{date}/checks` | evidence readers | The day's checks (`?group=` or `?project=` to scope) |
| `GET /api/v1/evidence/risk-profile` | evidence readers | The policy in force, the approved profile, and whether they match |
| `POST /api/v1/evidence/risk-profile` | cyber leads | Approve the policy in force as the risk profile |
| `GET /api/v1/evidence/keys` | anyone | The public keys, in PEM, with their key ids |
| `GET /api/v1/evidence/schemas/checks-v1.json` | anyone | The JSON Schema for the checks |
| `GET /api/v1/evidence/applications/{key}/status` | evidence readers | An application's checks, releases and findings |
| `GET /api/v1/evidence/applications/{key}/releases/{version}/vex` | evidence readers | A release's CycloneDX VEX |
| `GET /api/v1/evidence/schemas/application-v1.json` | anyone | The JSON Schema for an application's status |
| `GET /api/v1/evidence/report` | evidence readers | The committee and board report (`?from=&to=&group=`) |
| `GET /api/v1/evidence/schemas/report-v1.json` | anyone | The JSON Schema for the report |
| `GET /api/v1/evidence/catalogue` | anyone | What each check proves and leaves to people |
| `POST /api/v1/applications/{key}/sboms` | CI workload identities of the application's repositories; admins; leads of the owning team | Record a release from its CycloneDX SBOM |

Evidence readers are collectors, cyber leads, admins and super admins.
