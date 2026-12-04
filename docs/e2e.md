# Journey tests

`e2e/` holds flock's journey tests: [Playwright](https://playwright.dev) driving a real Chromium
against the whole stack (flock, Postgres, Keycloak and a double for the internet), one test per
thing a person comes to flock to do. They run in CI on every pull request (the `journeys` job) and
guard every sprint from 5 on. The unit tests prove each piece; these prove the pieces still add up
to what each role needs.

## What they cover

| Journey file | Who | What it proves |
| --- | --- | --- |
| `sign-in.spec.ts` | every role, and someone with none | Signing in through Keycloak's own form, each role's navigation, a deep link surviving sign-in, signing out at flock and at Keycloak |
| `developer-requests.spec.ts` | developer | A lockfile upload becomes a request waiting for a team lead; a bad file is turned away; install scripts are called out |
| `team-lead-review.spec.ts` | team lead, developer | Approving a whole tree; rejecting with an alternative the developer is pointed to; a reason is required; four eyes on a lead's own request |
| `vet-check.spec.ts` | developer, team lead, cyber lead | Green auto-approves; red waits for a cyber lead's assessment, then a lead approves; a trusted red joins on its own once assessed; malware can't be accepted |
| `quarantine.spec.ts` | cyber lead, developer | A new severe advisory quarantines an approved version when the flock is scanned; only cyber leads can scan |
| `access-tokens.spec.ts` | developer, reader | A token is shown once, opens the gate, and revoking it shuts the gate |
| `pypi.spec.ts` | developer, team lead | A hashed requirements.txt becomes a request; approval notifies the developer; pip-style downloads with a token as the Basic password see only approved releases, verified |
| `maven.spec.ts` | developer, team lead | What a Maven build downloaded becomes a request showing the files flock hashed; a lead approves; mvn-style downloads with a token see only approved versions, every file and its `.sha1` verified, and are challenged for Basic alone |
| `watch-and-head-count.spec.ts` | developer, team lead, cyber lead, admin, everyone | A quarantine notifies the developer and cyber leads (and not admins); an admin's head count finds a yanked release and the developer and team leads are told; only cyber leads and admins may count |
| `roles-and-access.spec.ts` | admin, super admin, reader, everyone | Access denied for the wrong role, in the browser and the API; settings and keys and vaults for admins and super admins; a reader sees but doesn't ask |
| `provisioning.spec.ts` | super admin, admin, the identity provider | A provisioning token made in Keys and vaults lets an Entra-shaped SCIM client send a group, which appears as a team in Settings with a working team token; someone deactivated leaves it; the token opens SCIM only, and revoking it shuts SCIM |
| `insights.spec.ts` | admin, cyber lead, developer | A tree a team lead turned away shows on the dashboard; an admin replays a looser rule and is shown that tree; a cyber lead reads who turned it away in the audit trail, which a developer can't open |
| `groups-and-evidence.spec.ts` | admin, developer, cyber lead | An admin registers an application; a developer's request shows it, and Insights for it counts the request; a cyber lead approves the risk profile and reads today's checks, which a developer can't open |
| `flock-agent.spec.ts` | team lead, the flock agent | A waiting request gets the flock agent's summary note (its container, on a recorded model the double serves), labelled as an agent's, and the lead still decides; a justification that instructs the agent is flagged and the request still waits |
| `settings.spec.ts` | admin, developer, team lead | Turning green auto-approval off in Settings makes a clean tree wait for a team lead. It changes a flock-wide setting, so it runs in its own Playwright project after every other journey, and puts the setting back |

## Running them

They need the stack. Start it with the e2e override, which adds the upstream double and points
flock at it:

```sh
docker compose -f compose.yaml -f compose.e2e.yaml up -d --build
cd e2e
npm ci
npx playwright install chromium
npx playwright test                 # all of them
npx playwright test vet-check       # one file
npx playwright test --ui            # watch them run, step through, pick what to run
npx playwright show-report          # the last run's report, with traces of failures
```

`FLOCK_URL`, `KEYCLOAK_URL` and `UPSTREAM_URL` point the tests elsewhere (defaults: ports 8080, 8081
and 4873 on localhost). The stack keeps its data between runs; that's fine, because every test makes
its own packages and projects (below). `docker compose -f compose.yaml -f compose.e2e.yaml down -v`
starts afresh.

When a journey fails in CI, the run's artifacts hold the HTML report (`journeys-report`) and, for
each failed test, its trace, screenshots of every person's browser and their video
(`journeys-failures`). `npx playwright show-trace trace.zip` replays a trace step by step, with the
page, network and console at each step.

## How the suite is built

```
e2e/
  upstream/server.mjs   the upstream double: npm registry, Python Package Index, a Maven repository, a container registry, Trivy reports, OSV, KEV and EPSS in one small server
  support/              people, the API seeding client, the upstream control client, fixtures
  pages/                one page object per screen
  journeys/             the tests, one file per area, named for what people do
```

**The upstream double.** flock reads the npm registry, the Python Package Index, Maven repositories, container registries,
Trivy, OSV, CISA KEV and FIRST EPSS. In the e2e stack all of them are `e2e/upstream/server.mjs`, which starts empty.
Its registry is `registry.test` to flock and pushes real (tiny) images; its Trivy report server
answers with whatever findings a test files for an image, so no journey runs Trivy itself. A test publishes the made-up packages it
needs and files the advisories it needs through its control API, so nothing depends on the real
internet, and a "critical advisory" is exactly as critical as the test says. It builds real tarballs
with real hashes, so flock's hash checks run as they do in production.

**Isolation.** Tests run in parallel against one stack. The SCIM journeys provision made-up people, never the realm's test people, so no team changes who decides anyone else's requests. A journey that changes a flock-wide setting goes in `settings.spec.ts`, which runs alone at the end. Each makes names nobody else uses
(`uniqueName`, `seed.project`), and only ever looks for its own: the review queue is shared, so a
page object picks a request by its project name, never "the first one".

**Seeding.** `seed` sets the scene through the API, as the people involved: `seed.pendingRequest`
has the developer ask, `seed.inTheFlock` has a developer ask and a team lead approve. The step a
journey is about always happens in the browser. Seeding is test data in a throwaway stack with the
development realm's test people; real approvals stay human decisions made in flock.

**People.** `support/people.ts` lists one person per role from `deploy/keycloak/flock-realm.json`
and the navigation each should see. `signIn(person)` opens a browser of that person's own (a new
context, so sessions never mix) and signs in through Keycloak's real login form. A journey with
several people signs each in once and switches between their pages.

**Page objects and test ids.** Tests talk to screens through `pages/`, never to selectors directly,
so a screen's change is fixed in one place. Page objects find things by role and accessible name
first (`getByRole('button', { name: 'Check' })`), then by test id. A test id is a
`data-test="..."` attribute in the web app, the same one its Vitest tests use
(`testIdAttribute: 'data-test'`). Never select by CSS class or position: Tailwind classes and
layout change with design work.

## Adding a journey

1. **Name the journey** for what the person achieves, in the person's words: "a cyber lead releases
   a red version", not "test assessments endpoint". Add it to the file for its area, or a new
   `journeys/<area>.spec.ts`. Comment at the top which sprint's promise it keeps.
2. **Set the scene with `seed` and `upstream`**: publish the versions it needs
   (`seed.version('parser', { trusted: true, scripts: {...} })`), file advisories
   (`upstream.advise([version], { severity: 'CRITICAL' })`), publish and yank Python releases
   (`seed.python('dates', '2.0.0')`, `upstream.yank(release)`), and seed requests or approvals that
   happen before the journey starts.
3. **Sign in the people** with `signIn(people.<role>)` and drive the steps through page objects.
   Add a method to a page object (or a new one in `pages/`, wired into `Flock` in
   `support/fixtures.ts`) rather than reaching for selectors in the test.
4. **Need a new hook in the app?** Add `data-test="..."` to the element in `web/`, named for what it
   is (`decision`, `needs-assessment`), and keep it stable. Test ids are part of the contract.
5. **Assert what the person sees**, with web-first assertions (`await expect(locator).toHaveText(...)`)
   that wait on their own. Never `waitForTimeout`. Check the API only for what the browser can't
   show, such as a token refused at the gate.
6. **Run it a few times** in parallel before pushing: `npx playwright test <file> --repeat-each=5`.
   A flaky journey is a bug, in the test or in flock: fix it, never retry it into green.

Each sprint's demo becomes a journey here, alongside its API-level regression test.

## When a journey finds a bug

Fix flock, not the test, and add a unit test for the fix in the same change, so the bug is caught
at the cheapest level too. Sprint 5's journeys found three this way:

- A person sent to a page their role doesn't open was quietly taken to the overview. They now see
  "You don't have access to this page", with the permission it needs and the roles that grant it.
- People with no flock role could open Packages, Advisories, Access tokens and request pages and
  got API errors. Those pages now need `flock.read` like the API does.
- Signing out forgot the ID token before asking Keycloak to end the session, so Keycloak asked "Do
  you want to log out?" and left the person on its page. Sign-out now hands Keycloak the ID token
  and returns straight to flock's sign-in page.
