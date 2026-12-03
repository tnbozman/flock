using Flock.BuildingBlocks.Results;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Gateway.Contracts;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Intake.Contracts;
using Flock.Modules.Intake.Data;
using Flock.Modules.Intake.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Flock.Modules.Intake.Tests;

/// <summary>Turning a lockfile into a request: the full tree, diffed against the flock and checked upstream.</summary>
public sealed class RequestServiceTests : IAsyncLifetime
{
    private const string LeftPad130 = "sha512-left-pad-130";
    private const string Types = "sha512-types-node";
    private static readonly PersonRef Dev = new("keycloak:dev", "Dev");

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly FakeSender _sender = new();
    private readonly FakeEvents _events = new();
    private readonly Dictionary<(string, string), PackageState> _catalogue = [];
    private readonly Dictionary<string, Dictionary<string, string?>> _upstream = new()
    {
        ["left-pad"] = new() { ["1.3.0"] = LeftPad130, ["1.2.0"] = "sha512-left-pad-120" },
        ["@types/node"] = new() { ["22.2.0"] = Types },
    };

    private readonly Dictionary<(string, string), UpstreamVersion> _facts = [];
    private readonly Dictionary<(string, string), IReadOnlyList<Advisory>> _advisories = [];
    private bool _advisoriesDown;
    private IntakeDbContext _db = null!;

    private LockfileTree _tree = new(
        [
            new LockedVersion("left-pad", "1.3.0", LeftPad130, true, false),
            new LockedVersion("@types/node", "22.2.0", Types, true, true),
        ],
        ["forked is a git dependency"]);

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _db = new IntakeDbContext(new DbContextOptionsBuilder<IntakeDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();

        _sender
            .Answer<ReadLockfile, Result<LockfileTree>>(r => r.Content == "bad"
                ? new Error(GatewayErrors.InvalidLockfile, "Upload package-lock.json")
                : r.Ecosystem == "cargo" ? new Error(GatewayErrors.UnknownEcosystem, "no cargo") : _tree)
            .Answer<GetVersionStates, IReadOnlyList<VersionState>>(r => [.. r.Packages.Select(p =>
                new VersionState(p, _catalogue.GetValueOrDefault((p.Name, p.Version), PackageState.Unknown), "earlier reason", null, null))])
            .Answer<DescribeUpstreamVersions, Result<IReadOnlyDictionary<string, UpstreamVersion?>>>(r => r.Name == "down"
                ? new Error(GatewayErrors.UpstreamUnavailable, "npm is down")
                : r.Versions.ToDictionary(v => v, v => _upstream.GetValueOrDefault(r.Name)?.GetValueOrDefault(v) is { } hash
                    ? _facts.GetValueOrDefault((r.Name, v)) ?? new UpstreamVersion(hash, "someone", null, null, false, null, [], false, null)
                    : null))
            .Answer<FindAdvisories, Result<IReadOnlyList<VersionAdvisories>>>(r => _advisoriesDown
                ? new Error(AdvisoryErrors.Unavailable, "OSV is down")
                : r.Versions.Select(v => new VersionAdvisories(v.Name, v.Version, _advisories.GetValueOrDefault((v.Name, v.Version), []))).ToList())
            .Answer<GetApprovedVersions, IReadOnlyList<ApprovedVersion>>(r =>
                [.. _catalogue.Where(c => c.Key.Item1 == r.Name && c.Value == PackageState.Approved).Select(c => new ApprovedVersion(c.Key.Item2, "sha512-x"))]);
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private RequestService Service(params string[] trustedScopes) =>
        new(new RequestRepository(_db), _sender, _events, Clock.At(), Options.Create(new IntakeOptions { TrustedScopes = [.. trustedScopes] }), NullLogger<RequestService>.Instance);

    private static SubmitRequest Submit(string lockfile = "{}", string ecosystem = "npm") =>
        new(ecosystem, "billing-web", "Monthly revenue charts", lockfile);

    private static RequestItem Item(RequestDetail detail, string name, string version) =>
        detail.Items.Single(i => i.Name == name && i.Version == version);

    [Fact]
    public async Task A_new_tree_waits_for_review_with_every_version_listed()
    {
        var result = await Service().SubmitAsync(Submit(), Dev, CancellationToken.None);

        var detail = result.Value!;
        Assert.Equal(RequestStatus.Pending, detail.Summary.Status);
        Assert.Equal((2, 2, 0), (detail.Summary.TotalCount, detail.Summary.ToReviewCount, detail.Summary.BlockedCount));
        Assert.Equal(("keycloak:dev", "Dev"), (detail.Summary.RequestedById, detail.Summary.RequestedByName));
        Assert.Equal(ItemVerdict.New, Item(detail, "left-pad", "1.3.0").Verdict);
        Assert.Equal("pkg:npm/%40types/node@22.2.0", Item(detail, "@types/node", "22.2.0").Purl);
        Assert.Equal(["forked is a git dependency"], detail.Skipped);
    }

    [Fact]
    public async Task Submitting_raises_an_event_for_reviewers()
    {
        var detail = (await Service().SubmitAsync(Submit(), Dev, CancellationToken.None)).Value!;

        var submitted = Assert.IsType<RequestSubmitted>(Assert.Single(_events.Published));
        Assert.Equal((detail.Summary.Id, 2), (submitted.RequestId, submitted.ToReviewCount));
    }

    [Fact]
    public async Task Versions_already_in_the_flock_need_no_review()
    {
        _catalogue[("left-pad", "1.3.0")] = PackageState.Approved;

        var detail = (await Service().SubmitAsync(Submit(), Dev, CancellationToken.None)).Value!;

        Assert.Equal(ItemVerdict.InFlock, Item(detail, "left-pad", "1.3.0").Verdict);
        Assert.Equal(1, detail.Summary.ToReviewCount);
        Assert.DoesNotContain(_sender.Sent.OfType<DescribeUpstreamVersions>(), r => r.Name == "left-pad");
    }

    [Fact]
    public async Task A_tree_already_in_the_flock_is_closed_straight_away()
    {
        _catalogue[("left-pad", "1.3.0")] = PackageState.Approved;
        _catalogue[("@types/node", "22.2.0")] = PackageState.Approved;

        var detail = (await Service().SubmitAsync(Submit(), Dev, CancellationToken.None)).Value!;

        Assert.Equal(RequestStatus.AlreadyInFlock, detail.Summary.Status);
        Assert.Empty(_events.Published);
    }

    [Fact]
    public async Task A_lockfile_hash_that_upstream_does_not_serve_is_flagged()
    {
        _tree = new([new LockedVersion("left-pad", "1.3.0", "sha512-forged", true, false)], []);

        var detail = (await Service().SubmitAsync(Submit(), Dev, CancellationToken.None)).Value!;

        var item = Item(detail, "left-pad", "1.3.0");
        Assert.Equal(ItemVerdict.HashMismatch, item.Verdict);
        Assert.Equal(1, detail.Summary.BlockedCount);
        Assert.Equal(LeftPad130, item.Integrity);
    }

    [Fact]
    public async Task A_lockfile_without_a_hash_takes_upstreams()
    {
        _tree = new([new LockedVersion("left-pad", "1.3.0", null, true, false)], []);

        var item = Item((await Service().SubmitAsync(Submit(), Dev, CancellationToken.None)).Value!, "left-pad", "1.3.0");

        Assert.Equal(ItemVerdict.New, item.Verdict);
        Assert.Equal(LeftPad130, item.Integrity);
        Assert.NotNull(item.Note);
    }

    [Fact]
    public async Task A_version_upstream_does_not_have_is_missing_upstream()
    {
        _tree = new([new LockedVersion("left-pad", "9.9.9", "sha512-x", true, false)], []);

        var detail = (await Service().SubmitAsync(Submit(), Dev, CancellationToken.None)).Value!;

        Assert.Equal(ItemVerdict.MissingUpstream, Item(detail, "left-pad", "9.9.9").Verdict);
    }

    [Theory]
    [InlineData(PackageState.Quarantined, ItemVerdict.Quarantined)]
    [InlineData(PackageState.MissingUpstream, ItemVerdict.MissingUpstream)]
    [InlineData(PackageState.Rejected, ItemVerdict.PreviouslyRejected)]
    public async Task Versions_flock_already_decided_against_say_so(PackageState state, ItemVerdict verdict)
    {
        _catalogue[("left-pad", "1.3.0")] = state;

        var item = Item((await Service().SubmitAsync(Submit(), Dev, CancellationToken.None)).Value!, "left-pad", "1.3.0");

        Assert.Equal(verdict, item.Verdict);
        Assert.Contains("earlier reason", item.Note, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_upstream_failure_saves_nothing()
    {
        _tree = new([new LockedVersion("down", "1.0.0", "sha512-x", true, false)], []);

        var result = await Service().SubmitAsync(Submit(), Dev, CancellationToken.None);

        Assert.Equal(IntakeErrors.UpstreamUnavailable, result.Error!.Code);
        Assert.Empty(await _db.Requests.ToListAsync());
    }

    [Theory]
    [InlineData("bad", "npm", IntakeErrors.InvalidLockfile)]
    [InlineData("{}", "cargo", IntakeErrors.UnknownEcosystem)]
    public async Task A_lockfile_flock_cannot_read_is_an_expected_error(string lockfile, string ecosystem, string code)
    {
        var result = await Service().SubmitAsync(Submit(lockfile, ecosystem), Dev, CancellationToken.None);

        Assert.Equal(code, result.Error!.Code);
    }

    [Fact]
    public async Task A_lockfile_with_no_registry_packages_is_refused()
    {
        _tree = new([], ["only a git dependency"]);

        var result = await Service().SubmitAsync(Submit(), Dev, CancellationToken.None);

        Assert.Equal(IntakeErrors.InvalidRequest, result.Error!.Code);
    }

    [Theory]
    [InlineData("", "why", "{}")]
    [InlineData("web", "", "{}")]
    [InlineData("web", "why", "")]
    public async Task A_request_needs_a_project_a_reason_and_a_lockfile(string project, string justification, string lockfile)
    {
        var result = await Service().SubmitAsync(new SubmitRequest("npm", project, justification, lockfile), Dev, CancellationToken.None);

        Assert.Equal(IntakeErrors.InvalidRequest, result.Error!.Code);
    }

    [Fact]
    public async Task A_request_is_closed_exactly_once()
    {
        var id = (await Service().SubmitAsync(Submit(), Dev, CancellationToken.None)).Value!.Summary.Id;

        var first = await Service().CloseAsync(new CloseRequest(id, RequestStatus.Approved, "keycloak:shepherd", "Shepherd", "ok"), CancellationToken.None);
        var second = await Service().CloseAsync(new CloseRequest(id, RequestStatus.Rejected, "keycloak:other", "Other", "no"), CancellationToken.None);

        Assert.Equal(RequestStatus.Approved, first.Value!.Summary.Status);
        Assert.Equal("Shepherd", first.Value.DecidedByName);
        Assert.Equal(IntakeErrors.NotPending, second.Error!.Code);
    }

    [Fact]
    public async Task A_pending_request_is_found_by_a_version_it_asks_for()
    {
        _catalogue[("left-pad", "1.3.0")] = PackageState.Approved;
        var id = (await Service().SubmitAsync(Submit(), Dev, CancellationToken.None)).Value!.Summary.Id;

        Assert.Equal(id, await Service().FindPendingAsync(new FindPendingRequest("npm", "@types/node", "22.2.0"), CancellationToken.None));
        Assert.Null(await Service().FindPendingAsync(new FindPendingRequest("npm", "left-pad", "1.3.0"), CancellationToken.None));
    }

    private static readonly Advisory Kev = new("GHSA-kev", ["CVE-2099-1"], "Bad", AdvisorySeverity.High, false, true, 0.9, ["1.4.0"], "https://osv.dev/vulnerability/GHSA-kev");

    private void LeftPadOnly() => _tree = new([new LockedVersion("left-pad", "1.3.0", LeftPad130, true, false)], []);

    [Fact]
    public async Task Every_version_to_review_carries_its_evidence_lane_and_tier()
    {
        _catalogue[("left-pad", "1.2.0")] = PackageState.Approved;
        _facts[("@types/node", "22.2.0")] = new UpstreamVersion(Types, "types", "22.1.0", "types", false, null, ["postinstall: node x.js"], true, null);

        var detail = (await Service().SubmitAsync(Submit(), Dev, CancellationToken.None)).Value!;

        var leftPad = Item(detail, "left-pad", "1.3.0").Evidence!;
        Assert.Equal((Tier.Green, Lane.SameLineage), (leftPad.Tier, leftPad.Lane));
        var types = Item(detail, "@types/node", "22.2.0").Evidence!;
        Assert.Equal((Tier.Amber, Lane.NewPackage), (types.Tier, types.Lane));
        Assert.Contains(types.Signals, s => s.Code == "install-scripts");
        Assert.True(types.HasProvenance);
        Assert.Equal((Tier.Amber, 0), (detail.Summary.Tier, detail.Summary.NeedsAssessmentCount));
        Assert.Equal(Tier.Amber, Assert.IsType<RequestSubmitted>(Assert.Single(_events.Published)).Tier);
    }

    [Fact]
    public async Task A_known_exploited_advisory_makes_the_request_red_and_counts_it_for_assessment()
    {
        LeftPadOnly();
        _advisories[("left-pad", "1.3.0")] = [Kev];

        var detail = (await Service().SubmitAsync(Submit(), Dev, CancellationToken.None)).Value!;

        Assert.Equal((Tier.Red, 1), (detail.Summary.Tier, detail.Summary.NeedsAssessmentCount));
        var advisory = Assert.Single(Item(detail, "left-pad", "1.3.0").Evidence!.Advisories);
        Assert.True(advisory.KnownExploited && advisory.Severe);
    }

    [Fact]
    public async Task Without_advisories_nothing_is_saved()
    {
        _advisoriesDown = true;

        var result = await Service().SubmitAsync(Submit(), Dev, CancellationToken.None);

        Assert.Equal(IntakeErrors.UpstreamUnavailable, result.Error!.Code);
        Assert.Empty(await _db.Requests.ToListAsync());
    }

    [Fact]
    public async Task Trusted_scopes_come_from_settings()
    {
        _tree = new([new LockedVersion("@types/node", "22.2.0", Types, true, true)], []);

        var detail = (await Service("@types").SubmitAsync(Submit(), Dev, CancellationToken.None)).Value!;

        Assert.Equal(Lane.TrustedScope, Item(detail, "@types/node", "22.2.0").Evidence!.Lane);
        Assert.Equal(Tier.Green, detail.Summary.Tier);
    }

    [Fact]
    public async Task An_accepted_risk_re_tiers_the_pending_requests_holding_that_version()
    {
        LeftPadOnly();
        _catalogue[("left-pad", "1.2.0")] = PackageState.Approved;
        _advisories[("left-pad", "1.3.0")] = [Kev];
        var id = (await Service().SubmitAsync(Submit(), Dev, CancellationToken.None)).Value!.Summary.Id;
        var until = Clock.At().GetUtcNow().AddDays(30);
        _advisories[("left-pad", "1.3.0")] = [Kev with { Accepted = new RiskAcceptance(Guid.NewGuid(), "Cy", until) }];

        var count = await Service().ReassessAsync(new RiskAccepted(Guid.NewGuid(), "npm", "left-pad", "1.3.0", ["GHSA-kev"], until, "Cy"), CancellationToken.None);

        Assert.Equal(1, count);
        var detail = (await Service().GetAsync(id, CancellationToken.None))!;
        Assert.Equal((Tier.Green, 0), (detail.Summary.Tier, detail.Summary.NeedsAssessmentCount));
        Assert.Equal(until, Assert.Single(Item(detail, "left-pad", "1.3.0").Evidence!.Advisories).AcceptedUntil);
        var reassessed = Assert.IsType<RequestReassessed>(_events.Published[^1]);
        Assert.Equal((id, Tier.Green), (reassessed.RequestId, reassessed.Tier));
    }

    [Fact]
    public async Task A_quarantined_version_released_by_an_assessment_unblocks_its_requests()
    {
        _catalogue[("left-pad", "1.3.0")] = PackageState.Quarantined;
        var id = (await Service().SubmitAsync(Submit(), Dev, CancellationToken.None)).Value!.Summary.Id;
        _catalogue[("left-pad", "1.3.0")] = PackageState.Approved;

        await Service().ReassessAsync(new RiskAccepted(Guid.NewGuid(), "npm", "left-pad", "1.3.0", ["GHSA-kev"], DateTimeOffset.MaxValue, "Cy"), CancellationToken.None);

        var detail = (await Service().GetAsync(id, CancellationToken.None))!;
        Assert.Equal(ItemVerdict.InFlock, Item(detail, "left-pad", "1.3.0").Verdict);
        Assert.Equal(0, detail.Summary.BlockedCount);
    }
}
