# Auditing flock: checking the evidence yourself

This guide is for an auditor, or the person preparing for one. It shows how to take flock's sealed days, check
them without trusting flock or its operators, and read what they do and don't prove. You need the `flock` command
line (a .NET tool) and the public key flock's owner gives you. You don't need access to flock's database, and you
don't need to be online once you have the files.

## What you are checking

Each UTC day, flock evaluates the governance checks of [evidence.md](evidence.md) and seals the day: the results
become an [in-toto](https://github.com/in-toto/attestation/blob/main/spec/v1/statement.md) statement, signed in a
[DSSE](https://github.com/secure-systems-lab/dsse/blob/master/envelope.md) envelope with an ECDSA P-256 key that
the organisation's super admin holds. Each day also names the SHA-256 of the day before. That gives three
properties you can check:

| Property | What breaks it | How it shows |
| --- | --- | --- |
| **Origin**: flock signed it | A file someone else wrote | The signature doesn't verify with the key you were given |
| **Integrity**: nobody changed it | Editing any byte of a sealed day | The signature fails, or the statement's digest doesn't match |
| **Completeness**: no day is missing or swapped | Deleting a day, or replacing it with one signed again | A gap in the dates, or the next day names a different digest |

The third matters most. A signature alone can't tell you a bad day was quietly dropped from what you were shown;
the chain can.

## 1. Get the key from its owner, not from flock

Ask the organisation for the public key file and its **key id** (the first 16 hex characters of the SHA-256 of
the key). Get it the way you'd get any trust anchor: from the person responsible, in your audit file, not from the
same place as the evidence. flock also publishes it (`GET /api/v1/evidence/keys`, and `flock evidence pull` saves
it as `flock-evidence-<key id>.pub`); compare the id with the one you were given.

If the key was rotated during the period, you need each key that signed a day in it. Put them in one file, one
`-----BEGIN PUBLIC KEY-----` block after another.

## 2. Save the days

Someone with the evidence role (the GRC collector's service account, a cyber lead or an admin) saves them:

```sh
dotnet tool install --global Flock.Cli
export FLOCK_TOKEN=…          # a token with the evidence role, such as the collector's client-credentials token
flock evidence pull --url https://flock.example.com --from 2026-11-01 --to 2026-11-30 --out ./evidence-2026-11
```

Each day is saved as `<date>.dsse.json`, exactly the bytes flock served. Running it again keeps the days already
saved, so you can add a month at a time to the same folder. A GRC platform that already stores the daily files
(as evidence revisions) can hand you those instead: they are the same files.

## 3. Verify them offline

```sh
flock evidence verify --dir ./evidence-2026-11 --key flock-evidence.pub --from 2026-11-01 --to 2026-11-30
```

It prints one line per day and a verdict, and exits 0 only when every day of the period is present, signed by a
key you gave, unaltered, and chained to the day before:

```text
ok   2026-11-01  11 passed, 0 failed, 1 manual
…
ok   2026-11-14  10 passed, 1 failed (supplychain.gate.hash_verified), 1 manual
…
30 days from 2026-11-01 to 2026-11-30 verified: each signed by key 3f9c2a7b1d0e4c55, unaltered, and chained to the day before.
```

When a day is missing, it says so, and names the digest the next day expects in its place, so you can ask for
exactly that file:

```text
MISSING 2026-11-14: no sealed day; 2026-11-15 names it as the day before (sha256 9b1f…).
Not verified: 1 day missing.
```

Other failures it reports:

| Line | Meaning |
| --- | --- |
| `the signature doesn't verify` | The file was changed after flock signed it |
| `signed with key …, which isn't one you gave` | Signed by another key: a rotation you weren't told about, or not flock's |
| `names a different <date> as the day before … that day was replaced` | Someone with the key signed a new version of a day; the next day still names the original |
| `the statement's subject digest doesn't match its predicate` | The statement was assembled by hand |
| `N files claim this day` | Two different files for one day: ask which one was collected |

Pass `--from` and `--to` to check the ends of the period too; without them, the period is the first to the last
day in the folder. The very first day flock ever sealed names no day before it; so does the oldest day kept once
retention has removed older ones (`Assurance:RetentionDays`, two years by default).

A failed **check** (a day with `1 failed`) is not a failed **verification**: it is flock reporting, honestly, that
a control didn't hold that day. That is what you sample (step 5).

### Without the flock tool

Everything `verify` does can be done with OpenSSL and `jq`; [evidence.md](evidence.md#verifying-a-day) shows one
day. For the chain, compare each day's `predicate.previous.sha256` with `sha256sum` of the day before's decoded
`payload`. The CLI is a convenience, not a requirement: the formats are open standards.

## 4. Read what the checks claim, and what they don't

Every check covers **part** of a control. The check catalogue says, for each, what it proves and what it leaves
for people to assess:

```sh
curl -s https://flock.example.com/api/v1/evidence/catalogue | jq '.checks[] | {id, proves, leavesOut}'
```

The catalogue names no framework on purpose. The organisation's GRC platform (through its collector) maps checks to
requirements: for example, `supplychain.app.fixes_in_window` to Essential Eight's patch-applications requirements,
ISO 27001 A.8.8 or NIST 800-53 SI-2, always as partial coverage, with the catalogue's `leavesOut` as the part still
to assess. Ask to see that mapping.

Two limits to keep in view:

- **Installs that went around flock** aren't in the evidence. `supplychain.egress.bypass_blocked` is always
  `manual`: ask for the egress controls behind it ([egress-lockdown.md](egress-lockdown.md)).
  `supplychain.app.components_approved` catches bypasses that reach a product's release.
- **Software flock doesn't gate**: operating systems, base images' OS packages, desktop applications, runtimes'
  end of life. Other controls cover those.

## 5. Sample the decisions behind a day

The sealed days carry counts, never names. The detail stays in flock, where it was decided: someone who can read the
audit trail exports it from the first day you chose (**Audit** in the web app, or
`GET /api/v1/insights/audit.csv?from=2026-11-01T00:00:00Z`, [insights.md](insights.md)), and you sample from it: who approved which request, which risks a cyber lead accepted and why, and when each was
quarantined. Every count in a sealed day can be traced to entries there.

## 6. The period at a glance

**Evidence → Report for the committee or board** in the web app (`GET /api/v1/evidence/report`, schema
`flock.evidence.report/v1`) summarises a period: whether every day was sealed and chained, how many days each check
passed, failed or was attested, and one line per product (patch windows, accepted risks, unsupported components).
It is computed from the sealed days and is not signed itself: use it to decide what to sample, and the verified
files as the record.
