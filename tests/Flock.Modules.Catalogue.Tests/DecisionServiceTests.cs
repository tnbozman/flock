using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Catalogue.Data;
using Flock.Modules.Catalogue.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Flock.Modules.Catalogue.Tests;

/// <summary>Recording reviewers' decisions in the fold, with the audit log.</summary>
public sealed class DecisionServiceTests : CatalogueDatabase
{
    private const string LeftPad = "sha512-XI5MPzVNApjAyhQzphX8BkmKsKUxD4LdyK24iZeQGinBN9yTQT3bFlCBy/aVx2HrNcqQGsdot8ghrjyrvMCoEA==";
    private static readonly Guid Request = Guid.Parse("7d0c1d2e-0000-4000-8000-000000000001");
    private readonly FakeEvents _events = new();

    private DecisionService Service() => new(new PackageVersionRepository(Db), _events, Clock.At(), NullLogger<DecisionService>.Instance);

    private static DecidedVersion V(string name, string version, string? integrity) => new(name, version, integrity);

    private static RecordDecision Approve(params DecidedVersion[] versions) =>
        new("npm", versions, DecisionOutcome.Approved, "keycloak:shepherd", "Shepherd", "Looks fine", null, Request);

    private static RecordDecision Reject(string? alternative, params DecidedVersion[] versions) =>
        new("npm", versions, DecisionOutcome.Rejected, "keycloak:shepherd", "Shepherd", "Unmaintained", alternative, Request);

    [Fact]
    public async Task Approving_a_tree_puts_every_version_in_the_flock_with_its_hash()
    {
        var result = await Service().RecordAsync(Approve(V("left-pad", "1.3.0", LeftPad), V("@types/node", "22.2.0", "sha512-bm6E")), CancellationToken.None);

        Assert.Equal(2, result.Value);
        await using var db = NewContext();
        var leftPad = await db.PackageVersions.SingleAsync(p => p.Name == "left-pad");
        Assert.Equal(PackageState.Approved, leftPad.State);
        Assert.Equal(LeftPad, leftPad.Integrity);
        Assert.Equal("Shepherd", leftPad.DecidedByName);
        Assert.Equal(Request, leftPad.RequestId);
    }

    [Fact]
    public async Task Every_change_is_written_to_the_audit_log()
    {
        await SeedAsync("left-pad", "1.3.0", PackageState.Rejected, reason: "Typosquat?");

        await Service().RecordAsync(Approve(V("left-pad", "1.3.0", LeftPad)), CancellationToken.None);

        await using var db = NewContext();
        var row = await db.History.SingleAsync();
        Assert.Equal((PackageState.Rejected, PackageState.Approved), (row.FromState, row.ToState));
        Assert.Equal(("keycloak:shepherd", "Shepherd", "Looks fine"), (row.ActorId, row.ActorName, row.Reason));
        Assert.Equal(LeftPad, row.Integrity);
        Assert.Equal(Request, row.RequestId);
        Assert.Equal(Clock.At().GetUtcNow(), row.At);
    }

    [Fact]
    public async Task A_decision_raises_one_event_naming_the_packages()
    {
        await Service().RecordAsync(Approve(V("left-pad", "1.3.0", LeftPad), V("left-pad", "1.2.0", LeftPad)), CancellationToken.None);

        var changed = Assert.IsType<PackageVersionsChanged>(Assert.Single(_events.Published));
        Assert.Equal(["left-pad"], changed.Names);
        Assert.Equal(Request, changed.RequestId);
    }

    [Fact]
    public async Task Approving_without_a_hash_changes_nothing()
    {
        var result = await Service().RecordAsync(Approve(V("left-pad", "1.3.0", LeftPad), V("no-hash", "1.0.0", null)), CancellationToken.None);

        Assert.Equal(CatalogueErrors.MissingHash, result.Error!.Code);
        await using var db = NewContext();
        Assert.Empty(await db.PackageVersions.ToListAsync());
        Assert.Empty(_events.Published);
    }

    [Theory]
    [InlineData(PackageState.Quarantined)]
    [InlineData(PackageState.MissingUpstream)]
    public async Task A_request_never_releases_a_penned_or_lost_version(PackageState state)
    {
        await SeedAsync("left-pad", "1.1.3", state);

        var result = await Service().RecordAsync(Approve(V("left-pad", "1.3.0", LeftPad), V("left-pad", "1.1.3", "sha512-x")), CancellationToken.None);

        Assert.Equal(CatalogueErrors.NeedsVetCheck, result.Error!.Code);
        await using var db = NewContext();
        Assert.Equal(state, (await db.PackageVersions.SingleAsync()).State);
    }

    [Fact]
    public async Task An_approved_hash_is_never_silently_replaced()
    {
        await SeedAsync("left-pad", "1.3.0", PackageState.Approved, integrity: LeftPad);

        var result = await Service().RecordAsync(Approve(V("left-pad", "1.3.0", "sha512-somethingelse")), CancellationToken.None);

        Assert.Equal(CatalogueErrors.HashConflict, result.Error!.Code);
    }

    [Fact]
    public async Task Approving_what_is_already_approved_changes_nothing_and_logs_nothing()
    {
        await SeedAsync("left-pad", "1.3.0", PackageState.Approved, integrity: LeftPad);

        var result = await Service().RecordAsync(Approve(V("left-pad", "1.3.0", LeftPad)), CancellationToken.None);

        Assert.Equal(0, result.Value);
        await using var db = NewContext();
        Assert.Empty(await db.History.ToListAsync());
        Assert.Empty(_events.Published);
    }

    [Fact]
    public async Task Rejecting_records_the_reason_and_the_alternative()
    {
        var result = await Service().RecordAsync(Reject("pkg:npm/string-pad@2.0.0", V("left-pad", "1.3.0", LeftPad)), CancellationToken.None);

        Assert.Equal(1, result.Value);
        await using var db = NewContext();
        var record = await db.PackageVersions.SingleAsync();
        Assert.Equal(PackageState.Rejected, record.State);
        Assert.Equal("Unmaintained", record.Reason);
        Assert.Equal("pkg:npm/string-pad@2.0.0", record.Alternative);
    }

    [Fact]
    public async Task Rejecting_a_tree_leaves_its_approved_versions_alone()
    {
        await SeedAsync("left-pad", "1.3.0", PackageState.Approved, integrity: LeftPad);

        var result = await Service().RecordAsync(Reject(null, V("left-pad", "1.3.0", LeftPad), V("chart-wizard", "3.2.0", "sha512-c")), CancellationToken.None);

        Assert.Equal(1, result.Value);
        await using var db = NewContext();
        Assert.Equal(PackageState.Approved, (await db.PackageVersions.SingleAsync(p => p.Name == "left-pad")).State);
        Assert.Equal(PackageState.Rejected, (await db.PackageVersions.SingleAsync(p => p.Name == "chart-wizard")).State);
    }
}
