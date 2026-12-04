using Flock.BuildingBlocks.Events;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Gateway.Contracts;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Insights.Contracts;
using Flock.Modules.Insights.Data;
using Flock.Modules.Insights.Integration;
using Flock.Modules.Insights.Services;
using Flock.Modules.Intake.Contracts;
using Flock.Modules.Review.Contracts;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Flock.Modules.Insights.Tests;

/// <summary>
/// Sprint 10: Insights is built from events. It keeps the audit trail, a dashboard of the herd's health,
/// and replays a proposed review rule against 90 days of requests before anyone turns it on.
/// </summary>
public sealed class InsightsTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 9, 1, 9, 0, 0, TimeSpan.Zero));
    private readonly InsightsMetrics _metrics = new();
    private InsightsDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _db = new InsightsDbContext(new DbContextOptionsBuilder<InsightsDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        _metrics.Dispose();
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private readonly FakeSender _sender = new();

    private InsightsService Service() => new(new InsightsRepository(_db), _metrics, _sender, _clock, NullLogger<InsightsService>.Instance);

    private InsightsRecorder Recorder() => new(Service());

    private CloudEvent<T> Event<T>(T data)
        where T : IIntegrationEvent => CloudEvent<T>.Create("/flock/test", data, "corr-1", _clock);

    private static SubmittedItem Item(string name, Tier tier, params string[] signals) => new(name, "1.0.0", tier, signals, true);

    private async Task<Guid> SubmitAsync(string ecosystem, string project, Tier tier, params SubmittedItem[] items)
    {
        var id = Guid.NewGuid();
        await Recorder().HandleAsync(Event(new RequestSubmitted(id, ecosystem, project, "Dev", items.Length, tier) { Items = items }), CancellationToken.None);
        return id;
    }

    /// <summary>Five requests over the summer: one approved by policy, one by a person, two rejected, one waiting.</summary>
    private async Task<(Guid ByPolicy, Guid ByPerson, Guid Typosquat, Guid Pending, Guid Severe)> SummerAsync()
    {
        var byPolicy = await SubmitAsync("npm", "billing-web", Tier.Green, Item("left-pad", Tier.Green, "same-lineage"));
        await Recorder().HandleAsync(Event(new TreeApproved(byPolicy, "npm", 1, "flock policy (green tier)") { ByPolicy = true }), CancellationToken.None);

        var byPerson = await SubmitAsync("npm", "billing-web", Tier.Amber, Item("chalk", Tier.Amber, "new-package"));
        var typosquat = await SubmitAsync("npm", "checkout", Tier.Amber, Item("lodahs", Tier.Amber, "new-package", "install-scripts", "typosquat"));
        var pending = await SubmitAsync("pypi", "ml-api", Tier.Amber, Item("requests", Tier.Amber, "new-package"));
        var severe = await SubmitAsync("npm", "checkout", Tier.Red, Item("lodash", Tier.Red, "advisory.severe"));

        _clock.Advance(TimeSpan.FromHours(1));
        await Recorder().HandleAsync(Event(new TreeRejected(severe, "npm", "Known exploited.", "pkg:npm/lodash@4.17.21", "Lead")), CancellationToken.None);
        _clock.Advance(TimeSpan.FromHours(1));
        await Recorder().HandleAsync(Event(new TreeRejected(typosquat, "npm", "A typosquat of lodash.", null, "Lead")), CancellationToken.None);
        _clock.Advance(TimeSpan.FromHours(3));
        await Recorder().HandleAsync(Event(new TreeApproved(byPerson, "npm", 1, "Lead")), CancellationToken.None);
        return (byPolicy, byPerson, typosquat, pending, severe);
    }

    [Fact]
    public async Task Every_event_is_recorded_once_in_the_audit_trail_in_words_with_who_did_it()
    {
        var approved = Event(new TreeApproved(Guid.NewGuid(), "npm", 3, "Lead"));
        await Recorder().HandleAsync(approved, CancellationToken.None);
        await Recorder().HandleAsync(approved, CancellationToken.None); // delivered again by the outbox
        await Recorder().HandleAsync(Event(new UpstreamMissing("pkg:npm/left-pad@1.1.0") { NoticedBy = "the nightly head count" }), CancellationToken.None);
        await Recorder().HandleAsync(Event(new ReviewPolicyChanged("auto-approve-green", "true", "Admin")), CancellationToken.None);
        await Recorder().HandleAsync(Event(new PersonDeprovisioned("keycloak:leaver", "Leaver", 2)), CancellationToken.None);

        var page = await Service().AuditAsync(new AuditFilter(null, null, null, null, null), 50, CancellationToken.None);

        Assert.Equal(4, page.Entries.Count);
        var line = Assert.Single(page.Entries, e => e.Type == TreeApproved.EventType);
        Assert.Equal(("Lead", "Lead approved a npm tree: 3 versions joined the flock."), (line.Actor, line.Summary));
        Assert.Equal(3, line.Data.GetProperty("approvedCount").GetInt32());
        Assert.Equal("corr-1", line.CorrelationId);
        Assert.Contains(page.Entries, e => e.Actor == "the nightly head count" && e.Summary.Contains("lost sheep", StringComparison.Ordinal));
        Assert.Contains(page.Entries, e => e.Actor == "Admin" && e.Summary == "Admin set the review policy auto-approve-green to true.");
        Assert.Contains(page.Entries, e => e.Actor == AuditDescriber.Provisioning && e.Summary.Contains("2 tokens revoked", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_audit_trail_filters_by_type_actor_subject_and_pages_newest_first()
    {
        var ids = await SummerAsync();

        var reviews = await Service().AuditAsync(new AuditFilter("flock.review.", null, null, null, null), 50, CancellationToken.None);
        Assert.Equal(4, reviews.Entries.Count);
        Assert.Equal(TreeApproved.EventType, reviews.Entries[0].Type); // the newest
        Assert.Equal(3, (await Service().AuditAsync(new AuditFilter(null, "Lead", null, null, null), 50, CancellationToken.None)).Entries.Count);
        var aboutOne = await Service().AuditAsync(new AuditFilter(null, null, ids.Typosquat.ToString(), null, null), 50, CancellationToken.None);
        Assert.Equal([TreeRejected.EventType, RequestSubmitted.EventType], aboutOne.Entries.Select(e => e.Type));

        var first = await Service().AuditAsync(new AuditFilter(null, null, null, null, null), 2, CancellationToken.None);
        Assert.NotNull(first.Next);
        var second = await Service().AuditAsync(new AuditFilter(null, null, null, null, first.Next), 50, CancellationToken.None);
        Assert.DoesNotContain(second.Entries, e => first.Entries.Any(f => f.Id == e.Id));
    }

    [Fact]
    public async Task The_audit_export_is_CSV_a_spreadsheet_will_not_run()
    {
        await Recorder().HandleAsync(Event(new TreeRejected(Guid.NewGuid(), "npm", "=HYPERLINK(\"http://evil\")", null, "Lead, \"the\" reviewer")), CancellationToken.None);

        var csv = await Service().AuditCsvAsync(new AuditFilter(null, null, null, null, null), CancellationToken.None);

        var lines = csv.TrimEnd('\n').Split('\n');
        Assert.Equal("occurred_at,type,actor,subject,summary,correlation_id,event_id", lines[0]);
        Assert.Contains("\"Lead, \"\"the\"\" reviewer\"", lines[1], StringComparison.Ordinal);
        Assert.DoesNotContain(",\"=", lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_dashboard_shows_how_requests_were_decided_what_sent_them_to_review_and_what_kept_the_flock_safe()
    {
        await SummerAsync();
        await Recorder().HandleAsync(Event(new PackageVersionsChanged("npm", ["minimist"], "Quarantined", "flock watch (hourly)", null) { Purls = ["pkg:npm/minimist@1.2.5", "pkg:npm/minimist@1.2.6"] }), CancellationToken.None);
        await Recorder().HandleAsync(Event(new UpstreamMissing("pkg:npm/left-pad@1.1.0")), CancellationToken.None);
        await Recorder().HandleAsync(Event(new IntegrityMismatch("pkg:npm/chalk@5.0.0", "sha512-x", "download")), CancellationToken.None);

        var dashboard = (await Service().DashboardAsync(30, CancellationToken.None)).Value!;

        Assert.Equal(new RequestTotals(5, 2, 1, 2, 1, 2, 0.5), dashboard.Requests);
        Assert.Equal(["npm", "pypi"], dashboard.ByEcosystem.Select(e => e.Ecosystem));
        Assert.Equal(1, dashboard.ByEcosystem.Single(e => e.Ecosystem == "pypi").Pending);
        Assert.Equal(1, dashboard.Tiers["green"]);
        Assert.Equal(3, dashboard.Tiers["amber"]);
        Assert.Equal(1, dashboard.Tiers["red"]);
        Assert.Equal(new SignalCount("new-package", 3), dashboard.TopSignals[0]);
        Assert.DoesNotContain(dashboard.TopSignals, s => s.Code == "same-lineage");
        Assert.Equal(new SafetyTotals(2, 0, 1, 1, 0, 0, 0), dashboard.Safety);
        Assert.Equal(30, dashboard.Daily.Count);
        Assert.Equal(5, dashboard.Daily[^1].Submitted);
        Assert.Contains(dashboard.Highlights, h => h.Contains("new-package", StringComparison.Ordinal));
        Assert.Contains(dashboard.Highlights, h => h.Contains("1 request is still waiting", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Requests_older_than_the_window_are_left_out_of_the_dashboard()
    {
        await SummerAsync();
        _clock.Advance(TimeSpan.FromDays(40));

        var dashboard = (await Service().DashboardAsync(30, CancellationToken.None)).Value!;

        Assert.Equal(0, dashboard.Requests.Submitted);
        Assert.Equal(["No requests needed a decision in this window."], dashboard.Highlights);
        Assert.Equal(InsightsErrors.InvalidWindow, (await Service().DashboardAsync(0, CancellationToken.None)).Error!.Code);
    }

    [Fact]
    public async Task Replaying_a_rule_shows_what_it_would_have_let_in_and_the_review_time_it_saves()
    {
        var ids = await SummerAsync();

        var replay = (await Service().ReplayAsync(new ReplayRule(["green", "AMBER"]), CancellationToken.None)).Value!;

        Assert.Equal(5, replay.Considered);
        Assert.Equal(4, replay.WouldAutoApprove);
        Assert.Equal(1, replay.AgreedWithPeople);
        Assert.Equal(1, replay.StillPending);
        var letIn = Assert.Single(replay.WouldHaveLetIn);
        Assert.Equal((ids.Typosquat, "A typosquat of lodash.", "Lead"), (letIn.RequestId, letIn.Reason, letIn.DecidedBy));
        Assert.Equal(["lodahs@1.0.0"], letIn.Versions);
        Assert.Empty(replay.WouldSendToReview);
        Assert.Equal(1, replay.AutoApprovedToday);
        Assert.Equal(5, replay.ReviewHoursSaved);
        Assert.Equal(["amber", "green"], replay.Rule.Tiers.Order(StringComparer.Ordinal));
        Assert.Contains("including 1 a person rejected", replay.Verdict, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Holding_back_a_signal_keeps_those_trees_with_a_person()
    {
        await SummerAsync();

        var replay = (await Service().ReplayAsync(new ReplayRule(["green", "amber"], HoldSignals: ["install-scripts"]), CancellationToken.None)).Value!;

        Assert.Equal(3, replay.WouldAutoApprove);
        Assert.Empty(replay.WouldHaveLetIn);
        Assert.Contains("none of which a person rejected", replay.Verdict, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_narrower_rule_shows_what_flock_approved_by_policy_that_it_would_give_a_person()
    {
        var ids = await SummerAsync();

        var replay = (await Service().ReplayAsync(new ReplayRule(["amber"], Ecosystems: ["PyPI"]), CancellationToken.None)).Value!;

        Assert.Equal(1, replay.WouldAutoApprove);
        Assert.Equal(1, replay.StillPending);
        Assert.Equal(ids.ByPolicy, Assert.Single(replay.WouldSendToReview).RequestId);
        Assert.Equal(["pypi"], replay.Rule.Ecosystems);
    }

    [Theory]
    [InlineData(new string[0], 90, InsightsErrors.InvalidRule)]
    [InlineData(new[] { "purple" }, 90, InsightsErrors.InvalidRule)]
    [InlineData(new[] { "green" }, 0, InsightsErrors.InvalidWindow)]
    [InlineData(new[] { "green" }, 366, InsightsErrors.InvalidWindow)]
    public async Task A_rule_that_makes_no_sense_is_refused(string[] tiers, int days, string code)
    {
        var replay = await Service().ReplayAsync(new ReplayRule(tiers, Days: days), CancellationToken.None);

        Assert.Equal(code, replay.Error!.Code);
    }

    [Fact]
    public async Task Requests_from_before_items_were_recorded_auto_approve_nothing()
    {
        await Recorder().HandleAsync(Event(new RequestSubmitted(Guid.NewGuid(), "npm", "old", "Dev", 2, Tier.Green)), CancellationToken.None);

        var replay = (await Service().ReplayAsync(new ReplayRule(["green"]), CancellationToken.None)).Value!;

        Assert.Equal((1, 0), (replay.Considered, replay.WouldAutoApprove));
    }

    [Fact]
    public async Task The_dashboard_narrows_to_the_projects_of_a_group_and_says_so()
    {
        await SummerAsync();
        _sender.Answer<Flock.Modules.Assurance.Contracts.GetGroupProjects, Flock.BuildingBlocks.Results.Result<IReadOnlyList<string>>>(q => q.Key == "payments"
            ? Flock.BuildingBlocks.Results.Result<IReadOnlyList<string>>.Success(["checkout", "ml-api"])
            : new Flock.BuildingBlocks.Results.Error(Flock.Modules.Assurance.Contracts.AssuranceErrors.GroupNotFound, "No such group."));

        var payments = (await Service().DashboardAsync(30, CancellationToken.None, "payments")).Value!;
        Assert.Equal("payments", payments.Group);
        Assert.Equal(3, payments.Requests.Submitted);
        Assert.Equal(2, payments.Requests.Rejected);

        var everything = (await Service().DashboardAsync(30, CancellationToken.None)).Value!;
        Assert.Null(everything.Group);
        Assert.Equal(5, everything.Requests.Submitted);

        var unknown = await Service().DashboardAsync(30, CancellationToken.None, "nope");
        Assert.Equal(Flock.Modules.Assurance.Contracts.AssuranceErrors.GroupNotFound, unknown.Error!.Code);
    }
}
