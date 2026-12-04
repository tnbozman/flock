# Database migrations

Each module owns one schema and its own EF Core migrations, kept outside the modules so they
never reference a database provider:

| Project | Provider |
| --- | --- |
| `src/Migrations/Flock.Migrations.Postgres` | Npgsql (PostgreSQL) |
| `src/Migrations/Flock.Migrations.SqlServer` | SQL Server |

Each holds one folder per module (`Advisories/`, `Agents/`, `Assurance/`, `Catalogue/`, `Events/` for the event outbox, `Identity/`, `Insights/`, `Intake/`, `Notifications/`, `Review/`), and every
module keeps its migration history in its own schema (`<schema>.__ef_migrations`).

The host applies pending migrations at start-up. Set `Database:MigrateOnStartup=false` to apply
them some other way: `flock --migrate-only` (the host's own image, which the Helm chart runs as a
pre-install and pre-upgrade job) applies every module's migrations and exits, or use
`dotnet ef migrations bundle` in a release job.

## Changing a model

Add the migration for **both** providers, then format:

```sh
dotnet tool restore
for p in Postgres SqlServer; do
  dotnet ef migrations add <Name> \
    --project src/Migrations/Flock.Migrations.$p \
    --context <Module>DbContext --output-dir <Module>
done
dotnet format Flock.slnx
```

`MigrationTests` in `Flock.Host.Tests` fails if any module's model has changes no migration
covers, for either provider. With `FLOCK_TEST_POSTGRES` set to a connection string, the host
tests build a fresh Postgres database from the migrations and run against it, as CI does.

## Databases from before sprint 3

Sprints 1 and 2 created tables directly, without migrations. Those databases held only test data;
drop and recreate them (`docker compose down -v` for the compose stack).
