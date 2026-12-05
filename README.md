<h1>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/brand/flock-logo-dark.svg" />
    <img alt="flock" src="docs/brand/flock-logo.svg" height="64" />
  </picture>
</h1>

**Your approved herd.** A cache-less dependency gate for **npm, PyPI, NuGet, Maven and OCI images**.

Your software supply chain is a flock. Every dependency you take on, and every
dependency *it* takes on, is an animal you are now responsible for. Left to
wander, a flock picks up strays, and one sick animal can spread to the rest.
flock keeps the herd counted, penned and checked, without you having to build
a barn big enough to hold every animal you've ever seen.

Developers and CI point their package managers at flock. It:

- **keeps strays out:** serves only approved package versions, and rewrites
  registry metadata so resolvers never see the others, transitive dependencies included;
- **holds no barn:** streams approved bytes straight from the upstream registry
  and stores nothing, so there is no growing artifact store to manage;
- **checks the brand:** verifies each download against the hash recorded at approval;
- **keeps the fold:** approvals, rejections and risk assessments live in flock,
  decided by people with the right SSO role, with a read-only Git mirror for audit;
- **pens the sick:** quarantines a version the moment a new advisory affects it,
  until a risk assessment (the vet check) clears it;
- **reports lost sheep:** when upstream deletes or yanks an approved version,
  flags it and tells the teams that use it to move off.

> **Status:** **v1.0** (sprint 10 of the [roadmap](#roadmap)). New here? Start with
> [bringing an organisation onto flock](docs/onboarding.md), [making flock the only way in](docs/egress-lockdown.md)
> and [running flock](docs/operations.md) (Helm chart, Grafana dashboards, alerts). Insights shows what the flock is
> doing, replays a proposed review rule against 90 days of history before you turn it on, and keeps an audit
> trail of who did what ([docs/insights.md](docs/insights.md)). Each day flock seals signed, chained evidence that
> the supply chain was governed, for any GRC platform to collect, and reports by application and portfolio; CI
> records each release's SBOM, and flock tracks per product how long fixes have waited against your patch windows,
> with a VEX per release ([docs/evidence.md](docs/evidence.md#products-releases-patch-windows-and-vex)). The gate serves **npm**, **PyPI**
> ([docs/pypi.md](docs/pypi.md)), **NuGet** ([docs/nuget.md](docs/nuget.md)), **Maven** for mvn and Gradle, with every
> file of every version hashed by flock itself ([docs/maven.md](docs/maven.md)), and **container images** by digest,
> scanned with Trivy, with a sample Kyverno policy that keeps clusters on the flock ([docs/oci.md](docs/oci.md)).
> Every quarantined version shows its fix path ([docs/advisories.md](docs/advisories.md#fix-paths)), and flock
> runs as many stateless replicas as you need on one database ([docs/scaling.md](docs/scaling.md)). Your identity provider sends
> flock its people and teams over SCIM ([docs/provisioning.md](docs/provisioning.md)); a request belongs to a
> team, its team leads decide it, and its people hear what happens to what it brought in. flock watches its flock on its own: every hour it checks every version
> against the malware, known-exploited and critical feeds and quarantines what's severe, and every night
> its head count finds versions deleted or yanked upstream, the lost sheep. People hear about it in the
> web app and through webhooks ([docs/notifications.md](docs/notifications.md)). Every requested version
> gets a vet check ([docs/advisories.md](docs/advisories.md)): OSV advisories and malware reports, CISA
> KEV, EPSS, install scripts, publisher changes, provenance and look-alike names. Developers ask for
> packages by handing flock a lockfile or a hashed requirements.txt; team leads approve or reject the
> whole tree in the web app. Decisions live in flock's database with an audit log and a read-only mirror
> to [`flock-allowlist`](docs/allowlist-mirror.md). Every role's main journeys run in a real browser
> against the whole stack on every pull request ([docs/e2e.md](docs/e2e.md)). Sign-in works with
> Keycloak, Microsoft Entra ID or any OpenID Connect provider.

## The flock, in plain terms

The story lives in the docs. Code, config and API names stay plainly technical,
so nobody has to learn the metaphor to run it.

| In the story | In the system |
| --- | --- |
| The flock | The approved package versions your teams may install |
| The fold | The Catalogue module, the record of who belongs (mirrored read-only to [`flock-allowlist`](https://github.com/tnbozman/flock-allowlist) for audit) |
| The gate | The Gateway module, the only way in or out of the field |
| Strays | Unapproved packages: turned away, and invisible in the index |
| Checking new arrivals | The Intake module checking a requested lockfile before it joins |
| The nightly head count | The Advisories module re-checking every approved version |
| The sick pen | The `quarantined` state: a version hit by a new advisory is separated |
| The vet check | A recorded risk assessment that clears it or keeps it penned |
| A lost sheep | The `missing_upstream` state: deleted or yanked upstream, so it must leave the flock |

## No cache, on purpose

flock never keeps a copy of a package. If npm, PyPI or nuget.org is down, installs wait.
If a package is deleted or yanked upstream, it is gone for you too, and that is
the point: nobody can patch a package that no longer exists, so it doesn't
belong in your supply chain. flock treats a disappearance as a signal, not
something to paper over with a cache. The nightly head count spots it, marks
the version `missing_upstream`, and opens a pull request naming the
replacement versions that are already approved, so teams can move off it.

## Architecture

flock is a .NET 10 **modular monolith**.

- `src/Flock.Host` composes the modules and owns cross-cutting concerns: logging,
  OpenTelemetry, global exception handling (RFC 9457 problem details), correlation ids
  and the choice of database provider. It is the only project that references modules.
- `src/BuildingBlocks` is the shared integration layer: a small mediator for
  requests between modules, integration events in a CloudEvents 1.0 envelope, the
  `IModule` contract, and the database-provider abstraction.
- `src/Modules/<Name>` holds one module, split into a `.Contracts` project (the
  requests and events it shares) and the module itself, layered as
  `Controllers` → `Services` → `Data`. Each module owns one database schema.
- Modules never reference each other. They talk only through another module's
  `.Contracts`, via the mediator or events. Architecture tests enforce this.
- `web/` is the Vue 3 web app (TypeScript, Tailwind CSS, PrimeVue). The container image
  builds it and the host serves it.
- Package ecosystems plug into the Gateway as providers (`src/Providers`), packages built only
  on `Flock.Providers.Sdk`. npm, PyPI, NuGet, Maven and OCI are here. The host lists them in
  `ProviderCatalog`, and each gets a route at `/{ecosystem}/`.
- `agents/Flock.Agent` is the optional **flock agent**, a separate service on Microsoft Agent Framework that
  references no flock project: woken by flock's signed webhooks, it reads through flock's MCP server and adds notes,
  as its skills say, including draft risk assessments a cyber lead can start from. People still decide
  ([docs/flock-agent.md](docs/flock-agent.md)).

The database is EF Core with Postgres by default and SQL Server supported
(`Database:Provider` = `postgres` or `sqlserver`).

## Running it

```sh
docker compose up --build              # flock, Postgres, and Keycloak with test people
```

Open <http://localhost:8080> and sign in as `keeper` (super admin), `admin`, `lead` (team lead),
`cyber` (cyber lead), `dev` (developer), `reader` or `newcomer` (no role). Each person's password is the same
as their username. [docs/identity.md](docs/identity.md) explains roles and
how to connect Keycloak, Microsoft Entra ID or another OpenID Connect provider.

Point npm at the gate ([docs/npm.md](docs/npm.md) has the details, including CI):

```sh
npm config set registry http://localhost:8080/npm/
npm config set //localhost:8080/npm/:_authToken "$token"
```

Or pip ([docs/pypi.md](docs/pypi.md)), with a personal access token as the password:

```sh
pip config set global.index-url "http://__token__:$token@localhost:8080/pypi/simple/"
```

Or dotnet ([docs/nuget.md](docs/nuget.md)): add `http://localhost:8080/nuget/v3/index.json` to
`nuget.config` with the token as the source's password.

Or mvn and Gradle ([docs/maven.md](docs/maven.md)): `http://localhost:8080/maven/` as a mirror of every
repository (`mirrorOf *`), or as the only Gradle repository, with the token as the password.

From the command line:

```sh
token=$(curl -s localhost:8081/realms/flock/protocol/openid-connect/token \
  -d grant_type=password -d client_id=flock-web -d username=dev -d password=dev | jq -r .access_token)
curl -H "Authorization: Bearer $token" "localhost:8080/api/v1/status?purl=pkg:npm/left-pad@1.3.0"
```

Or run the host directly against your own database:

```sh
dotnet run --project src/Flock.Host \
  --ConnectionStrings:Flock="Host=localhost;Database=flock;Username=flock;Password=flock"
```

Set `OTEL_EXPORTER_OTLP_ENDPOINT` to send traces, metrics and logs to an
OpenTelemetry collector. Logs always go to stdout as structured JSON. Add
`-f compose.observability.yaml` for a collector, Prometheus and Grafana with flock's dashboards
([docs/operations.md](docs/operations.md#monitoring)).

In production, install it with the Helm chart in `deploy/helm/flock` ([docs/operations.md](docs/operations.md)).

## Development

flock is built test-first.

```sh
dotnet test Flock.slnx                         # all .NET tests
dotnet format Flock.slnx --verify-no-changes   # style, as CI runs it
cd web && npm ci && npm test                   # web app tests
# journey tests in a browser against the whole stack: see docs/e2e.md
npm run dev                                    # web app on :5173, API calls go to the host on :8080
```

| Test project | What it proves |
| --- | --- |
| `Flock.BuildingBlocks.Tests` | Mediator, CloudEvents envelope, package URLs |
| `Flock.Modules.<Name>.Tests` | A module's services and data layer, against SQLite |
| `Flock.Host.Tests` | The real host: routing, problem details, correlation ids |
| `Flock.ArchitectureTests` | Module isolation and layering, for every module in the catalog |
| `Flock.Host.Tests` `SignInTests` | Sign-in with Keycloak- and Entra ID-shaped tokens, and the tokens that must be refused |
| `web` (Vitest) | Navigation by role, the API client, OIDC settings, the sign-in page |
| `Flock.Providers.Npm.Tests` | The npm provider against recorded registry answers (`tests/fixtures/npm`) |
| `Flock.Modules.Gateway.Tests` | Hash verification that holds back the last bytes, integrity parsing |
| `Flock.Host.Tests` `GatewayTests` | The provider contract through the real host: approved, unapproved, quarantined, tampered, lost and upstream-down |
| `deploy/e2e/sign-in.sh` | Real sign-in against Keycloak and Postgres in containers, run by CI |
| `Flock.Modules.{Catalogue,Intake,Review}.Tests` | Decisions and their audit log, lockfile requests, whole-tree review and four eyes |
| `Flock.Host.Tests` `RequestAndReviewTests` | Sprint 3's demo: request, review and approve, then the same install passes; a rejection shows its alternative |
| `Flock.Host.Tests` `MigrationTests` | The EF Core migrations match every module's model, for Postgres and SQL Server |
| `web` (Vitest) review, requests, tokens | The review queue and its keys, sending a lockfile, tokens shown once |
| `deploy/e2e/npm-install.sh` | The real npm client: request, review, then `npm ci` through the gate with a personal token, run by CI |
| `Flock.Providers.PyPI.Tests` | The PyPI provider against recorded index answers (`tests/fixtures/pypi`): PEP 503/691, PEP 440, hashed requirements.txt |
| `Flock.Host.Tests` `PyPIGatewayTests` | The provider contract for PyPI through the real host, including a token as the Basic password |
| `Flock.Host.Tests` `WatchAndHeadCountTests` | Sprint 6's demo: a new CVE quarantines within the hour and notifies; a yanked version is a lost sheep |
| `Flock.Modules.Notifications.Tests` | Who hears what, per-person reads, repeats, webhooks and their retries |
| `deploy/e2e/pip-install.sh` | The real pip: request, review, then `pip download --require-hashes` through the gate with a personal token, run by CI |
| `Flock.Providers.NuGet.Tests` | The NuGet provider against recorded nuget.org answers (`tests/fixtures/nuget`): flat container, registrations, catalog hashes, build hooks, packages.lock.json |
| `Flock.Host.Tests` `NuGetGatewayTests` | The provider contract for NuGet through the real host, including the Basic challenge NuGet needs |
| `Flock.Host.Tests` `ProvisioningTests` | SCIM as Entra ID speaks it: people, groups as teams, deprovisioning, provisioning tokens that open nothing else |
| `Flock.Host.Tests` `TeamWorkflowTests` | Sprint 7's demo: a request is for a team, its leads decide it and its people hear; the green tier's auto-approval switched off |
| `deploy/e2e/dotnet-restore.sh` | The real dotnet CLI: request, review, then `dotnet restore` through the gate with a personal token, run by CI |
| `Flock.Providers.Oci.Tests` | The OCI provider against recorded Docker Hub answers (`tests/fixtures/oci`): digests, indexes, tags, token challenges, image lists |
| `Flock.Host.Tests` `OciGatewayTests` | The Distribution API through the real host: approved digests and their layers, tags that move, registry error codes |
| `Flock.Host.Tests` `ImageVetCheckTests` | Sprint 8's demo: an image is requested, scanned with Trivy, approved and pulled; a quarantined package shows its fix path |
| `Flock.Host.Tests` `ReplicaTests` | Two replicas on one database: decisions, tokens and the watch shared; every scheduled job held by one replica |
| `deploy/e2e/docker-pull.sh` | The real docker and Trivy: request, scan, review, then `docker pull` by digest through the gate with a personal token, run by CI |
| `deploy/kyverno/test` | `kyverno test`: the sample policy lets in only images pulled through flock by digest, run by CI |
| `Flock.Providers.Maven.Tests` | The Maven provider against recorded Maven Central answers (`tests/fixtures/maven`): every file hashed and checked against `.sha1` files and Gradle modules, metadata, lockfiles, version order |
| `Flock.Host.Tests` `MavenGatewayTests` | Sprint 9's demo: what a build downloaded is requested, hashed file by file and approved; mvn sees only approved versions, each file verified; Basic alone for mvn |
| `deploy/e2e/maven-install.sh` | The real mvn and gradle: build against Central, request what it downloaded, review, then build through the gate with a fresh cache and a personal token, run by CI |
| `Flock.Host.Tests` `InsightsTests` | Sprint 10's demo: a rejected tree shows on the dashboard, in an admin's replay of a looser rule, and in a cyber lead's audit trail |
| `Flock.Host.Tests` `ReplicaTests` (sprint 10) | The head count's result is the same on every replica; an event left by a dead replica is delivered by another |
| `helm` (CI) | `helm lint`, `helm template` and kubeconform on the chart |
| `tests/load` (k6) | The gate under load, weekly and on demand, with a soak option ([docs/load-testing.md](docs/load-testing.md)) |
| `e2e` (Playwright) | Every role's main journeys in a real browser against the whole stack, on every PR ([docs/e2e.md](docs/e2e.md)) |
| `Flock.Maintenance.Tests` | Sprint 11's demo: a simulated upstream break fails only its provider's contract and becomes one issue asking Claude for a fix; a changed hash for a published version goes to people; every provider has a canary that passes against its recorded registry |
| `Flock.Host.Tests` `EvidenceAndGroupsTests` | Sprint 12's demo: an admin registers an application that Insights reports by; a cyber lead approves the risk profile; a tampered download seals as a failed check, signed, which a collector that can read nothing else fetches and verifies |
| `nightly` (workflow) | Every provider's canary against the live registries and the real clients at their latest releases, every night; failures open issues that Claude fixes by PR ([docs/maintenance.md](docs/maintenance.md)) |

Set `FLOCK_TEST_POSTGRES` to a Postgres connection string to run the host tests against a fresh
Postgres database built by the real migrations, as CI does. See [docs/migrations.md](docs/migrations.md).

Each sprint's demo is added as a regression test and stays in the suite.

Security runs on every pull request: CodeQL (the repository's default setup), dependency review, Dependabot,
and GitHub secret scanning with push protection. Each week Claude triages the open alerts, scans for new supply-chain threats
and defences, and watches every registry for changes ([docs/maintenance.md](docs/maintenance.md),
[docs/providers.md](docs/providers.md)). Releases publish container images and the Helm
chart to GHCR, signed with cosign and with an SBOM and build provenance, and the provider SDK to
NuGet.org ([docs/releasing.md](docs/releasing.md)).

## Roadmap

| Sprint | Goal |
| --- | --- |
| 0 | Foundation: host, building blocks, pipeline, security |
| 1 | Sign-in (Keycloak, Entra ID) and the Vue 3 app shell |
| 2 | Gateway and the npm provider |
| 3 | Catalogue, Intake and Review |
| 4 | Advisories and the vet check |
| 5 | Journey tests: every role's main journeys in a real browser, on every PR |
| 6 | PyPI and the nightly head count |
| 7 | NuGet and Entra ID provisioning |
| 8 | OCI images, fix paths, and running many replicas |
| 9 | Java and Maven |
| 10 | Insights and v1.0: dashboard, rule replay, audit trail, Helm chart, Grafana, load tests, signed releases |
| 11 | Long-term maintenance: nightly live provider tests, upstream change watch, Claude auto-fix PRs, weekly security innovation scan |
| 12 | GRC 1, platform evidence: groups (applications and portfolios), daily signed and chained governance checks, the risk profile, a collector role, signed webhooks |
| 13 | GRC 2, products: release SBOMs from CI with workload identity, per-application patch-window checks, VEX per release, `flock sbom push` |
| 14 | GRC 3, frameworks and reporting |
| 15 | Agentic 1: flock opens up to agents: agent tokens, notes, the MCP server, fix-available, advisory-found and risk-expiring events |
| 16 | Agentic 2: the flock agent: a separate Agent Framework service driven by skills, on OpenAI, Anthropic or a local model |
| 17 | Agentic 3: what changed inside a version ([content diff](docs/content-diff.md)), and the agent's draft risk assessments and re-assessments that cyber leads start from; agents never decide |
| 18–19 | Agentic support continues |
| 20 | OT&E: a real-world validation run, every role and ecosystem against live registries with known-vulnerable pins ([plan](docs/ote-plan.md)) |

## License

Apache-2.0. See [LICENSE](LICENSE).
