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
(`Assurance:ReviewSla:MedianHours` 24, `P95Hours` 72, `MaxAcceptanceDays` 180, `DriftGraceHours` 24), as
canonical JSON, hashed with SHA-256.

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

Evidence readers are collectors, cyber leads, admins and super admins.
