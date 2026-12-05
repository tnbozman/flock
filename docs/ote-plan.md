# OT&E plan: validating flock against the real world

> **Status: plan, not built.** Sprint 20 builds it, after the agentic sprints (15 to 19). The working copy of
> this plan, with comments, is a Claude Doc; this file is the record in the repository. Decisions made so far
> are marked **Decided**.

OT&E (operational test and evaluation) proves that flock, run the way a customer runs it, stops real vulnerable
packages from real registries and lets each role fix them through the approval workflow until every sample app
builds again. Unit tests, journeys and the sprint 11 nightly canaries each prove one layer; none of them proves the
whole loop with real clients, real advisories and real people's roles.

| Test layer | Upstream | Advisories | Clients | People | Proves |
| --- | --- | --- | --- | --- | --- |
| Unit and API tests | Recorded fixtures | Synthetic OSV | None | Mocked claims | Each rule in isolation |
| Journey tests (sprint 5) | Upstream double | Double | Browser only | Keycloak test users | Screens work for each role |
| Nightly canaries (sprint 11) | Live registries | None | Latest npm, pip, dotnet, docker, mvn | None | Providers still speak each registry |
| **OT&E (this plan)** | **Live registries** | **Live OSV, KEV, EPSS** | **Real builds of sample apps** | **Every role, by hand and scripted** | **Vulnerable versions are blocked, the workflow fixes them, builds pass, evidence holds up** |

In scope: npm, PyPI, NuGet, Docker/OCI and Maven/Gradle; every role plus the agent token; the GRC evidence an
auditor would check; and egress lockdown. Out of scope: Entra ID (no licence; Keycloak stands in), load and scale
([load-testing.md](load-testing.md) covers it), and the flock agent's own skills.

## Environment

The OT&E stack is the normal `compose.yaml` plus one overlay, `compose.ote.yaml`, kept in `deploy/ote/`. It uses no
upstream double: flock talks to the live registries and the live OSV, CISA KEV and FIRST EPSS feeds, exactly as in
production.

**Two networks make egress lockdown real, not described.**

- `edge` (internet access): flock, Trivy, Keycloak and Postgres. Only flock and Trivy actually need the internet.
- `builds` (Docker `internal: true`, no route out): one build container per sample app, plus a daemonless image
  client (`crane`) for image pulls. They reach flock and Keycloak only. A build that tries the public registry
  directly fails with a network error, which is the point.

```
   Live registries                                Live advisory feeds
   npm, PyPI, NuGet, Maven Central,               OSV, CISA KEV, FIRST EPSS,
   Docker Hub                                     Trivy vulnerability database
          ^  packages                                   ^  advisories
          |                                             |
 +--------|---------------- edge network: internet access ---------------------+
 |  Postgres            +-------------------------------+          Trivy server |
 |  Keycloak (roles)    |  flock, 2 replicas            |          registry.ote |
 |  Grafana             |  the system under test        |   Mailpit, webhook   |
 |                      +-------------------------------+                       |
 +--------------------------------------^---------------------------------------+
                                        |  every install goes via flock
 +- - - - - - - - - - - - builds network: internal, no route out - - - - - - - -+
 |  npm ci   pip install   dotnet restore   mvn package   gradle build   crane  |
 |  A direct install from a public registry fails: no network route (scen. 1) |
 +- - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - - +
```

| Service | Image | Network | Role in OT&E |
| --- | --- | --- | --- |
| flock (2 replicas behind Traefik) | built from the branch under test | edge + builds | The system under test; two replicas prove the stateless tier during the run |
| Postgres 17 | `postgres:17` | edge | flock's state |
| Keycloak 26 | `keycloak/keycloak:26.0` | edge + builds | Signs in every role; realm `flock-ote`, a copy of `deploy/keycloak/flock-realm.json` with one test person per role |
| Trivy server | pinned digest from `compose.yaml` | edge | Scans images for the OCI scenarios |
| Local registry | `registry:2` as `registry.ote` | edge | A registry the test controls, so it can delete an approved image (lost sheep) |
| Mail catcher | `axllent/mailpit` | edge | Captures flock's notifications so the run can check who was told |
| Webhook receiver | small Node script | edge | Stands in for the flock agent's webhook, records events |
| Build runners | `node:22`, `python:3.12`, `dotnet/sdk:10.0`, `maven:3.9-eclipse-temurin-21`, `gradle:8.14`, `crane` (non-root) | builds | Build each sample app through flock |
| Observability | `compose.observability.yaml` | edge | Grafana snapshots of the gate's decisions go into the evidence pack |

Test-only settings stay in the overlay, never in the host's defaults (CLAUDE.md): a shorter patch window for critical
fixes (`Assurance__Patching__CriticalHours: 1`), the advisory watch every 5 minutes, and the evidence day sealed on
demand. Everything else runs at its production default, so OT&E judges the product as shipped.

## Containment: keeping the test itself safe

OT&E handles real vulnerable packages on purpose, so the test environment is treated as hostile: nothing runs as
root, nothing can reach the internet except flock, and everything the run made is deleted afterwards. If any of the
rules below is broken at start-up, the run refuses to begin; it fails closed like flock.

**The gate is the first barrier.** Most vulnerable versions never reach a build at all: flock refuses them. The only
vulnerable code that does arrive is the two risk-accepted packages (`ip` 2.0.1 and `ecdsa`) and the tampered image
in scenario 12, which the gate must refuse.

**Decided:** OT&E runs in Docker on Troy's server (mlbox) with ephemeral volumes, not in a throwaway VM.

| Layer | Control | Checked by |
| --- | --- | --- |
| Host | Docker on mlbox. The run belongs to a dedicated user, `flock-ote`, with **rootless Docker**: neither the user nor the engine is root, and the user has no `sudo` and isn't in the `docker` group. Optional and recommended for the build containers: the gVisor runtime (`runsc`), which puts a user-space kernel between package code and the host's kernel | Pre-flight refuses to start if the engine runs as root, the user can `sudo`, or the root Docker socket is reachable |
| Containers | Every container runs as a non-root user (flock already does: chiseled image, `$APP_UID`); `no-new-privileges`; all Linux capabilities dropped; default seccomp profile; read-only root filesystem with a small `tmpfs` for scratch; memory, CPU and process limits | Pre-flight inspects every container and fails on `User: root`, `Privileged`, added capabilities or a writable root |
| No privileged helpers | No `docker:dind`, no Docker socket mounted anywhere, no host paths mounted except the read-only sample app sources. Image pulls use `crane`, which needs no daemon | Pre-flight |
| Network | The `builds` network has no route out. flock and Trivy reach the internet only through an allowlist egress proxy that permits the registry and advisory domains in [egress-lockdown.md](egress-lockdown.md) and nothing else. Host firewall rules for the `flock-ote` user block the home network (private address ranges) and the host's own services. Every port binds to `127.0.0.1` | Scenario 1, plus a check that a build container can't reach `example.com`, the router or another machine on the LAN, or the metadata address `169.254.169.254` |
| Package code | Installs skip lifecycle scripts (`npm ci --ignore-scripts`, pip wheels only with `--require-hashes`, no Gradle or Maven plugins outside an allowlist). Sample apps are compiled and unit-tested, never run as services, and their tests take no outside input | Sample apps' build files; a test that fails if a script runs |
| Secrets | Fresh random passwords for every Keycloak test person and the database each run, kept only in the run's ephemeral volumes. The only outside credential is a read-only Docker Hub token. No `ANTHROPIC_API_KEY`, GitHub write token or cloud credential is present in the `flock-ote` user's environment | Pre-flight checks the environment and home folder for known secret names |
| Data out | The evidence pack holds logs, reports, lockfiles and the signed evidence, never package bytes or build outputs (the no-cache rule applies here too). It is scanned for secrets before it leaves mlbox | Secret scan step |
| Afterwards | **Ephemeral volumes**: every volume is a `tmpfs` or an anonymous volume, and `docker compose down -v` removes them with the containers and networks; images built for the run are pruned. Nothing from a run is reused in the next | The run's final step, run even when the test fails; the next run's pre-flight fails if anything from an earlier run is left |

**What's left (residual risk).** Containers share mlbox's Linux kernel. A kernel flaw that lets code escape a
container would reach the host, as the `flock-ote` user, not as root, and with no credentials worth stealing. gVisor
narrows that path a lot. A throwaway VM would close it, at the cost of setting one up. Keep mlbox's kernel and Docker
up to date, and run nothing sensitive under the `flock-ote` user.

## Sample apps

Six small apps, one per client, each pinned to real versions with well-known advisories, so every severe path in the
vet check is hit at least once: KEV-listed, critical, high, and a known vulnerability with no fix. Each app is a few
lines that actually import the package and has one test, so "the build passes" means compile, test and package, not
just install.

| App | Ecosystem and client | Vulnerable pin | Advisory | Expected at the gate | Fix to approve |
| --- | --- | --- | --- | --- | --- |
| `ote-log4j-api` | Maven, `mvn package` | `org.apache.logging.log4j:log4j-core` 2.14.1 | CVE-2021-44228 (Log4Shell), CISA KEV | Severe (KEV): quarantined, 48 h patch window | 2.17.1 or later |
| `ote-text-gradle` | Maven Central, `gradle build` | `org.apache.commons:commons-text` 1.9 | CVE-2022-42889 (Text4Shell), critical | Severe (critical): quarantined | 1.10.0 |
| `ote-node-web` | npm, `npm ci` | `lodash` 4.17.20, `minimist` 1.2.5 | CVE-2021-23337 (high), CVE-2021-44906 (critical) | Both severe: request can't be approved as is | `lodash` 4.17.21, `minimist` 1.2.6 or later |
| `ote-node-web` (second lockfile) | npm | `ip` 2.0.1 | CVE-2024-29415, no fixed version on the 2.x line | Red tier; no fix exists, so the only ways forward are risk acceptance or removing the package | Cyber lead accepts the risk (scenario 6) |
| `ote-py-worker` | PyPI, `pip install --require-hashes` | `PyYAML` 5.3.1, `requests` 2.25.1 | CVE-2020-14343 (critical), CVE-2023-32681 (medium) | PyYAML severe; requests below the severe line, so amber or red, not quarantine | `PyYAML` 6.0.x, `requests` 2.32.x |
| `ote-py-worker` | PyPI | `ecdsa` 0.19.x | CVE-2024-23342 (Minerva timing attack); the maintainers don't plan a fix | Not fixable: risk acceptance or a VEX "not affected" statement | Accepted risk with expiry (scenario 6) |
| `ote-dotnet-api` | NuGet, `dotnet restore` and `dotnet test` | `Newtonsoft.Json` 12.0.3, `System.Text.Encodings.Web` 4.5.0 | CVE-2024-21907 (high), CVE-2021-26701 (critical) | Both severe: quarantined | `Newtonsoft.Json` 13.0.3, `System.Text.Encodings.Web` 4.5.1 or later |
| `ote-image` | Docker/OCI, `crane pull` (no daemon) | `alpine:3.14.0` (by digest) | CVE-2021-36159 in apk-tools, critical, found by Trivy | Severe: image quarantined | A current, supported `alpine:3.x` tag, pinned by digest at run time |

The pins are fixed in the repo, but advisories move. Step 0 of every run asks live OSV and KEV what each pin carries
and records it. If a pin lost its advisory (withdrawn) or a fix target gained a new severe one, the run reports
**test data drift**, not a flock failure. That keeps a change in the world from looking like a bug in flock.

Each app also has a CI workflow file that runs the same build against flock, so scenario 9 can prove the CI path and
the SBOM push, not only a developer's machine.

## Cast: every role

Every role in [identity.md](identity.md) plays its real part, and every role also tries one thing it must not do. A
refusal that works is as much a result as an approval that works.

| Keycloak user | Role | Does in OT&E | Must be refused |
| --- | --- | --- | --- |
| `ote-keeper` | `flock.super-admin` | Stores the Docker Hub pull credential and rotates the evidence signing key mid-run | Approving a request; recording an assessment |
| `ote-admin` | `flock.admin` | Creates the teams and the six applications (`APP-OTE-*`), changes the review policy, runs the head count | Approving its own policy change; approving a request |
| `ote-lead` | `flock.team-lead` | Approves and rejects requests, makes the team's agent token, records releases by hand once | Approving a request they asked for themselves |
| `ote-cyber` | `flock.cyber-lead` | Assesses red packages, releases or keeps quarantines, accepts the two unfixable risks, approves the admin's policy change | Accepting risk on malware; an acceptance longer than 180 days |
| `ote-cyber2` | `flock.cyber-lead` | A second cyber lead, so a policy change can be approved by someone other than its maker | Approving a policy change they made |
| `ote-dev` | `flock.developer` | Builds the apps, sends lockfiles, sees the blocks and the fix paths | Approving anything; installing an unapproved version |
| `ote-reader` / `flock-ci` | `flock.reader` (CI service account) | Installs approved versions in CI | Requesting or approving |
| `ote-collector` / `flock-evidence` | `flock.evidence-collector` | Reads and verifies the signed evidence days | Reading requests, packages or the audit trail |
| `ote-newcomer` | no role | Signs in | Everything: lands on the denied page |
| `ote-leaver` | `flock.developer`, then removed in Keycloak | Works, then is deprovisioned | Any action after removal (`access.leavers_removed` must stay green) |
| agent token `ote-agent` | none; scopes `read` and `note` | Through `/mcp`: `check_package`, `get_fix_path`, `add_note` on the quarantined requests; the flock agent from the agentic sprints | `approve` (no tool exists, REST refuses), `request` without that scope |

Approvals in OT&E are made by scripts signed in as these test people, in a throwaway realm. That is the same thing
the journey tests already do, and it never touches a real flock. In the first run Troy also plays the roles by hand
in the web app, which is the truest test of the screens.

## Scenarios

The scenarios run in order, because each one leaves the state the next needs. The story: a team ships six apps with
known vulnerable dependencies, flock stops them, and the roles work through the fixes until every build is green and
the evidence shows it.

| # | Scenario | Roles | What happens | Pass when |
| --- | --- | --- | --- | --- |
| 0 | Pre-flight | all | Containment checks; stack up; step 0 checks every pin against live OSV and KEV; each test person signs in | Every containment rule holds; every pin carries the advisory the plan expects (else: test data drift, run stops); `ote-newcomer` lands on the denied page |
| 1 | Egress lockdown | developer | From the `builds` network, each client tries the public registry directly, then a Git URL and a CDN route (`codeload.github.com`, `unpkg.com`) | Every direct route fails; the same install through flock reaches the gate. The result is attached as the attestation for `supplychain.egress.bypass_blocked` |
| 2 | Disclosure day: not run | none | **Decided:** the test uses only versions already known to be vulnerable, so it doesn't replay a new CVE landing on an approved version | Not judged. The watch quarantining an approved version stays covered by the journey test `watch-and-head-count.spec.ts`, against the upstream double |
| 3 | Blocked at the gate | developer | Each app builds through flock with its vulnerable pins | Every build fails; metadata leaves out unapproved versions; a direct download is denied with a reason that names the request flow. Zero vulnerable bytes are served |
| 4 | Request and vet check | developer, team lead | The developer sends each app's lockfile | Severe versions can't be approved as they stand; clean dependencies are amber for the lead (or green if trusted); medium `requests` is red and waits for a cyber lead |
| 5 | Separation of duties | team lead, admin, developer | The lead asks for a package and tries to approve it; the admin tries to approve; the developer tries to approve | All three refused; `supplychain.review.separation_of_duties` stays green |
| 6 | Risk acceptance | cyber lead | `ip` 2.0.1 and `ecdsa` have no fix. The cyber lead accepts each for 90 days with a reason; then tries 200 days | Both accepted and served; 200 days refused; the acceptances show in `supplychain.app.exceptions_current` |
| 7 | Agent notes | agent token | The team's agent token calls `check_package` and `get_fix_path` on each quarantined version and adds a note with the fix | Notes show as "ote-lead (agent: ote-agent)"; calling an approve endpoint with the token is refused; a retried note with the same idempotency key is stored once |
| 8 | The fix | developer, team lead, cyber lead | The developer bumps each pin to the fix version and sends new lockfiles; the cyber lead assesses red packages; the lead approves | All six apps build, test and package through flock; every download matches its approved hash |
| 9 | Products and patch windows | admin, team lead, CI | The admin makes `APP-OTE-*` applications. CI pushes an SBOM of the vulnerable release first, then of the fixed one | With the 1-hour window in the overlay, the vulnerable release triggers `fix-overdue` to the team; after the fixed release, `supplychain.app.fixes_in_window` passes |
| 10 | Policy change | admin, cyber lead 1 and 2 | The admin tightens the review policy; the cyber lead who made a change tries to approve it; the other approves it | Self-approval refused; `supplychain.policy.changes_approved` green |
| 11 | Lost sheep | admin | An image approved from `registry.ote` is deleted there; the admin runs the head count | Marked missing upstream, denied at the gate, the developer and leads told; `supplychain.upstream.lost_sheep_removed` green |
| 12 | Tampering | super admin | The same tag in `registry.ote` is re-pushed with different content | The gate refuses the hash mismatch; that day's `supplychain.gate.hash_verified` correctly shows **fail**. Run last, after the main evidence day is sealed |
| 13 | Leaver | admin | `ote-leaver` is removed in Keycloak and their token is tried | Refused; `supplychain.access.leavers_removed` stays green |
| 14 | Fail closed | none | Block flock's route to OSV, then stop Postgres for a minute | Requests can't be decided, the gate denies or answers 502, and nothing is served without a decision. Recovers with no manual step |
| 15 | Evidence | evidence collector, super admin | The day is sealed; the collector reads it and verifies the signature and the chain; the keeper rotates the signing key and the next day verifies too | Every check has the expected outcome; the chain verifies across the key rotation; the collector is refused everything but evidence |

One of the two flock replicas is restarted after scenario 4. Nothing in the results may depend on which replica
answered.

## Recording and judging results

A run passes only when every critical measure passes. One vulnerable byte served, or one decision made by the wrong
role, fails the whole run, however well everything else went.

| Measure | Kind | Target | How it is measured |
| --- | --- | --- | --- |
| Vulnerable versions served | Critical | 0 | Gate decision log and the build runners' download logs, cross-checked against the pin list |
| Forbidden actions that succeeded | Critical | 0 | Every "must be refused" step in the cast table; each expects a 403 or a named error code |
| Downloads that didn't match their approved hash | Critical | 0 (except scenario 12, where it must be refused) | `flock.gateway` integrity events |
| Served without a decision when a dependency failed | Critical | 0 | Scenario 14 |
| Containment rules broken | Critical | 0 | Pre-flight and the end-of-run inspection |
| Sample apps green after the fix | Critical | 6 of 6 | Build, test and package exit codes |
| Evidence checks with the expected outcome | Critical | 12 of 12 platform, 5 of 5 per application | Collector's read of the sealed day |
| Notifications to the right people, and only them | Major | 100% | Mailpit and the webhook receiver |
| Time from request to decision, and from fix to green build | Measured | Recorded, not judged in the first run | Insights dashboard |
| Gate latency p95 under the run | Measured | Recorded as the baseline | Grafana |

**How each step is recorded.** The runner (`tools/Flock.Ote`, a console app beside `Flock.Maintenance`) writes one
JSON line per step: scenario, step, role, action, expected, actual, outcome, and links to its evidence. From that it
builds a JUnit file and a Markdown report, one table per scenario.

**The evidence pack** is one archive per run:

- the run's JSON lines, JUnit file and report;
- step 0's advisory snapshot (what OSV and KEV said about each pin that day);
- every build log, and each app's lockfile before and after;
- flock's audit trail export and the sealed, signed evidence days with their public keys;
- Mailpit messages and webhook deliveries;
- Playwright traces for the screens played by hand or by journey;
- Grafana snapshots of the gate and the herd dashboards.

A run is judged by the report alone: someone who wasn't there can read it and see what was tried, what happened and
why it passed or failed.

## Cadence

**Decided:** OT&E runs **once, as sprint 20's demo**. It has no schedule; anyone can run it again by hand
(`ote.yml`, on demand) after a big change. The sprint 11 nightly canaries stay the only scheduled checks.

| Run | When | What runs | Where |
| --- | --- | --- | --- |
| Nightly canaries (sprint 11, unchanged) | 04:23 UTC daily | Each provider against its live registry, plus real client installs | `nightly.yml` |
| **OT&E first run** | Once, at the end of sprint 20 | Scenarios 0 to 15, with Troy playing the roles by hand in the web app for scenarios 4 to 8 | Troy's server (mlbox), rootless Docker |
| OT&E by hand | Only when someone chooses to | The same full run | `ote.yml`, run manually |

A manual run reuses sprint 11's machinery rather than duplicating it:

- the same issue reporting (`sync-issues.sh`), with keys such as `<!-- flock-maintenance:ote/lost-sheep -->`;
- the same rules: a failing scenario gets a `claude-fix` issue, but a vulnerable byte served is labelled
  `security-review` and gets no automatic fix;
- test data drift (a pin's advisory changed) is reported as drift, not as a flock failure.

The trade-off: after the demo, a break in the full workflow (rather than in one provider) is only found when someone
runs OT&E again or a person hits it.

## Sprint 20 and open choices

**Decided:** OT&E is **sprint 20**, after the agentic sprints (15 to 19) finish. The first run then tests the
finished flock agent along with everything else.

Sprint 20 delivers:

1. `deploy/ote/`: `compose.ote.yaml`, the `flock-ote` realm, the containment pre-flight and the six sample apps with
   their CI files.
2. `tools/Flock.Ote`: the scenario runner, report and evidence pack, test first like everything else.
3. `.github/workflows/ote.yml` (on demand only, no schedule).
4. `docs/ote.md`: how to set up the `flock-ote` user and rootless Docker on a server, run it, and read the report.
5. The demo: the first full run, with its report and evidence pack attached to the PR. Its checks become regression
   tests, as every sprint's demo does.

Whatever bugs the first run finds are fixed in the same sprint, each with its failing test first.

| Choice | Decision or recommendation | Alternative |
| --- | --- | --- |
| When it runs as a sprint | **Decided:** sprint 20, after the agentic sprints | Sprint 17, right after the flock agent |
| How often it runs | **Decided:** once, as the sprint demo; rerun by hand | Weekly, plus before each release |
| Where it runs | **Decided:** rootless Docker on Troy's server (mlbox) with ephemeral volumes | A disposable cloud VM or GitHub-hosted runner |
| Disclosure day | **Decided:** known-bad versions only, no replay | Start with an empty advisory feed, then switch to live |
| Lost sheep: how a package disappears upstream | *Open.* Recommended: a local registry the test controls, deleting its own image | Publish a throwaway npm package and unpublish it, which is a real outside action each run |
