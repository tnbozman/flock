# Maintenance automation

flock is maintained mostly by automation: Claude in GitHub Actions, watched by people. This page explains
the loop, what each part may and may not do, the secrets it needs, and how to rehearse it. Sprint 11 built it.

```
nightly (04:23 UTC)                         weekly
  contracts: every provider, live            security-weekly (Mon): triage GHAS + Dependabot alerts,
  installs:  real clients, latest releases                          innovation scan
  report:    open / comment / close issues   upstream-watch (Wed): registry and client announcements,
  fix:       Claude raises a fix PR                                 drift issues -> fixture PRs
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
- **fix** calls `claude-fix.yml` for each **new** issue labelled `claude-fix`, one at a time.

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
real: the contract fails, an issue opens (titled `[Drill] ...`, labelled `drill`), and Claude raises a fix
PR as a draft, also titled `[Drill] ...`. Drill issues aren't closed by later nightly runs; close them with
their PR.

| Drill | Simulates | Expected outcome |
| --- | --- | --- |
| `pypi-simple-html-only` | PyPI drops its JSON simple API (PEP 691) and serves only HTML (PEP 503) | A `claude-fix` issue for `pypi`, and a draft PR teaching the provider the HTML index, with hashes from the link fragments |
| `upstream-down` | Every registry answers 503 | Every contract is a break, never a pass. Claude should find nothing to fix in flock and say so |
| `npm-hash-swapped` | npm publishes a different hash for every existing version | A `security-review` issue and **no** fix PR |

The drills are regression tests too (`tests/Flock.Maintenance.Tests/DrillTests.cs`, sprint 11's demo), run
against the recorded registries in every build.

## Claude's fixes (`.github/workflows/claude-fix.yml`)

Claude runs with [anthropics/claude-code-action](https://github.com/anthropics/claude-code-action) and
follows `.github/claude/fix.md`, which holds it to CLAUDE.md: test first, fail closed, no cache, every
download verified, never approve packages. It works on a `claude/fix-<issue>-...` branch and opens a PR
assigned to the repository owner, labelled `claude-fix`, that says what upstream changed. **It never
merges.** Branch protection on `main` (required reviews and the CI checks) is what makes that hold; keep it on.

Besides the nightly run, a maintainer can label any issue `claude-fix`, or run the workflow by hand with an
issue number. The action refuses label events from anyone without write access, so outsiders can't aim
Claude at their own text. Issue text is treated as data, not instructions.

## Weekly security work (`.github/workflows/security-weekly.yml`, Mondays)

- **triage**: the workflow collects open code scanning (CodeQL default setup), Dependabot and secret
  scanning alerts into files (never a secret's value) and Claude follows `.github/claude/security-triage.md`:
  a fix PR for what it can fix with a test, "needs a person" for leaked secrets and judgement calls, and a
  reasoned recommendation to dismiss false positives (it can't dismiss alerts itself). It keeps one
  `Security triage <year>-W<week>` issue with the table. Dependabot still opens its own update PRs
  (`.github/dependabot.yml`).
- **innovation**: Claude follows `.github/claude/security-innovation.md`: it looks outward at new
  supply-chain attacks, defences and standards, measures flock against them, and opens up to three ranked
  `security-innovation` issues and at most one small hardening PR. Nothing new means nothing opened.

## Upstream watch (`.github/workflows/upstream-watch.yml`, Wednesdays)

Claude follows `.github/claude/upstream-watch.md`: it reads the sources [providers.md](providers.md) lists for
each ecosystem, compares announced changes (API deprecations, new auth or headers, hash and provenance
changes, client releases) with each provider's code, and opens `upstream-change` issues before they break
anything. It also confirms the drift issues the nightly run filed and re-records fixtures in a PR.

## Setting it up

Add these repository secrets (Settings, Secrets and variables, Actions):

| Secret | Needed for | Notes |
| --- | --- | --- |
| `ANTHROPIC_API_KEY` | every Claude job | An Anthropic API key. Or use `CLAUDE_CODE_OAUTH_TOKEN` instead (from `claude setup-token`, for a Claude subscription) |
| `SECURITY_TRIAGE_TOKEN` | triage of Dependabot and secret scanning alerts | Optional. A fine-grained token for this repository with read-only **Dependabot alerts** and **Secret scanning alerts** (and **Code scanning alerts**). `GITHUB_TOKEN` can't read the first two; without it, only code scanning alerts are triaged |

Also:

- The [Claude GitHub App](https://github.com/apps/claude) must be installed on the repository. Claude's
  branches and PRs are made as the app, so CI runs on them (pushes made with `GITHUB_TOKEN` don't trigger
  workflows).
- Keep `main` protected: a required review and the `ci` checks. Claude's PRs then wait for a person.
- Without a Claude secret, the nightly run still runs, files and closes issues; the Claude jobs skip with
  a warning.
- GitHub disables scheduled workflows in a public repository after 60 days without activity. The nightly
  run's issues usually keep it active; if a schedule is disabled, re-enable it under Actions.

## Limits, on purpose

- Claude never merges, approves or dismisses anything, never records risk assessments, and never touches
  workflow permissions or secrets.
- A changed hash for a published version is never auto-fixed.
- The Claude jobs have a turn limit and a timeout, and their tools are allow-listed in each workflow.
