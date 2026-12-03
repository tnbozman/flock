using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Catalogue.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Catalogue.Tests;

/// <summary>A Catalogue schema in in-memory SQLite, fresh for each test class instance.</summary>
public abstract class CatalogueDatabase : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");

    protected CatalogueDbContext Db { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        Db = NewContext();
        await Db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await Db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    /// <summary>A second context on the same database, to read back what was committed.</summary>
    protected CatalogueDbContext NewContext() =>
        new(new DbContextOptionsBuilder<CatalogueDbContext>().UseSqlite(_connection).Options);

    protected async Task SeedAsync(string name, string version, PackageState state, string? integrity = "sha512-x", string? reason = null, string? alternative = null)
    {
        Db.PackageVersions.Add(new PackageVersionRecord
        {
            Ecosystem = "npm",
            Name = name,
            Version = version,
            State = state,
            Integrity = integrity,
            Reason = reason,
            Alternative = alternative,
            UpdatedAt = DateTimeOffset.UnixEpoch,
        });
        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();
    }
}
