using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Catalogue.Data;
using Flock.Modules.Catalogue.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Flock.Modules.Catalogue.Tests;

public sealed class PackageStatusServiceTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private CatalogueDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _db = new CatalogueDbContext(new DbContextOptionsBuilder<CatalogueDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private PackageStatusService Service() => new(new PackageVersionRepository(_db));

    [Fact]
    public async Task Unknown_versions_are_reported_as_unknown()
    {
        var result = await Service().GetStatusAsync("pkg:npm/left-pad@1.3.0", CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(PackageState.Unknown, result.Value!.State);
    }

    [Fact]
    public async Task Known_versions_report_their_state_and_reason()
    {
        _db.PackageVersions.Add(new PackageVersionRecord
        {
            Ecosystem = "npm",
            Name = "@types/node",
            Version = "22.0.0",
            State = PackageState.Quarantined,
            Reason = "GHSA-xxxx affects this version.",
            UpdatedAt = DateTimeOffset.UnixEpoch,
        });
        await _db.SaveChangesAsync();

        var result = await Service().GetStatusAsync("pkg:npm/%40types/node@22.0.0", CancellationToken.None);

        Assert.Equal(PackageState.Quarantined, result.Value!.State);
        Assert.Equal("GHSA-xxxx affects this version.", result.Value.Reason);
    }

    [Theory]
    [InlineData("left-pad")]
    [InlineData("pkg:npm/left-pad")]
    public async Task Malformed_or_versionless_purls_are_an_expected_error(string purl)
    {
        var result = await Service().GetStatusAsync(purl, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("catalogue.invalid-purl", result.Error!.Code);
    }
}
