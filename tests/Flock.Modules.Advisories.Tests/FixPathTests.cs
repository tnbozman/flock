using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Advisories.Services;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Intake.Contracts;

namespace Flock.Modules.Advisories.Tests;

/// <summary>
/// Sprint 8: fix paths, against the recorded OSV. left-pad 1.1.3 has GHSA-f1ck-kev0-0001 (fixed in 1.2.0),
/// left-pad 0.0.9 is malware (MAL-2099-0003), and nothing fixes is-even-shim 1.0.0's GHSA-f1ck-nofx-0005 yet.
/// </summary>
public sealed class FixPathTests : Feeds
{
    private FixPathService FixPaths() => new(Advisories(), Sender);

    private void InFlock(params string[] versions) =>
        Sender.Answer<GetApprovedVersions, IReadOnlyList<ApprovedVersion>>(_ => [.. versions.Select(v => new ApprovedVersion(v, "sha512-x"))]);

    private void State(PackageState state) =>
        Sender.Answer<GetVersionStates, IReadOnlyList<VersionState>>(r => [.. r.Packages.Select(p => new VersionState(p, state, null, null, null))]);

    private void Used(params PackageUsage[] usage) =>
        Sender.Answer<FindUsage, IReadOnlyList<PackageUsage>>(_ => usage);

    [Fact]
    public async Task The_lowest_fixed_version_already_in_the_flock_is_the_way_out()
    {
        InFlock("1.1.3", "1.3.0", "2.0.0");
        Used(new PackageUsage("billing-web", "Payments", Direct: true, Development: false));

        var path = (await FixPaths().GetAsync("pkg:npm/left-pad@1.1.3", CancellationToken.None)).Value!;

        Assert.Equal(FixKind.Upgrade, path.Kind);
        Assert.Equal("pkg:npm/left-pad@1.3.0", path.Target);
        Assert.Equal(FixStanding.InFlock, path.Standing);
        Assert.Equal("npm install left-pad@1.3.0", path.Command);
        Assert.Equal(Reachability.Direct, path.Reachability);
        Assert.Equal("billing-web depends on it directly and ships it.", path.ReachabilityNote);
        Assert.Equal(new FixedAdvisory("GHSA-f1ck-kev0-0001", true, "1.2.0", []), Assert.Single(path.Advisories));
    }

    [Fact]
    public async Task A_maven_artifact_is_looked_up_by_its_osv_name_and_upgraded_with_maven()
    {
        InFlock("2.0.9", "2.0.16");
        Used(new PackageUsage("billing-api", "Payments", Direct: true, Development: false));

        var path = (await FixPaths().GetAsync("pkg:maven/org.slf4j/slf4j-api@2.0.9", CancellationToken.None)).Value!;

        Assert.Equal(FixKind.Upgrade, path.Kind);
        Assert.Equal("pkg:maven/org.slf4j/slf4j-api@2.0.16", path.Target);
        Assert.Equal("mvn versions:use-dep-version -Dincludes=org.slf4j:slf4j-api -DdepVersion=2.0.16 -DforceVersion=true", path.Command);
        Assert.Equal(new FixedAdvisory("GHSA-f1ck-mvn0-0006", false, "2.0.16", []), Assert.Single(path.Advisories));
    }

    [Fact]
    public async Task A_fixed_version_nobody_has_asked_for_is_named_with_the_next_step()
    {
        InFlock("1.1.3");
        State(PackageState.Unknown);
        Used(new PackageUsage("tools", null, Direct: true, Development: true));

        var path = (await FixPaths().GetAsync("pkg:npm/left-pad@1.1.3", CancellationToken.None)).Value!;

        Assert.Equal(FixStanding.NotRequested, path.Standing);
        Assert.Equal("pkg:npm/left-pad@1.2.0", path.Target);
        Assert.Contains("ask for it first", path.Summary, StringComparison.Ordinal);
        Assert.Equal(Reachability.DevelopmentOnly, path.Reachability);
        Assert.Equal("npm install --save-dev left-pad@1.2.0", path.Command);
    }

    [Fact]
    public async Task A_fixed_version_waiting_for_review_says_so()
    {
        InFlock();
        State(PackageState.Unknown);
        Sender.Answer<FindPendingRequest, Guid?>(_ => Guid.NewGuid());

        var path = (await FixPaths().GetAsync("pkg:npm/left-pad@1.1.3", CancellationToken.None)).Value!;

        Assert.Equal(FixStanding.Requested, path.Standing);
        Assert.Equal(Reachability.Unknown, path.Reachability);
    }

    [Fact]
    public async Task A_fixed_version_that_is_blocked_itself_offers_no_command()
    {
        InFlock();
        State(PackageState.Quarantined);

        var path = (await FixPaths().GetAsync("pkg:npm/left-pad@1.1.3", CancellationToken.None)).Value!;

        Assert.Equal(FixStanding.Blocked, path.Standing);
        Assert.Null(path.Command);
        Assert.Contains("quarantined too", path.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Malware_is_removed_not_upgraded()
    {
        var path = (await FixPaths().GetAsync("pkg:npm/left-pad@0.0.9", CancellationToken.None)).Value!;

        Assert.Equal(FixKind.Remove, path.Kind);
        Assert.Equal("npm uninstall left-pad", path.Command);
        Assert.Contains("No version of it is safe", path.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_advisory_nothing_fixes_yet_says_so()
    {
        var path = (await FixPaths().GetAsync("pkg:npm/is-even-shim@1.0.0", CancellationToken.None)).Value!;

        Assert.Equal(FixKind.NoFixYet, path.Kind);
        Assert.Contains("GHSA-f1ck-nofx-0005", path.Summary, StringComparison.Ordinal);
        Assert.Null(path.Command);
    }

    [Fact]
    public async Task A_clean_version_has_nothing_to_fix()
    {
        var path = (await FixPaths().GetAsync("pkg:npm/left-pad@1.3.0", CancellationToken.None)).Value!;

        Assert.Equal(FixKind.NothingToFix, path.Kind);
    }

    [Fact]
    public async Task A_bad_purl_is_an_error()
    {
        var result = await FixPaths().GetAsync("left-pad", CancellationToken.None);

        Assert.Equal(AdvisoryErrors.InvalidPurl, result.Error!.Code);
    }
}
