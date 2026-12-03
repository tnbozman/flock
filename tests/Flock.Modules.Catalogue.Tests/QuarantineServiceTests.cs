using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Catalogue.Data;
using Flock.Modules.Catalogue.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Flock.Modules.Catalogue.Tests;

/// <summary>Tightening is instant (quarantine); loosening needs a cyber lead's assessment, and it runs out.</summary>
public sealed class QuarantineServiceTests : CatalogueDatabase
{
    private static readonly DateTimeOffset Now = Clock.At().GetUtcNow();
    private readonly FakeEvents _events = new();
    private readonly Microsoft.Extensions.Time.Testing.FakeTimeProvider _clock = Clock.At();

    private QuarantineService Service() => new(new PackageVersionRepository(Db), _events, _clock, NullLogger<QuarantineService>.Instance);

    private static QuarantineVersions Quarantine(params string[] versions) =>
        new("npm", [.. versions.Select(v => new VersionToQuarantine("left-pad", v, $"GHSA-test affects {v}."))], "flock:advisories", "flock advisories");

    private static AcceptRisk Accept(string version, int days = 30) =>
        new(new PackageKey("npm", "left-pad", version), Now.AddDays(days), "keycloak:cyber", "Cy", "Not reachable from our code.");

    [Fact]
    public async Task Approved_versions_are_quarantined_at_once_with_an_audit_row_and_an_event()
    {
        await SeedAsync("left-pad", "1.3.0", PackageState.Approved);

        var moved = await Service().QuarantineAsync(Quarantine("1.3.0"), CancellationToken.None);

        Assert.Equal(1, moved);
        await using var db = NewContext();
        var version = await db.PackageVersions.SingleAsync();
        Assert.Equal((PackageState.Quarantined, "GHSA-test affects 1.3.0."), (version.State, version.Reason));
        Assert.Equal("sha512-x", version.Integrity);
        var row = await db.History.SingleAsync();
        Assert.Equal((PackageState.Approved, PackageState.Quarantined, "flock advisories"), (row.FromState, row.ToState, row.ActorName));
        var changed = Assert.IsType<PackageVersionsChanged>(Assert.Single(_events.Published));
        Assert.Equal("Quarantined", changed.Outcome);
    }

    [Fact]
    public async Task Only_approved_versions_move_into_quarantine()
    {
        await SeedAsync("left-pad", "1.2.0", PackageState.Rejected);
        await SeedAsync("left-pad", "1.1.0", PackageState.Quarantined, reason: "already");

        var moved = await Service().QuarantineAsync(Quarantine("1.2.0", "1.1.0", "1.0.0"), CancellationToken.None);

        Assert.Equal(0, moved);
        Assert.Empty(_events.Published);
        await using var db = NewContext();
        Assert.Equal("already", (await db.PackageVersions.SingleAsync(p => p.Version == "1.1.0")).Reason);
    }

    [Fact]
    public async Task Accepting_the_risk_of_a_quarantined_version_lets_it_back_in_until_the_date()
    {
        await SeedAsync("left-pad", "1.3.0", PackageState.Quarantined, reason: "GHSA-test");

        var result = await Service().AcceptRiskAsync(Accept("1.3.0"), CancellationToken.None);

        Assert.Equal(PackageState.Approved, result.Value);
        await using var db = NewContext();
        var version = await db.PackageVersions.SingleAsync();
        Assert.Equal((PackageState.Approved, Now.AddDays(30)), (version.State, version.RiskAcceptedUntil));
        Assert.Equal("Cy", version.DecidedByName);
        var row = await db.History.SingleAsync();
        Assert.Equal((PackageState.Quarantined, PackageState.Approved), (row.FromState, row.ToState));
        Assert.Contains("until 2027-01-02", row.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_quarantined_version_without_a_hash_cant_come_back()
    {
        await SeedAsync("left-pad", "1.3.0", PackageState.Quarantined, integrity: null);

        var result = await Service().AcceptRiskAsync(Accept("1.3.0"), CancellationToken.None);

        Assert.Equal(CatalogueErrors.MissingHash, result.Error!.Code);
    }

    [Fact]
    public async Task Versions_not_in_the_flock_are_left_to_their_request()
    {
        var result = await Service().AcceptRiskAsync(Accept("1.3.0"), CancellationToken.None);

        Assert.Equal(PackageState.Unknown, result.Value);
        await using var db = NewContext();
        Assert.Empty(await db.PackageVersions.ToListAsync());
    }

    [Fact]
    public async Task When_the_assessment_runs_out_the_gate_stops_serving_the_version()
    {
        await SeedAsync("left-pad", "1.3.0", PackageState.Quarantined);
        await Service().AcceptRiskAsync(Accept("1.3.0", days: 7), CancellationToken.None);
        var status = new PackageStatusService(new PackageVersionRepository(Db), new FakeSender(), _clock);

        Assert.Single(await status.GetApprovedVersionsAsync("npm", "left-pad", CancellationToken.None));
        Assert.Equal(Now.AddDays(7), (await status.GetStatusAsync("pkg:npm/left-pad@1.3.0", CancellationToken.None)).Value!.RiskAcceptedUntil);

        _clock.Advance(TimeSpan.FromDays(7));

        Assert.Empty(await status.GetApprovedVersionsAsync("npm", "left-pad", CancellationToken.None));
        Assert.Empty(await Service().ListApprovedAsync(null, CancellationToken.None));
        var expired = (await status.GetStatusAsync("pkg:npm/left-pad@1.3.0", CancellationToken.None)).Value!;
        Assert.Equal(PackageState.Quarantined, expired.State);
        Assert.Contains("ran out on 2026-12-10", expired.Reason, StringComparison.Ordinal);
        var state = Assert.Single(await status.GetStatesAsync([new PackageKey("npm", "left-pad", "1.3.0")], CancellationToken.None));
        Assert.Equal(PackageState.Quarantined, state.State);
    }

    [Fact]
    public async Task The_flock_is_every_approved_version_with_a_hash()
    {
        await SeedAsync("left-pad", "1.3.0", PackageState.Approved);
        await SeedAsync("left-pad", "1.2.0", PackageState.Rejected);
        await SeedAsync("left-pad", "1.1.0", PackageState.Approved, integrity: null);

        var flock = await Service().ListApprovedAsync("npm", CancellationToken.None);

        Assert.Equal([new PackageKey("npm", "left-pad", "1.3.0")], flock);
    }

    [Fact]
    public async Task An_approval_carrying_a_risk_assessment_records_when_it_runs_out()
    {
        var decisions = new DecisionService(new PackageVersionRepository(Db), _events, _clock, NullLogger<DecisionService>.Instance);

        await decisions.RecordAsync(
            new RecordDecision("npm", [new DecidedVersion("left-pad", "1.3.0", "sha512-x", Now.AddDays(90))], DecisionOutcome.Approved, "flock:policy", "flock policy", "ok", null, null),
            CancellationToken.None);

        await using var db = NewContext();
        Assert.Equal(Now.AddDays(90), (await db.PackageVersions.SingleAsync()).RiskAcceptedUntil);
    }
}
