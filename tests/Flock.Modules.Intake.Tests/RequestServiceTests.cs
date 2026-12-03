using Flock.BuildingBlocks.Results;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Gateway.Contracts;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Intake.Contracts;
using Flock.Modules.Intake.Data;
using Flock.Modules.Intake.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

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
            .Answer<GetUpstreamIntegrities, Result<IReadOnlyDictionary<string, string?>>>(r => r.Name == "down"
                ? new Error(GatewayErrors.UpstreamUnavailable, "npm is down")
                : r.Versions.ToDictionary(v => v, v => _upstream.GetValueOrDefault(r.Name)?.GetValueOrDefault(v)));
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private RequestService Service() => new(new RequestRepository(_db), _sender, _events, Clock.At(), NullLogger<RequestService>.Instance);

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
        Assert.DoesNotContain(_sender.Sent.OfType<GetUpstreamIntegrities>(), r => r.Name == "left-pad");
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
}
