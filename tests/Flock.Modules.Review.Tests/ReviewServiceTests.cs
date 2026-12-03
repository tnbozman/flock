using Flock.BuildingBlocks.Results;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Intake.Contracts;
using Flock.Modules.Review.Contracts;
using Flock.Modules.Review.Data;
using Flock.Modules.Review.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Flock.Modules.Review.Tests;

/// <summary>Reviewers approve or reject a request's whole tree. People decide; flock records it.</summary>
public sealed class ReviewServiceTests : IAsyncLifetime
{
    private static readonly Guid Id = Guid.Parse("7d0c1d2e-0000-4000-8000-000000000001");
    private static readonly PersonRef Shepherd = new("keycloak:shepherd", "Shepherd");
    private static readonly PersonRef Dev = new("keycloak:dev", "Dev");

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly FakeSender _sender = new();
    private readonly FakeEvents _events = new();
    private ReviewDbContext _db = null!;
    private RequestStatus _status = RequestStatus.Pending;
    private int _blocked;
    private Result<int> _catalogue = 1;
    private bool _reopened;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _db = new ReviewDbContext(new DbContextOptionsBuilder<ReviewDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();

        _sender
            .Answer<GetRequest, RequestDetail?>(r => r.Id == Id ? Detail() : null)
            .Answer<ListRequests, IReadOnlyList<RequestSummary>>(_ => [Summary()])
            .Answer<CloseRequest, Result<RequestDetail>>(r =>
            {
                if (_status != RequestStatus.Pending)
                {
                    return new Error(IntakeErrors.NotPending, "decided");
                }

                _status = r.Outcome;
                return Detail();
            })
            .Answer<ReopenRequest, bool>(_ => _reopened = true)
            .Answer<RecordDecision, Result<int>>(_ => _catalogue);
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private RequestSummary Summary() =>
        new(Id, "npm", "billing-web", "Charts", Dev.Id, Dev.Name, DateTimeOffset.UnixEpoch, _status, 3, 2, _blocked);

    private RequestDetail Detail() => new(
        Summary(),
        [
            new RequestItem("chart-wizard", "3.2.0", "pkg:npm/chart-wizard@3.2.0", "sha512-c", true, false, ItemVerdict.New, null),
            new RequestItem("d3-shape", "3.2.0", "pkg:npm/d3-shape@3.2.0", "sha512-d", false, false, ItemVerdict.PreviouslyRejected, null),
            new RequestItem("left-pad", "1.3.0", "pkg:npm/left-pad@1.3.0", "sha512-l", false, false, ItemVerdict.InFlock, null),
        ],
        [],
        null,
        null,
        null,
        null);

    private ReviewService Service(bool allowSelfApproval = false) => new(
        _sender, new DecisionRepository(_db), _events, Clock.At(),
        Options.Create(new ReviewOptions { AllowSelfApproval = allowSelfApproval }), NullLogger<ReviewService>.Instance);

    [Fact]
    public async Task Approving_records_every_version_waiting_for_a_decision_at_its_hash()
    {
        var result = await Service().ApproveAsync(Id, "Fine", Shepherd, CancellationToken.None);

        Assert.True(result.IsSuccess);
        var decision = Assert.Single(_sender.Sent.OfType<RecordDecision>());
        Assert.Equal(DecisionOutcome.Approved, decision.Outcome);
        Assert.Equal([new DecidedVersion("chart-wizard", "3.2.0", "sha512-c"), new DecidedVersion("d3-shape", "3.2.0", "sha512-d")], decision.Versions);
        Assert.Equal((Shepherd.Id, Shepherd.Name, Id), (decision.DecidedById, decision.DecidedByName, decision.RequestId));
        Assert.Equal(RequestStatus.Approved, _status);
    }

    [Fact]
    public async Task An_approval_is_logged_and_announced()
    {
        await Service().ApproveAsync(Id, null, Shepherd, CancellationToken.None);

        var row = await _db.Decisions.SingleAsync();
        Assert.Equal((Id, "Approved", Shepherd.Id), (row.RequestId, row.Outcome, row.ReviewerId));
        var approved = Assert.IsType<TreeApproved>(Assert.Single(_events.Published));
        Assert.Equal(1, approved.ApprovedCount);
    }

    [Fact]
    public async Task Rejecting_needs_a_reason_and_passes_on_the_alternative()
    {
        var noReason = await Service().RejectAsync(Id, " ", null, Shepherd, CancellationToken.None);
        var result = await Service().RejectAsync(Id, "Unmaintained", "pkg:npm/recharts@2.15.1", Shepherd, CancellationToken.None);

        Assert.Equal(ReviewErrors.ReasonRequired, noReason.Error!.Code);
        Assert.True(result.IsSuccess);
        var decision = Assert.Single(_sender.Sent.OfType<RecordDecision>());
        Assert.Equal((DecisionOutcome.Rejected, "Unmaintained", "pkg:npm/recharts@2.15.1"), (decision.Outcome, decision.Reason, decision.Alternative));
        Assert.IsType<TreeRejected>(Assert.Single(_events.Published));
        Assert.Equal(RequestStatus.Rejected, _status);
    }

    [Theory]
    [InlineData("recharts")]
    [InlineData("pkg:npm/recharts")]
    public async Task An_alternative_must_be_an_exact_package_version(string alternative)
    {
        var result = await Service().RejectAsync(Id, "No", alternative, Shepherd, CancellationToken.None);

        Assert.Equal(ReviewErrors.InvalidAlternative, result.Error!.Code);
    }

    [Fact]
    public async Task Nobody_approves_their_own_request()
    {
        var result = await Service().ApproveAsync(Id, null, Dev, CancellationToken.None);

        Assert.Equal(ReviewErrors.OwnRequest, result.Error!.Code);
        Assert.Empty(_sender.Sent.OfType<RecordDecision>());
    }

    [Fact]
    public async Task A_small_team_can_allow_approving_their_own_requests()
    {
        var result = await Service(allowSelfApproval: true).ApproveAsync(Id, null, Dev, CancellationToken.None);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task A_tree_with_blocked_versions_cannot_be_approved()
    {
        _blocked = 1;

        var approve = await Service().ApproveAsync(Id, null, Shepherd, CancellationToken.None);
        var reject = await Service().RejectAsync(Id, "Has a forged hash", null, Shepherd, CancellationToken.None);

        Assert.Equal(ReviewErrors.TreeBlocked, approve.Error!.Code);
        Assert.True(reject.IsSuccess);
    }

    [Fact]
    public async Task A_request_is_decided_once()
    {
        await Service().ApproveAsync(Id, null, Shepherd, CancellationToken.None);

        var again = await Service().RejectAsync(Id, "Changed my mind", null, Shepherd, CancellationToken.None);

        Assert.Equal(ReviewErrors.NotPending, again.Error!.Code);
        Assert.Single(_sender.Sent.OfType<RecordDecision>());
    }

    [Fact]
    public async Task An_unknown_request_is_not_found()
    {
        var result = await Service().ApproveAsync(Guid.NewGuid(), null, Shepherd, CancellationToken.None);

        Assert.Equal(ReviewErrors.NotFound, result.Error!.Code);
    }

    [Fact]
    public async Task When_the_fold_refuses_the_decision_the_request_goes_back_in_the_queue()
    {
        _catalogue = new Error(CatalogueErrors.NeedsVetCheck, "d3-shape is quarantined");

        var result = await Service().ApproveAsync(Id, null, Shepherd, CancellationToken.None);

        Assert.Equal(CatalogueErrors.NeedsVetCheck, result.Error!.Code);
        Assert.True(_reopened);
        Assert.Empty(await _db.Decisions.ToListAsync());
        Assert.Empty(_events.Published);
    }

    [Fact]
    public async Task The_queue_is_the_pending_requests()
    {
        var queue = await Service().QueueAsync(CancellationToken.None);

        Assert.Equal(Id, Assert.Single(queue).Id);
        Assert.Equal(RequestStatus.Pending, Assert.Single(_sender.Sent.OfType<ListRequests>()).Status);
    }
}
