using System.Net;
using System.Text.Json.Nodes;
using Flock.BuildingBlocks.Events;
using Flock.Modules.Advisories.Contracts;
using Flock.Modules.Catalogue.Contracts;
using Flock.Modules.Identity.Contracts;
using Flock.Modules.Intake.Contracts;
using Flock.Modules.Notifications.Contracts;
using Flock.Modules.Notifications.Data;
using Flock.Modules.Notifications.Integration;
using Flock.Modules.Notifications.Services;
using Flock.Modules.Review.Contracts;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Flock.Modules.Notifications.Tests;

/// <summary>Sprint 6: people hear about what happens to the packages they asked for, and about work waiting for them.</summary>
public sealed class NotificationsTests : IAsyncLifetime
{
    private static readonly PersonRef Dev = new("keycloak:dev", "Dev");
    private static readonly PersonRef Cy = new("keycloak:cy", "Cy");
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly FakeTimeProvider _clock = Clock.At();
    private readonly NotificationsOptions _options = new() { WebBaseUrl = new Uri("https://flock.example.com/") };
    private readonly FakeSender _sender = new();
    private readonly Hooks _hooks = new();
    private NotificationsDbContext _db = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _db = new NotificationsDbContext(new DbContextOptionsBuilder<NotificationsDbContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        _sender
            .Answer<GetPackageStatus, PackageStatus>(r => new PackageStatus(r.Purl, PackageState.Quarantined, "GHSA-f1ck-kev0-0001, known exploited: prototype pollution."))
            .Answer<FindRequesters, IReadOnlyList<Requester>>(_ => [new Requester(Dev.Id, Dev.Name, "billing-web")])
            .Answer<GetRequest, RequestDetail?>(r => new RequestDetail(
                new RequestSummary(r.Id, "npm", "billing-web", "why", Dev.Id, Dev.Name, _clock.GetUtcNow(), RequestStatus.Approved, 1, 1, 0), [], [], null, null, null, null));
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private NotificationService Service() => new(new NotificationRepository(_db), _sender, Options.Create(_options), _clock, NullLogger<NotificationService>.Instance);

    private Notifier Notifier() => new(Service(), _sender, NullLogger<Notifier>.Instance);

    private CloudEvent<T> Event<T>(T data)
        where T : IIntegrationEvent => CloudEvent<T>.Create("/flock/test", data, "c1", _clock);

    private static PackageVersionsChanged Quarantined(string purl) =>
        new("npm", ["left-pad"], "Quarantined", "flock watch (hourly)", null) { Purls = [purl] };

    [Fact]
    public async Task A_fix_for_a_quarantined_version_tells_whoever_asked_for_it()
    {
        await Notifier().HandleAsync(Event(new FixAvailable("pkg:npm/left-pad@1.1.3", "pkg:npm/left-pad@1.3.0", FixStanding.InFlock, ["GHSA-f1ck-kev0-0001"])), CancellationToken.None);

        var note = Assert.Single((await Service().InboxAsync(Dev, [FlockRoles.Developer], CancellationToken.None)).Items);
        Assert.Equal((NotificationKinds.FixAvailable, "left-pad 1.3.0 fixes quarantined 1.1.3"), (note.Kind, note.Title));
        Assert.Contains("move to it now", note.Body, StringComparison.Ordinal);
        Assert.Empty((await Service().InboxAsync(Cy, [FlockRoles.CyberLead], CancellationToken.None)).Items);
    }

    [Fact]
    public async Task A_mild_advisory_tells_whoever_asked_for_the_version_that_it_still_installs()
    {
        await Notifier().HandleAsync(Event(new AdvisoryFound("pkg:npm/left-pad@1.1.3", "GHSA-mild-0001", AdvisorySeverity.Low, "A slow regex.", "1.3.0", "https://osv.dev/GHSA-mild-0001")), CancellationToken.None);

        var note = Assert.Single((await Service().InboxAsync(Dev, [FlockRoles.Developer], CancellationToken.None)).Items);
        Assert.Equal(NotificationKinds.AdvisoryFound, note.Kind);
        Assert.Contains("it still installs", note.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_accepted_risk_about_to_run_out_tells_the_cyber_leads()
    {
        await Notifier().HandleAsync(Event(new RiskExpiring(Guid.NewGuid(), "pkg:npm/left-pad@1.1.3", ["GHSA-f1ck-kev0-0001"], new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero), "Cy")), CancellationToken.None);

        var note = Assert.Single((await Service().InboxAsync(Cy, [FlockRoles.CyberLead], CancellationToken.None)).Items);
        Assert.Equal((NotificationKinds.RiskExpiring, "The accepted risk on pkg:npm/left-pad@1.1.3 runs out 2026-12-18"), (note.Kind, note.Title));
        Assert.Empty((await Service().InboxAsync(Dev, [FlockRoles.Developer], CancellationToken.None)).Items);
    }

    [Fact]
    public async Task A_quarantine_tells_whoever_asked_for_the_version_and_the_cyber_leads()
    {
        await Notifier().HandleAsync(Event(Quarantined("pkg:npm/left-pad@1.1.3")), CancellationToken.None);

        var dev = await Service().InboxAsync(Dev, [FlockRoles.Developer], CancellationToken.None);
        var note = Assert.Single(dev.Items);
        Assert.Equal((NotificationKinds.Quarantined, "left-pad@1.1.3 is quarantined", false), (note.Kind, note.Title, note.ForRole));
        Assert.Contains("GHSA-f1ck-kev0-0001", note.Body, StringComparison.Ordinal);
        Assert.Contains("billing-web", note.Body, StringComparison.Ordinal);
        Assert.Equal("/advisories?purl=pkg%3Anpm%2Fleft-pad%401.1.3", note.Link);
        Assert.Equal(1, dev.Unread);

        var cyber = await Service().InboxAsync(Cy, [FlockRoles.CyberLead], CancellationToken.None);
        Assert.True(Assert.Single(cyber.Items).ForRole);
        Assert.Empty((await Service().InboxAsync(new PersonRef("keycloak:lead", "Lead"), [FlockRoles.TeamLead], CancellationToken.None)).Items);
    }

    [Fact]
    public async Task A_lost_sheep_tells_whoever_asked_for_it_and_the_team_leads()
    {
        var lost = new PackageVersionsChanged("pypi", ["requests"], "MissingUpstream", "flock (the nightly head count)", null) { Purls = ["pkg:pypi/requests@2.32.0"] };

        await Notifier().HandleAsync(Event(lost), CancellationToken.None);

        var note = Assert.Single((await Service().InboxAsync(Dev, [], CancellationToken.None)).Items);
        Assert.Equal((NotificationKinds.Lost, "requests@2.32.0 is a lost sheep"), (note.Kind, note.Title));
        Assert.Single((await Service().InboxAsync(new PersonRef("keycloak:lead", "Lead"), [FlockRoles.TeamLead], CancellationToken.None)).Items);
    }

    [Fact]
    public async Task The_same_news_is_not_repeated_within_a_day()
    {
        await Notifier().HandleAsync(Event(Quarantined("pkg:npm/left-pad@1.1.3")), CancellationToken.None);
        _clock.Advance(TimeSpan.FromHours(1));
        await Notifier().HandleAsync(Event(Quarantined("pkg:npm/left-pad@1.1.3")), CancellationToken.None);

        Assert.Single((await Service().InboxAsync(Dev, [], CancellationToken.None)).Items);

        _clock.Advance(TimeSpan.FromDays(1));
        await Notifier().HandleAsync(Event(Quarantined("pkg:npm/left-pad@1.1.3")), CancellationToken.None);
        Assert.Equal(2, (await Service().InboxAsync(Dev, [], CancellationToken.None)).Items.Count);
    }

    [Fact]
    public async Task Reading_is_per_person_even_for_a_role_notification()
    {
        await Notifier().HandleAsync(Event(Quarantined("pkg:npm/left-pad@1.1.3")), CancellationToken.None);
        var other = new PersonRef("keycloak:cy2", "Cy Two");

        var id = (await Service().InboxAsync(Cy, [FlockRoles.CyberLead], CancellationToken.None)).Items.Single().Id;
        Assert.Equal(1, await Service().MarkReadAsync(Cy, [FlockRoles.CyberLead], [id], CancellationToken.None));

        Assert.Equal(0, (await Service().InboxAsync(Cy, [FlockRoles.CyberLead], CancellationToken.None)).Unread);
        Assert.Equal(1, (await Service().InboxAsync(other, [FlockRoles.CyberLead], CancellationToken.None)).Unread);
        Assert.Equal(1, await Service().MarkReadAsync(other, [FlockRoles.CyberLead], null, CancellationToken.None));
    }

    [Fact]
    public async Task A_green_request_tells_nobody_and_a_red_one_tells_team_and_cyber_leads()
    {
        await Notifier().HandleAsync(Event(new RequestSubmitted(Guid.NewGuid(), "npm", "billing-web", "Dev", 1, Tier.Green)), CancellationToken.None);
        Assert.Empty((await Service().InboxAsync(Cy, [FlockRoles.TeamLead, FlockRoles.CyberLead], CancellationToken.None)).Items);

        await Notifier().HandleAsync(Event(new RequestSubmitted(Guid.NewGuid(), "npm", "billing-web", "Dev", 2, Tier.Red)), CancellationToken.None);
        var titles = (await Service().InboxAsync(Cy, [FlockRoles.TeamLead, FlockRoles.CyberLead], CancellationToken.None)).Items.Select(i => i.Title).Order(StringComparer.Ordinal);
        Assert.Equal(["billing-web is waiting for a review", "billing-web needs a risk assessment"], titles);
    }

    [Fact]
    public async Task A_decision_tells_the_person_who_asked()
    {
        var id = Guid.NewGuid();

        await Notifier().HandleAsync(Event(new TreeRejected(id, "npm", "Unmaintained since 2016.", "pkg:npm/string-pad@2.0.0", "Lead")), CancellationToken.None);

        var note = Assert.Single((await Service().InboxAsync(Dev, [], CancellationToken.None)).Items);
        Assert.Equal("billing-web was rejected", note.Title);
        Assert.Equal("Lead: Unmaintained since 2016. Use pkg:npm/string-pad@2.0.0 instead.", note.Body);
        Assert.Equal($"/requests/{id}", note.Link);
    }

    [Fact]
    public async Task A_notification_that_fails_never_undoes_what_it_is_about()
    {
        var broken = new Notifier(new ThrowingNotifications(), _sender, NullLogger<Notifier>.Instance);

        await broken.HandleAsync(Event(Quarantined("pkg:npm/left-pad@1.1.3")), CancellationToken.None);
    }

    [Fact]
    public async Task Webhooks_get_each_notification_once_as_a_cloud_event_or_a_slack_message()
    {
        _options.Webhooks["siem"] = new WebhookOptions { Url = new Uri("https://siem.example.com/flock") };
        _options.Webhooks["chat"] = new WebhookOptions { Url = new Uri("https://hooks.slack.example.com/T/B/x"), Format = "slack", Kinds = { NotificationKinds.Quarantined } };

        await Notifier().HandleAsync(Event(Quarantined("pkg:npm/left-pad@1.1.3")), CancellationToken.None);
        await Notifier().HandleAsync(Event(new TreeApproved(Guid.NewGuid(), "npm", 1, "Lead")), CancellationToken.None);
        var delivered = await Delivery().DeliverDueAsync(CancellationToken.None);

        Assert.Equal(3, delivered);
        var siem = _hooks.Received.Where(r => r.Url.Host == "siem.example.com").ToList();
        Assert.Equal(2, siem.Count);
        Assert.Equal("application/cloudevents+json", siem[0].ContentType);
        var cloudEvent = JsonNode.Parse(siem[0].Body)!;
        Assert.Equal(("1.0", "flock.notifications.quarantined.v1"), (cloudEvent["specversion"]!.GetValue<string>(), cloudEvent["type"]!.GetValue<string>()));
        Assert.Equal("https://flock.example.com/advisories?purl=pkg%3Anpm%2Fleft-pad%401.1.3", cloudEvent["data"]!["link"]!.GetValue<string>());
        var chat = Assert.Single(_hooks.Received, r => r.Url.Host == "hooks.slack.example.com");
        Assert.StartsWith("*left-pad@1.1.3 is quarantined*", JsonNode.Parse(chat.Body)!["text"]!.GetValue<string>(), StringComparison.Ordinal);

        Assert.Equal(0, await Delivery().DeliverDueAsync(CancellationToken.None));
    }

    [Fact]
    public async Task A_webhook_that_fails_is_tried_again_with_backoff_then_given_up()
    {
        _options.Webhooks["siem"] = new WebhookOptions { Url = new Uri("https://siem.example.com/flock") };
        _hooks.Status = HttpStatusCode.ServiceUnavailable;
        await Notifier().HandleAsync(Event(Quarantined("pkg:npm/left-pad@1.1.3")), CancellationToken.None);

        foreach (var wait in new[] { 0, 1, 5, 30, 120 })
        {
            _clock.Advance(TimeSpan.FromMinutes(wait));
            Assert.Equal(0, await Delivery().DeliverDueAsync(CancellationToken.None));
        }

        _clock.Advance(TimeSpan.FromDays(1));
        await Delivery().DeliverDueAsync(CancellationToken.None);
        Assert.Equal(5, _hooks.Received.Count);
        var delivery = await _db.Deliveries.AsNoTracking().SingleAsync();
        Assert.True(delivery.GaveUp);
        Assert.Contains("503", delivery.LastError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_webhook_with_a_secret_gets_signed_deliveries_and_daily_evidence_only_when_it_asks()
    {
        _options.Webhooks["grc"] = new WebhookOptions { Url = new Uri("https://grc.example.com/in"), Secret = "whsec_MfKQ9r8GKYqrTwjUPD8ILPZIo2LaLaSw", Kinds = { NotificationKinds.EvidenceSealed } };
        _options.Webhooks["siem"] = new WebhookOptions { Url = new Uri("https://siem.example.com/flock") };

        await Notifier().HandleAsync(Event(new Flock.Modules.Assurance.Contracts.DaySealed("2026-12-02", new string('a', 64), 10, 1, true, ["supplychain.gate.hash_verified"])), CancellationToken.None);
        Assert.Equal(2, await Delivery().DeliverDueAsync(CancellationToken.None));

        // The GRC webhook asked for sealed days; the SIEM, which takes every kind, gets the failure but not the daily seal.
        var grc = Assert.Single(_hooks.Received, r => r.Url.Host == "grc.example.com");
        Assert.Equal("flock.notifications.evidence-sealed.v1", JsonNode.Parse(grc.Body)!["type"]!.GetValue<string>());
        Assert.Equal("https://flock.example.com/api/v1/evidence/days/2026-12-02", JsonNode.Parse(grc.Body)!["data"]!["link"]!.GetValue<string>());
        var siem = Assert.Single(_hooks.Received, r => r.Url.Host == "siem.example.com");
        Assert.Equal("flock.notifications.evidence-failed.v1", JsonNode.Parse(siem.Body)!["type"]!.GetValue<string>());

        // Signed the Standard Webhooks way, over exactly the bytes sent; unsigned without a secret.
        var signed = _hooks.Headers[_hooks.Received.IndexOf(grc)];
        Assert.Equal(
            WebhookSignature.Sign("whsec_MfKQ9r8GKYqrTwjUPD8ILPZIo2LaLaSw", signed["webhook-id"], signed["webhook-timestamp"], System.Text.Encoding.UTF8.GetBytes(grc.Body)),
            signed["webhook-signature"]);
        Assert.Equal(_clock.GetUtcNow().ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture), signed["webhook-timestamp"]);
        Assert.Empty(_hooks.Headers[_hooks.Received.IndexOf(siem)]);

        // Cyber leads hear about the failure in flock; nobody's inbox gets the daily seal.
        var cyber = await Service().InboxAsync(new PersonRef("keycloak:cy", "Cy"), [FlockRoles.CyberLead], CancellationToken.None);
        Assert.Equal([NotificationKinds.EvidenceFailed], cyber.Items.Select(i => i.Kind));
    }

    private WebhookDelivery Delivery()
    {
        var services = new ServiceCollection();
        services.AddHttpClient(WebhookDelivery.HttpClientName);
        services.Configure<HttpClientFactoryOptions>(WebhookDelivery.HttpClientName, o => o.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = _hooks));
        var clients = services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>();
        return new WebhookDelivery(new NotificationRepository(_db), clients, Options.Create(_options), _clock, NullLogger<WebhookDelivery>.Instance);
    }

    private sealed class Hooks : HttpMessageHandler
    {
        public List<(Uri Url, string? ContentType, string Body)> Received { get; } = [];

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public List<Dictionary<string, string>> Headers { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Headers.Add(request.Content!.Headers.Where(h => h.Key.StartsWith("webhook-", StringComparison.Ordinal)).ToDictionary(h => h.Key, h => string.Join(",", h.Value)));
            Received.Add((request.RequestUri!, request.Content!.Headers.ContentType?.MediaType, await request.Content.ReadAsStringAsync(cancellationToken)));
            return new HttpResponseMessage(Status);
        }
    }

    private sealed class ThrowingNotifications : INotificationService
    {
        public Task<int> RaiseAsync(NotificationDraft draft, IEnumerable<Audience> audiences, CancellationToken cancellationToken) => throw new InvalidOperationException("database down");

        public Task<Inbox> InboxAsync(PersonRef person, IReadOnlyCollection<string> roles, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<int> MarkReadAsync(PersonRef person, IReadOnlyCollection<string> roles, IReadOnlyCollection<Guid>? ids, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    [Fact]
    public void Webhook_signatures_match_the_standard_webhooks_test_vector()
    {
        var body = System.Text.Encoding.UTF8.GetBytes("{\"test\": 2432232314}");
        Assert.Equal("v1,g0hM9SsE+OTPJTGt/tmIKtSyZlE3uFJELVlNIOLJ1OE=",
            WebhookSignature.Sign("whsec_MfKQ9r8GKYqrTwjUPD8ILPZIo2LaLaSw", "msg_p5jXN8AQM9LWM0D4loKWxJek", "1614265330", body));
    }
}
