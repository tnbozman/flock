using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Catalogue.Data;
using Flock.Modules.Catalogue.Integration;
using Flock.Modules.Catalogue.Services;
using Flock.Modules.Gateway.Contracts;
using Flock.BuildingBlocks.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Flock.Modules.Catalogue.Tests;

/// <summary>Sprint 6: a version deleted or yanked upstream is a lost sheep and leaves the flock, because flock keeps no copy.</summary>
public sealed class LostSheepTests : CatalogueDatabase
{
    private readonly FakeEvents _events = new();
    private readonly FakeTimeProvider _clock = Clock.At();

    private QuarantineService Service() => new(new PackageVersionRepository(Db), _events, _clock, NullLogger<QuarantineService>.Instance);

    private Task Notice(string purl, string noticedBy = "the gate") =>
        new MarkLostOnUpstreamMissing(Service()).HandleAsync(
            CloudEvent<UpstreamMissing>.Create("/flock/gateway", new UpstreamMissing(purl) { NoticedBy = noticedBy }, "c1", _clock), CancellationToken.None);

    [Fact]
    public async Task An_approved_version_gone_upstream_leaves_the_flock_with_an_audit_row()
    {
        await SeedAsync("left-pad", "1.3.0", PackageState.Approved);

        await Notice("pkg:npm/left-pad@1.3.0", "the nightly head count");

        await using var db = NewContext();
        var version = await db.PackageVersions.SingleAsync();
        Assert.Equal(PackageState.MissingUpstream, version.State);
        Assert.Contains("the nightly head count", version.Reason, StringComparison.Ordinal);
        Assert.Equal("sha512-x", version.Integrity);
        var row = await db.History.SingleAsync();
        Assert.Equal((PackageState.Approved, PackageState.MissingUpstream), (row.FromState, row.ToState));
        var changed = Assert.IsType<PackageVersionsChanged>(Assert.Single(_events.Published));
        Assert.Equal("MissingUpstream", changed.Outcome);
        Assert.Equal(["pkg:npm/left-pad@1.3.0"], changed.Purls);
    }

    [Fact]
    public async Task A_quarantined_version_gone_upstream_is_lost_too()
    {
        await SeedAsync("left-pad", "1.1.3", PackageState.Quarantined, reason: "GHSA-test");

        await Notice("pkg:npm/left-pad@1.1.3");

        await using var db = NewContext();
        Assert.Equal(PackageState.MissingUpstream, (await db.PackageVersions.SingleAsync()).State);
    }

    [Fact]
    public async Task Noticing_twice_changes_nothing_more()
    {
        await SeedAsync("left-pad", "1.3.0", PackageState.Approved);

        await Notice("pkg:npm/left-pad@1.3.0");
        await Notice("pkg:npm/left-pad@1.3.0");

        await using var db = NewContext();
        Assert.Single(await db.History.ToListAsync());
        Assert.Single(_events.Published);
    }

    [Fact]
    public async Task Versions_the_flock_never_held_are_left_alone()
    {
        await SeedAsync("left-pad", "1.2.0", PackageState.Rejected);

        await Notice("pkg:npm/left-pad@1.2.0");
        await Notice("pkg:npm/left-pad@9.9.9");
        await Notice("not a purl");

        await using var db = NewContext();
        Assert.Equal(PackageState.Rejected, (await db.PackageVersions.SingleAsync()).State);
        Assert.Empty(_events.Published);
    }
}
