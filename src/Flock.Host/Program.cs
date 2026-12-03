using Flock.Host;

var builder = WebApplication.CreateBuilder(args);
builder.AddFlock(ModuleCatalog.All);

var app = builder.Build();
app.UseFlock(ModuleCatalog.All);
await app.MigrateModulesAsync();
await app.RunAsync();

/// <summary>Entry point, public so integration tests can host it.</summary>
public partial class Program;
