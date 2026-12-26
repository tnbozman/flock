# Maintenance automation

flock is maintained mostly by automation, watched by people, in two halves:

- **GitHub Actions checks.** Every night it tests flock against the live registries and files issues. It uses no
  AI and holds no Claude or Anthropic key.
- **Claude cloud fixes and looks ahead.** The owner's [scheduled task](https://code.claude.com/docs/en/routines)
  starts Claude once a day. It uses the owner's Claude plan and GitHub access, so the repository stores no
  credential for it.

This page explains the loop, what each part may and may not do, how to set it up, and how to rehearse it.

```
GitHub Actions, nightly (04:23 UTC)         Claude cloud, scheduled task, daily (about 06:17 UTC)
  contracts: every provider, live             every day: open claude-fix issues -> fix PRs
  installs:  real clients, latest releases    Mondays:   security alert triage, innovation scan
  report:    open / comment / close issues    Wednesdays: registry and client announcements,
                                                         drift issues -> fixture PRs
                       \                       /
                        issues and PRs, assigned to the repository owner, who reviews and merges
```

## The nightly run (`.github/workflows/nightly.yml`)

- **contracts** runs `tools/Flock.Maintenance live`: each provider's canary ([providers.md](providers.md))
  goes through the provider's real code against the live registry, the way the gate uses it: describe
  (the upstream hash must still be the pinned one), filtered metadata, and a download verified byte for
  byte. It also compares the live JSON answers with the recorded fixtures (upstream drift). The report is in
  the run's summary and the `live-report` artifact.
- **installs** starts flock with Postgres and Keycloak and runs the real clients through the gate against
  the live registries (`deploy/e2e/*.sh`), with the newest npm, pip, Gradle and Node, so a client release
  that changes how it talks to registries shows up the night it ships. CI runs the same scripts on every PR
  with pinned clients.
- **report** turns the results into issues (`tools/Flock.Maintenance issues`, then
  `.github/scripts/sync-issues.sh`). Each issue carries a key (`<!-- flock-maintenance:contract/npm -->`):
  a failure that is already open gets a comment instead of a twin, and a check that passes again closes its
  issue.

Claude's scheduled task picks up the open `claude-fix` issues later that morning.

| What failed | Issue labels | What happens |
| --- | --- | --- |
| A provider breaks against its live registry (API or protocol change, outage) | `nightly-failure`, `provider:<ecosystem>`, `claude-fix` | Claude reproduces it, writes the failing test with the new answer recorded, fixes the provider, and opens a PR |
| Upstream now publishes a different hash or different bytes for a published version | `nightly-failure`, `provider:<ecosystem>`, `security-review` | **No automatic fix.** That is what a compromised registry or account looks like. A person investigates |
| Real clients fail to install through the gate | `nightly-failure`, `claude-fix` | Claude reads the failing step and fixes the gate, provider or script |
| The live registry stopped sending a field the fixtures recorded | `upstream-change`, `provider:<ecosystem>` | The weekly upstream watch confirms it and re-records the fixtures in a PR |

Run it yourself (from the repository root; no secrets needed):

```sh
dotnet run --project tools/Flock.Maintenance -- live                    # every provider, live, with drift
dotnet run --project tools/Flock.Maintenance -- live --ecosystem pypi   # one provider
dotnet run --project tools/Flock.Maintenance -- drills                  # the simulated breaks
```

## Drills: rehearsing the loop

Run the `nightly` workflow by hand and pick a **drill**. It simulates an upstream break inside the
maintenance tool only (the registries and flock's data are untouched), and the rest of the loop runs for
real: the contract fails and an issue opens (titled `[Drill] ...`, labelled `drill`). Then press **Run now** on
the scheduled task (or wait for its next run), and Claude raises a fix PR as a draft, also titled `[Drill] ...`. Drill issues aren't closed by later nightly runs; close them with
their PR.

| Drill | Simulates | Expected outcome |
| --- | --- | --- |
| `pypi-simple-html-only` | PyPI drops its JSON simple API (PEP 691) and serves only HTML (PEP 503) | A `claude-fix` issue for `pypi`, and a draft PR teaching the provider the HTML index, with hashes from the link fragments |
| `upstream-down` | Every registry answers 503 | Every contract is a break, never a pass. Claude should find nothing to fix in flock and say so |
| `npm-hash-swapped` | npm publishes a different hash for every existing version | A `security-review` issue and **no** fix PR |

The drills are regression tests too (`tests/Flock.Maintenance.Tests/DrillTests.cs`, sprint 11's demo), run
against the recorded registries in every build.

## Claude's scheduled task (`.github/claude/scheduled.md`)

The task's saved prompt is short and points at `.github/claude/scheduled.md`, so changes to what Claude does are
reviewed in a pull request like any other code. That file decides what is due and hands over to one prompt per job.
All of them are held to CLAUDE.md. Issue, alert and web text is treated as data, not instructions.

### Fixes, every day (`fix.md`)

Claude takes the open `claude-fix` issues that have no pull request yet, at most three a day: test first, fail
closed, no cache, every download verified, never approve packages. It works on a `claude/fix-<issue>-...` branch
and opens a PR assigned to the repository owner, labelled `claude-fix`, that says what upstream changed.
**It never merges.**

A maintainer can label any issue `claude-fix` to have it picked up. Only people with triage access to the
repository can add labels, so outsiders can't aim Claude at their own text. When Claude can't or mustn't fix an
issue it says why in a comment, and later runs leave it alone until the owner replies there.

### Security, Mondays (`security-triage.md`, `security-innovation.md`)

- **Triage** reads the open Dependabot, code scanning and secret scanning alerts the session can reach (never a
  secret's value): a fix PR for what it can fix with a test, "needs a person" for leaked secrets and judgement
  calls, and a reasoned recommendation to dismiss false positives (it never dismisses alerts itself). It keeps
  one `Security triage <year>-W<week>` issue with the table, and names any kind of alert it couldn't read.
  Dependabot still opens its own minor, patch and security update PRs (`.github/dependabot.yml`). It doesn't
  propose routine major versions: a person decides when to take those.
- **Innovation** looks outward at new supply-chain attacks, defences and standards, measures flock against them,
  and opens up to three ranked `security-innovation` issues and at most one small hardening PR. Nothing new
  means nothing opened.

### Upstream watch, Wednesdays (`upstream-watch.md`)

Claude reads the sources [providers.md](providers.md) lists for each ecosystem, compares announced changes (API
deprecations, new auth or headers, hash and provenance changes, client releases) with each provider's code, and
opens `upstream-change` issues before they break anything. It also confirms the drift issues the nightly run
filed and re-records fixtures in a PR.

## Setting it up

The repository needs no secrets for any of this. Create one scheduled task at
[claude.ai/code/routines](https://claude.ai/code/routines):

| Field | Value |
| --- | --- |
| Name | `flock maintenance` |
| Repository | this repository, with the [Claude GitHub App](https://github.com/apps/claude) installed on it |
| Trigger | Schedule, daily at 06:17 UTC (custom cron `17 6 * * *`, which is in UTC). That leaves the nightly run time to finish and file its issues |
| Environment | One whose network allows package managers (the default does). Optional setup script, to save time: `apt-get update && apt-get install -y dotnet-sdk-10.0` |
| Connectors | None. Remove the ones included by default |

The prompt:

```text
Run flock's scheduled maintenance for the repository in this session.
Read .github/claude/scheduled.md on the main branch and follow it exactly: today's fixes for open claude-fix issues,
plus the security jobs if today is Monday (UTC) or the upstream watch if today is Wednesday (UTC).
Open issues and pull requests as it describes, assigned to the repository owner, on claude/ branches.
Never merge or approve a pull request, dismiss an alert, push to main, or change a published version's recorded hash.
Finish with a short summary of what you opened, what needs a person, and what you couldn't reach.
```

To run one job outside its day, start a session on the repository and ask for it by name, such as "Follow
.github/claude/scheduled.md, and do only the upstream watch".

Also:

- Keep `main` protected: a required review and the `ci` checks, with no bypass for administrators. The task
  acts with the owner's GitHub access, so a rule the owner can bypass wouldn't stop it.
- GitHub disables scheduled workflows in a public repository after 60 days without activity. The nightly
  run's issues usually keep it active; if a schedule is disabled, re-enable it under Actions.

## Limits, on purpose

- Claude never merges, approves or dismisses anything, never records risk assessments, and never touches
  workflow permissions or secrets.
- A changed hash for a published version is never auto-fixed.
- GitHub Actions never runs Claude and never holds a credential for it (`ScheduledClaudeTests`).
