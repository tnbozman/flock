using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Advisories.Data;
using Flock.Modules.Advisories.Services;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Intake.Contracts;
using Microsoft.Extensions.Logging.Abstractions;

namespace Flock.Modules.Advisories.Tests;

/// <summary>
/// Sprint 15: the three new events agents (and people) are woken by, each raised once. left-pad 1.1.3 is fixed in 1.2.0
/// (GHSA-f1ck-kev0-0001); @types/node 22.1.0 has a mild advisory.
/// </summary>
public sealed class WatchNoticesTests : Feeds
{
    private WatchNotices Notices() => new(
        Sender, new FixPathService(Advisories(), Sender), new AssessmentRepository(Db), new NoticeRepository(Db), Events,
        Microsoft.Extensions.Options.Options.Create(Options), Clock, NullLogger<WatchNotices>.Instance);

    [Fact]
    public async Task A_release_that_fixes_a_quarantined_version_is_announced_once()
    {
        Sender.Answer<ListQuarantinedPackages, IReadOnlyList<PackageKey>>(_ => [new("npm", "left-pad", "1.1.3")]);
        Sender.Answer<GetApprovedVersions, IReadOnlyList<ApprovedVersion>>(_ => [new("1.3.0", "sha512-x")]);
        Sender.Answer<FindUsage, IReadOnlyList<PackageUsage>>(_ => []);

        Assert.Equal(1, await Notices().RaiseFixesAsync(CancellationToken.None));
        Assert.Equal(0, await Notices().RaiseFixesAsync(CancellationToken.None));

        var fix = Assert.Single(Events.Published.OfType<FixAvailable>());
        Assert.Equal(("pkg:npm/left-pad@1.1.3", "pkg:npm/left-pad@1.3.0", FixStanding.InFlock), (fix.Purl, fix.FixPurl, fix.Standing));
        Assert.Equal(["GHSA-f1ck-kev0-0001"], fix.AdvisoryIds);
    }

    [Fact]
    public async Task Malware_has_no_fix_to_announce()
    {
        Sender.Answer<ListQuarantinedPackages, IReadOnlyList<PackageKey>>(_ => [new("npm", "left-pad", "0.0.9")]);
        Sender.Answer<FindUsage, IReadOnlyList<PackageUsage>>(_ => []);

        Assert.Equal(0, await Notices().RaiseFixesAsync(CancellationToken.None));
        Assert.Empty(Events.Published.OfType<FixAvailable>());
    }

    [Fact]
    public async Task A_mild_advisory_on_an_approved_version_is_announced_once_however_often_the_watch_scans()
    {
        Sender.Answer<ListApprovedPackages, IReadOnlyList<PackageKey>>(_ => [new("npm", "@types/node", "22.1.0")]);

        await Advisories().ScanAsync(Cyber, CancellationToken.None);
        await Advisories().ScanAsync(Cyber, CancellationToken.None);

        var found = Assert.Single(Events.Published.OfType<AdvisoryFound>());
        Assert.Equal("pkg:npm/%40types/node@22.1.0", found.Purl);
        Assert.True(found.Severity < AdvisorySeverity.High);
    }

    [Fact]
    public async Task Cyber_leads_hear_once_when_an_accepted_risk_is_about_to_run_out()
    {
        Assess("left-pad", "1.1.3", days: 10);
        Assess("is-even-shim", "1.0.0", days: 30);

        Assert.Equal(1, await Notices().RaiseExpiringAsync(CancellationToken.None));
        Assert.Equal(0, await Notices().RaiseExpiringAsync(CancellationToken.None));

        var expiring = Assert.Single(Events.Published.OfType<RiskExpiring>());
        Assert.Equal(("pkg:npm/left-pad@1.1.3", "Cy"), (expiring.Purl, expiring.AssessedBy));
        Assert.Equal(Clock.GetUtcNow().AddDays(10), expiring.Until);
    }

    private static Flock.Modules.Identity.Contracts.PersonRef Cyber => new("keycloak:cyber", "Cy");

    private void Assess(string name, string version, int days)
    {
        Db.Assessments.Add(new AssessmentRecord
        {
            Id = Guid.NewGuid(),
            Ecosystem = "npm",
            Name = name,
            Version = version,
            AdvisoryIds = "GHSA-x",
            Rationale = "Build time only.",
            AssessorId = "keycloak:cyber",
            AssessorName = "Cy",
            At = Clock.GetUtcNow(),
            ExpiresAt = Clock.GetUtcNow().AddDays(days),
        });
        Db.SaveChanges();
    }
}
