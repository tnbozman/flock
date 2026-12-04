using System.Net;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Advisories.Data;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Identity.Contracts;
using Flock.Tests.Fixtures;

namespace Flock.Modules.Advisories.Tests;

/// <summary>Finding advisories in the recorded feeds, and failing closed when a feed can't answer.</summary>
public sealed class AdvisoryServiceTests : Feeds
{
    private static readonly PersonRef Cyber = new("keycloak:cyber", "Cy");

    private async Task<IReadOnlyList<Advisory>> Find(string name, string version)
    {
        var result = await Advisories().FindAsync("npm", [new AdvisoryQuery(name, version)], CancellationToken.None);
        Assert.True(result.IsSuccess, result.Error?.Message);
        return Assert.Single(result.Value!).Advisories;
    }

    [Fact]
    public async Task A_clean_version_has_no_advisories_and_needs_no_exploit_lookups()
    {
        Assert.Empty(await Find("left-pad", "1.3.0"));
        Assert.DoesNotContain(Upstream.Requests, r => r.Contains("epss", StringComparison.Ordinal) || r.Contains("feeds", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_known_exploited_cve_is_severe_with_its_epss_and_fix()
    {
        var advisory = Assert.Single(await Find("left-pad", "1.1.3"));

        Assert.Equal("GHSA-f1ck-kev0-0001", advisory.Id);
        Assert.Equal(["CVE-2099-0001"], advisory.Aliases);
        Assert.Equal(AdvisorySeverity.High, advisory.Severity);
        Assert.True(advisory.KnownExploited);
        Assert.Equal(0.91234, advisory.Epss);
        Assert.Equal(["1.2.0"], advisory.FixedIn);
        Assert.Equal("https://osv.dev/vulnerability/GHSA-f1ck-kev0-0001", advisory.Url);
        Assert.True(advisory.Severe);
    }

    [Fact]
    public async Task A_moderate_advisory_unlikely_to_be_exploited_isnt_severe()
    {
        var advisory = Assert.Single(await Find("@types/node", "22.1.0"));

        Assert.Equal(AdvisorySeverity.Moderate, advisory.Severity);
        Assert.False(advisory.KnownExploited);
        Assert.Equal(0.00043, advisory.Epss);
        Assert.False(advisory.Severe);
    }

    [Fact]
    public async Task A_malware_report_is_severe_whatever_else_it_says()
    {
        var advisory = Assert.Single(await Find("left-pad", "0.0.9"));

        Assert.True(advisory.Malicious);
        Assert.Equal(AdvisorySeverity.Unknown, advisory.Severity);
        Assert.True(advisory.Severe);
    }

    [Fact]
    public async Task Severity_comes_from_the_cvss_vector_when_the_database_doesnt_rate_it()
    {
        var advisory = Assert.Single(await Find("esbuild", "0.24.2"));

        Assert.Equal(AdvisorySeverity.Critical, advisory.Severity);
    }

    [Theory]
    [InlineData("/v1/querybatch")]
    [InlineData("/v1/vulns/GHSA-f1ck-kev0-0001")]
    [InlineData("/data/v1/epss")]
    [InlineData(RecordedUpstream.KevPath)]
    public async Task Any_feed_failing_fails_the_check_closed(string path)
    {
        Upstream.Status(path, HttpStatusCode.ServiceUnavailable);

        var result = await Advisories().FindAsync("npm", [new AdvisoryQuery("left-pad", "1.1.3")], CancellationToken.None);

        Assert.Equal(AdvisoryErrors.Unavailable, result.Error!.Code);
    }

    [Fact]
    public async Task An_ecosystem_osv_doesnt_cover_fails_closed()
    {
        var result = await Advisories().FindAsync("conda", [new AdvisoryQuery("numpy", "2.0.0")], CancellationToken.None);

        Assert.Equal(AdvisoryErrors.Unavailable, result.Error!.Code);
    }

    [Fact]
    public async Task The_kev_catalog_is_fetched_once_and_a_recent_copy_covers_an_outage()
    {
        await Find("left-pad", "1.1.3");
        Upstream.Status(RecordedUpstream.KevPath, HttpStatusCode.BadGateway);
        Clock.Advance(TimeSpan.FromHours(7));

        Assert.True(Assert.Single(await Find("left-pad", "1.1.3")).KnownExploited);

        Clock.Advance(TimeSpan.FromHours(48));
        var stale = await Advisories().FindAsync("npm", [new AdvisoryQuery("left-pad", "1.1.3")], CancellationToken.None);
        Assert.Equal(AdvisoryErrors.Unavailable, stale.Error!.Code);
    }

    [Fact]
    public async Task A_live_assessment_marks_the_advisory_accepted_until_it_runs_out()
    {
        Db.Assessments.Add(new AssessmentRecord
        {
            Id = Guid.NewGuid(),
            Ecosystem = "npm",
            Name = "left-pad",
            Version = "1.1.3",
            AdvisoryIds = "GHSA-f1ck-kev0-0001",
            Rationale = "Only used at build time.",
            AssessorId = "keycloak:cyber",
            AssessorName = "Cy",
            At = Clock.GetUtcNow(),
            ExpiresAt = Clock.GetUtcNow().AddDays(10),
        });
        await Db.SaveChangesAsync();

        var accepted = Assert.Single(await Find("left-pad", "1.1.3")).Accepted;
        Assert.Equal(("Cy", Clock.GetUtcNow().AddDays(10)), (accepted!.By, accepted.Until));

        Clock.Advance(TimeSpan.FromDays(10));
        Assert.Null(Assert.Single(await Find("left-pad", "1.1.3")).Accepted);
    }

    [Fact]
    public async Task Scanning_quarantines_severe_findings_at_once_and_leaves_mild_ones()
    {
        Sender.Answer<ListApprovedPackages, IReadOnlyList<PackageKey>>(_ =>
        [
            new("npm", "left-pad", "1.3.0"),
            new("npm", "left-pad", "1.1.3"),
            new("npm", "@types/node", "22.1.0"),
        ]);
        Sender.Answer<QuarantineVersions, int>(q => q.Versions.Count);

        var result = await Advisories().ScanAsync(Cyber, CancellationToken.None);

        Assert.Equal((3, 1), (result.Value!.Checked, result.Value.Quarantined));
        Assert.Equal(["pkg:npm/%40types/node@22.1.0", "pkg:npm/left-pad@1.1.3"], result.Value.Affected.Select(a => a.Purl).Order(StringComparer.Ordinal));
        var quarantine = Assert.Single(Sender.Sent.OfType<QuarantineVersions>());
        var version = Assert.Single(quarantine.Versions);
        Assert.Equal(("left-pad", "1.1.3"), (version.Name, version.Version));
        Assert.StartsWith("GHSA-f1ck-kev0-0001, known exploited, high, EPSS 91%:", version.Reason, StringComparison.Ordinal);
        Assert.EndsWith("A cyber lead can assess it in flock.", version.Reason, StringComparison.Ordinal);
        Assert.Equal("flock:advisories", quarantine.ActorId);
        Assert.IsType<FlockScanned>(Assert.Single(Events.Published.OfType<FlockScanned>()));

        // The mild one quarantines nothing; @types/node's teams hear about it once.
        var found = Assert.Single(Events.Published.OfType<AdvisoryFound>());
        Assert.Equal("pkg:npm/%40types/node@22.1.0", found.Purl);
    }

    [Fact]
    public async Task A_scan_that_cant_reach_the_feeds_quarantines_nothing_and_says_so()
    {
        Sender.Answer<ListApprovedPackages, IReadOnlyList<PackageKey>>(_ => [new("npm", "left-pad", "1.1.3")]);
        Upstream.Throws("/v1/querybatch");

        var result = await Advisories().ScanAsync(Cyber, CancellationToken.None);

        Assert.Equal(AdvisoryErrors.Unavailable, result.Error!.Code);
        Assert.Empty(Sender.Sent.OfType<QuarantineVersions>());
    }
}
