using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Catalogue.Data;
using Flock.Modules.Catalogue.Services;
using Flock.Modules.Intake.Contracts;

namespace Flock.Modules.Catalogue.Tests;

public sealed class PackageStatusServiceTests : CatalogueDatabase
{
    private readonly FakeSender _sender = new();

    private PackageStatusService Service() => new(new PackageVersionRepository(Db), _sender, Clock.At());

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
        Db.PackageVersions.Add(new PackageVersionRecord
        {
            Ecosystem = "npm",
            Name = "@types/node",
            Version = "22.0.0",
            State = PackageState.Quarantined,
            Reason = "GHSA-xxxx affects this version.",
            UpdatedAt = DateTimeOffset.UnixEpoch,
        });
        await Db.SaveChangesAsync();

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

    [Fact]
    public async Task Only_approved_versions_with_a_recorded_hash_may_be_installed()
    {
        PackageVersionRecord Version(string version, PackageState state, string? integrity = "sha512-x") => new()
        {
            Ecosystem = "npm",
            Name = "left-pad",
            Version = version,
            State = state,
            Integrity = integrity,
            UpdatedAt = DateTimeOffset.UnixEpoch,
        };
        Db.PackageVersions.AddRange(
            Version("1.3.0", PackageState.Approved),
            Version("1.2.0", PackageState.Approved),
            Version("1.1.0", PackageState.Approved, integrity: null),
            Version("1.1.3", PackageState.Quarantined),
            Version("1.0.0", PackageState.MissingUpstream),
            Version("0.0.1", PackageState.Rejected));
        await Db.SaveChangesAsync();

        var approved = await Service().GetApprovedVersionsAsync("npm", "left-pad", CancellationToken.None);

        Assert.Equal(["1.2.0", "1.3.0"], approved.Select(v => v.Version));
        Assert.Empty(await Service().GetApprovedVersionsAsync("npm", "right-pad", CancellationToken.None));
    }

    [Fact]
    public async Task A_rejection_offers_its_alternative_first_then_approved_versions_newest_first()
    {
        await SeedAsync("left-pad", "1.1.0", PackageState.Approved);
        await SeedAsync("left-pad", "1.10.0", PackageState.Approved);
        await SeedAsync("left-pad", "1.9.0", PackageState.Approved, integrity: null);
        await SeedAsync("left-pad", "2.0.0", PackageState.Rejected, reason: "Breaks IE11", alternative: "pkg:npm/string.prototype.padstart@3.1.6");

        var status = (await Service().GetStatusAsync("pkg:npm/left-pad@2.0.0", CancellationToken.None)).Value!;

        Assert.Equal(PackageState.Rejected, status.State);
        Assert.Equal("Breaks IE11", status.Reason);
        Assert.Equal(["pkg:npm/string.prototype.padstart@3.1.6", "pkg:npm/left-pad@1.10.0", "pkg:npm/left-pad@1.1.0"], status.Alternatives);
    }

    [Fact]
    public async Task Newer_versions_that_cannot_be_installed_are_shown_as_held_back()
    {
        await SeedAsync("left-pad", "1.3.0", PackageState.Approved);
        await SeedAsync("left-pad", "1.4.0", PackageState.Quarantined);
        await SeedAsync("left-pad", "1.10.0", PackageState.Rejected);
        await SeedAsync("left-pad", "1.12.0", PackageState.Approved);
        await SeedAsync("left-pad", "1.0.0", PackageState.Rejected);

        var status = (await Service().GetStatusAsync("pkg:npm/left-pad@1.3.0", CancellationToken.None)).Value!;

        Assert.Equal([new HeldBackVersion("1.10.0", PackageState.Rejected), new HeldBackVersion("1.4.0", PackageState.Quarantined)], status.NewerVersionsHeldBack);
    }

    [Fact]
    public async Task An_open_request_for_the_version_is_shown()
    {
        var request = Guid.NewGuid();
        _sender.Answer<FindPendingRequest, Guid?>(r => r is { Ecosystem: "npm", Name: "chart-wizard", Version: "3.2.0" } ? request : null);

        var status = (await Service().GetStatusAsync("pkg:npm/chart-wizard@3.2.0", CancellationToken.None)).Value!;

        Assert.Equal(PackageState.Unknown, status.State);
        Assert.Equal(request, status.PendingRequestId);
    }

    [Fact]
    public async Task Who_decided_and_when_is_shown()
    {
        Db.PackageVersions.Add(new PackageVersionRecord
        {
            Ecosystem = "npm",
            Name = "left-pad",
            Version = "1.3.0",
            State = PackageState.Approved,
            DecidedByName = "Shepherd",
            DecidedById = "keycloak:shepherd",
            RequestId = Guid.Empty,
            UpdatedAt = new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero),
        });
        await Db.SaveChangesAsync();

        var status = (await Service().GetStatusAsync("pkg:npm/left-pad@1.3.0", CancellationToken.None)).Value!;

        Assert.Equal(new DecisionInfo("Shepherd", new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero), Guid.Empty), status.Decision);
    }
}
