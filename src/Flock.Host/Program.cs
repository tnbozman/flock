using Flock.Host;

// `--migrate-only` is a switch, not a setting: take it out before the command line becomes configuration,
// where it would swallow the argument after it as its value.
const string MigrateOnly = "--migrate-only";
var migrateOnly = args.Contains(MigrateOnly, StringComparer.Ordinal);
var builder = WebApplication.CreateBuilder([.. args.Where(a => a != MigrateOnly)]);
builder.AddFlock(ModuleCatalog.All);

var app = builder.Build();

// `--migrate-only`: apply every module's migrations and exit, for a release job or the Helm chart's
// pre-upgrade hook, while the replicas run with Database:MigrateOnStartup=false.
if (migrateOnly)
{
    await app.MigrateModulesAsync(force: true);
    return;
}

app.UseFlock(ModuleCatalog.All);
await app.MigrateModulesAsync();
await app.RunAsync();

/// <summary>Entry point, public so integration tests can host it.</summary>
public partial class Program;
