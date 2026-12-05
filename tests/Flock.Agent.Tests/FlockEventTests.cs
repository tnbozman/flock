using System.Text;
using Flock.Agent.Webhooks;

namespace Flock.Agent.Tests;

public sealed class FlockEventTests
{
    [Fact]
    public void A_waiting_request_names_its_request()
    {
        var parsed = Webhook.Parse(Webhook.Event("request-waiting", Webhook.RequestId, "billing-web is waiting for a review"));
        Assert.Equal("request-waiting", parsed.Kind);
        Assert.Equal(Guid.Parse(Webhook.RequestId), parsed.RequestId);
        Assert.Null(parsed.Purl);
        Assert.Equal("billing-web is waiting for a review", parsed.Title);
    }

    [Fact]
    public void A_quarantine_names_the_version() =>
        Assert.Equal("pkg:npm/lodash@4.17.20", Webhook.Parse(Webhook.Event("quarantined", "pkg:npm/lodash@4.17.20")).Purl);

    [Fact]
    public void A_fix_names_the_quarantined_version_and_the_release_that_fixes_it()
    {
        var parsed = Webhook.Parse(Webhook.Event("fix-available", "pkg:npm/lodash@4.17.20 pkg:npm/lodash@4.17.21"));
        Assert.Equal("pkg:npm/lodash@4.17.20", parsed.Purl);
        Assert.Equal("pkg:npm/lodash@4.17.21", parsed.RelatedPurl);
        Assert.Null(parsed.RequestId);
    }

    [Fact]
    public void An_advisory_found_names_the_version_and_the_advisory()
    {
        var parsed = Webhook.Parse(Webhook.Event("advisory-found", "pkg:npm/axios@1.7.2 GHSA-8hc4-vh64-cxmj"));
        Assert.Equal("pkg:npm/axios@1.7.2", parsed.Purl);
        Assert.Equal("GHSA-8hc4-vh64-cxmj", parsed.AdvisoryId);
    }

    [Fact]
    public void A_subject_that_only_looks_like_a_request_id_is_not_one_outside_request_events() =>
        Assert.Null(Webhook.Parse(Webhook.Event("risk-expiring", Webhook.RequestId)).RequestId);

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"specversion\":\"1.0\",\"id\":\"x\",\"type\":\"com.example.thing.v1\"}")]
    [InlineData("{\"specversion\":\"0.3\",\"id\":\"x\",\"type\":\"flock.notifications.quarantined.v1\"}")]
    [InlineData("{\"specversion\":\"1.0\",\"id\":\"x\",\"type\":\"flock.notifications.QUARANTINED; drop.v1\"}")]
    [InlineData("{\"specversion\":\"1.0\",\"type\":\"flock.notifications.quarantined.v1\"}")]
    public void Anything_but_a_flock_notification_is_refused(string body)
    {
        Assert.False(FlockEvent.TryParse(Encoding.UTF8.GetBytes(body), out var parsed, out var error));
        Assert.Null(parsed);
        Assert.False(string.IsNullOrEmpty(error));
    }
}
