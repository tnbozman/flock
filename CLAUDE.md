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
- Approving, rejecting and risk-assessing are human decisions made in flock under an
  SSO role. Agents never approve packages or record assessments.

## Architecture rules (enforced by `tests/Flock.ArchitectureTests`)

- Only `Flock.Host` references module projects. Modules are listed once, in `ModuleCatalog`.
- A module may reference another module's `.Contracts` project and `BuildingBlocks`, nothing else.
- Inside a module: `Controllers` call `Services`; `Services` call repositories in `Data`.
  Controllers never touch `Data` or EF Core; services never touch EF Core directly.
- Each module owns one schema, named by `IModule.Name`. No foreign keys across schemas.
- Modules never reference Npgsql or SQL Server. The host picks the provider.
- Favour composition: small interfaces registered in DI, no base-class hierarchies.
- Expected failures are returned as `Result<T>` with a stable error code, and documented in
  `docs/errors.md`. Exceptions are for the unexpected; the global handler turns them into
  problem details.
- Integration events implement `IIntegrationEvent` with a versioned type such as
  `flock.<module>.<event>.v1`, and travel in the CloudEvents envelope.
- Log with `[LoggerMessage]` source-generated methods and a stable `EventId` per module
  (Catalogue 2000–2999, Gateway 3000–3999, and so on; building blocks 1000–1999, host 9000–9999).

## Before opening a PR

```sh
dotnet format Flock.slnx --verify-no-changes
dotnet build Flock.slnx -c Release      # warnings are errors
dotnet test Flock.slnx
```

All must pass. Re-run only what failed while fixing.

## Adding a module

1. `src/Modules/<Name>/Flock.Modules.<Name>.Contracts` and `Flock.Modules.<Name>` (with
   `Controllers/`, `Services/`, `Data/`, `Integration/`), plus `tests/Flock.Modules.<Name>.Tests`.
2. Implement `IModule`; register everything in `Register`.
3. Add it to `ModuleCatalog.All`. The architecture tests pick it up automatically.

## Adding a package ecosystem (from sprint 2)

Ecosystems are providers built on `Flock.Providers.Sdk`, plugged into the Gateway. A provider
must prove, with recorded upstream fixtures: an approved version is visible and downloads with
a verified hash; an unapproved version is absent from metadata and a direct download is denied
with a reason; upstream errors surface as 502, never as an allow.
