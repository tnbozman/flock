# Working on flock

This repo is built and maintained mostly by coding agents. These rules keep it safe.

## Ground rules

- Work only through pull requests. Never push to `main`.
- **Test first.** Write the failing test, then the code. Every sprint demo becomes a
  regression test that stays in the suite.
- **The gate fails closed.** If policy can't be loaded or evaluated, deny. Never add
  a code path that serves a package without a decision.
- **No cache, ever.** Never store package bytes. A package deleted or yanked upstream
  can't be patched, so it must leave the supply chain, not live on in a cache.
- Every download is verified against the hash recorded at approval.
- **Deny by default.** Every endpoint needs a signed-in person unless it says `[AllowAnonymous]`,
  and module endpoints name a policy from `FlockPolicies` (in `Flock.Modules.Identity.Contracts`).
  Never weaken token validation, and never grant a role from anything the provider didn't send.
- Approving, rejecting and risk-assessing are human decisions made in flock under an
  SSO role. Agents never approve packages or record assessments. Agent tokens (`flock_agent` claim) carry
  scopes, never roles: a new policy refuses them unless `FlockPolicies.AgentScopesFor` names it, and only
  advisory policies (read, request, note) may go there (`AgentPolicyTests`).

## Architecture rules (enforced by `tests/Flock.ArchitectureTests`)

- Only `Flock.Host` (and the migration projects in `src/Migrations`) reference module projects.
  Modules are listed once, in `ModuleCatalog`.
- A module may reference another module's `.Contracts` project and `BuildingBlocks`, nothing else.
  The Gateway also references `Flock.Providers.Sdk`, never a particular provider.
- Providers (`src/Providers/Flock.Providers.<Ecosystem>`) are packages built only on
  `Flock.Providers.Sdk`: no modules, no building blocks. The host lists them in `ProviderCatalog`.
- Inside a module: `Controllers` call `Services`; `Services` call repositories in `Data`.
  Controllers never touch `Data` or EF Core; services never touch EF Core directly.
- Each module owns one schema, named by `IModule.Name`. No foreign keys across schemas.
- Modules never reference Npgsql or SQL Server. The host picks the provider.
- A model change needs a migration for both Postgres and SQL Server (see `docs/migrations.md`);
  `MigrationTests` fails without them.
- Favour composition: small interfaces registered in DI, no base-class hierarchies.
- Expected failures are returned as `Result<T>` with a stable error code, and documented in
  `docs/errors.md`. Exceptions are for the unexpected; the global handler turns them into
  problem details.
- Integration events implement `IIntegrationEvent` with a versioned type such as
  `flock.<module>.<event>.v1`, and travel in the CloudEvents envelope.
- Log with `[LoggerMessage]` source-generated methods and a stable `EventId` per module
  (Catalogue 2000–2999, Gateway 3000–3999, Identity 4000–4999, Intake 5000–5999, Review 6000–6999,
  Advisories 7000–7999, Notifications 8000–8999, Insights 10000–10999, Agents 11000–11999, Assurance 12000–12999; building blocks 1000–1999,
  host 9000–9999, the flock agent 13000–13999).
- Events go through the outbox, so a handler can see an event twice: make every
  `IIntegrationEventHandler` idempotent.

## Before opening a PR

```sh
dotnet format Flock.slnx --verify-no-changes
dotnet build Flock.slnx -c Release      # warnings are errors
dotnet test Flock.slnx
(cd web && npm ci && npm run typecheck && npm test && npm run build)   # when web/ changed
(cd e2e && npm ci && npm run typecheck)                                 # when e2e/ changed
```

The journey tests (`e2e/`) need the whole stack, so CI runs them (the `journeys` job). Run them
locally with Docker as `docs/e2e.md` describes when you change a screen or a journey.

All must pass. Re-run only what failed while fixing.

## Adding a module

1. `src/Modules/<Name>/Flock.Modules.<Name>.Contracts` and `Flock.Modules.<Name>` (with
   `Controllers/`, `Services/`, `Data/`, `Integration/`), plus `tests/Flock.Modules.<Name>.Tests`.
2. Implement `IModule`; register everything in `Register`.
3. Add it to `ModuleCatalog.All`. The architecture tests pick it up automatically.

## The web app (`web/`)

Vue 3, TypeScript, Tailwind CSS and PrimeVue 4 (styled mode, Aura preset). PrimeVue 5 and
PrimeIcons 8 aren't MIT-licensed, so stay on PrimeVue 4 and PrimeIcons 7. Pin exact versions and
prefer releases at least two weeks old. Tests are Vitest with `@vue/test-utils`. The host serves
the built app from `wwwroot` with a strict Content-Security-Policy, so no inline scripts.

## Journey tests (`e2e/`)

Playwright against the whole stack, one test per thing a role comes to flock to do (`docs/e2e.md`).
A sprint's demo becomes a journey as well as an API-level regression test. Drive screens only
through page objects in `e2e/pages`; find elements by role and name, else by `data-test` ids, never
by CSS class. Seed with `seed`/`upstream` using unique names, so tests stay parallel and isolated.
No `waitForTimeout`, no retrying a flaky journey into green. A screen change that breaks a journey
updates its page object in the same PR. Test-only settings go in `compose.e2e.yaml`, never in the
host's defaults.

## Adding a package ecosystem

Ecosystems are providers built on `Flock.Providers.Sdk`, plugged into the Gateway through
`ProviderCatalog` in the host (see `Flock.Providers.Npm`). Record upstream answers under
`tests/fixtures/<ecosystem>/` and play them back with `RecordedUpstream`. A provider must prove, with recorded upstream fixtures: an approved version is visible and downloads with
a verified hash; an unapproved version is absent from metadata and a direct download is denied
with a reason; upstream errors surface as 502, never as an allow.

## The flock agent (`agents/Flock.Agent`, `docs/flock-agent.md`)

A separate service, not part of flock: it references no flock project (`IndependenceTests`) and reaches flock only
through MCP with an agent token and signed webhooks. It acts only on events whose signature verifies, gives a model
only the read-only flock tools a skill lists, writes the one note itself, and never registers a skill script runner.
Its base skills (`agents/Flock.Agent/skills`) are reviewed here; organisations override them with a mounted folder.
Tests never call a real model: use `ScriptedModel`. A skill change gets an eval case in `agents/Flock.Agent/evals`.

## Maintenance automation (`docs/maintenance.md`)

GitHub Actions runs the nightly live checks and files issues, with no AI and no Claude credential (never add
one). Claude's fixes, weekly security triage, innovation scan and upstream watch run from the owner's scheduled
task in Claude cloud, with the prompts in `.github/claude/` (`scheduled.md` is the entry point). Those prompts
are held to this file. Claude's PRs are reviewed and merged by a person; automation never merges, approves, dismisses alerts or fixes a
changed hash of a published version. A new provider needs a canary in `tools/Flock.Maintenance` and a
section in `docs/providers.md` (`Flock.Maintenance.Tests` fails without them).
