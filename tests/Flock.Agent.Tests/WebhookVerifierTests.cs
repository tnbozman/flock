using System.Text;
using Flock.Agent.Webhooks;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Flock.Agent.Tests;

public sealed class WebhookVerifierTests
{
    // The Standard Webhooks specification's own example, so the agent agrees with every other implementation.
    private const string SpecId = "msg_p5jXN8AQM9LWM0D4loKWxJek";
    private const string SpecTimestamp = "1614265330";
    private const string SpecBody = "{\"test\": 2432232314}";
    private const string SpecSignature = "v1,g0hM9SsE+OTPJTGt/tmIKtSyZlE3uFJELVlNIOLJ1OE=";

    private static WebhookVerifier Verifier(string secret = Webhook.Secret, int clockOffsetSeconds = 0) =>
        new(Options.Create(new AgentOptions { WebhookSecret = secret }), new FakeTimeProvider(DateTimeOffset.FromUnixTimeSeconds(1614265330 + clockOffsetSeconds)));

    private static byte[] Body(string text = SpecBody) => Encoding.UTF8.GetBytes(text);

    [Fact]
    public void The_specifications_example_verifies() =>
        Assert.Equal(WebhookRejection.None, Verifier().Verify(SpecId, SpecTimestamp, SpecSignature, Body()));

    [Fact]
    public void One_good_signature_among_several_is_enough_so_secrets_can_rotate() =>
        Assert.Equal(WebhookRejection.None, Verifier().Verify(SpecId, SpecTimestamp, $"v1,bm90IGl0 {SpecSignature}", Body()));

    [Fact]
    public void A_changed_body_is_refused() =>
        Assert.Equal(WebhookRejection.BadSignature, Verifier().Verify(SpecId, SpecTimestamp, SpecSignature, Body("{\"test\": 2432232315}")));

    [Fact]
    public void Another_secret_is_refused() =>
        Assert.Equal(WebhookRejection.BadSignature, Verifier("whsec_" + Convert.ToBase64String(new byte[24])).Verify(SpecId, SpecTimestamp, SpecSignature, Body()));

    [Fact]
    public void A_signature_for_another_id_is_refused() =>
        Assert.Equal(WebhookRejection.BadSignature, Verifier().Verify("msg_other", SpecTimestamp, SpecSignature, Body()));

    [Theory]
    [InlineData(null, SpecTimestamp, SpecSignature)]
    [InlineData(SpecId, null, SpecSignature)]
    [InlineData(SpecId, SpecTimestamp, null)]
    [InlineData(SpecId, SpecTimestamp, "")]
    public void An_unsigned_event_is_refused(string? id, string? timestamp, string? signature) =>
        Assert.Equal(WebhookRejection.MissingHeaders, Verifier().Verify(id, timestamp, signature, Body()));

    [Theory]
    [InlineData(-301)]
    [InlineData(301)]
    public void An_event_more_than_five_minutes_off_is_refused_as_a_replay(int seconds) =>
        Assert.Equal(WebhookRejection.Stale, Verifier(clockOffsetSeconds: seconds).Verify(SpecId, SpecTimestamp, SpecSignature, Body()));

    [Theory]
    [InlineData("not-a-number")]
    [InlineData("-5")]
    [InlineData("99999999999999999999")]
    public void A_nonsense_timestamp_is_refused(string timestamp) =>
        Assert.Equal(WebhookRejection.Stale, Verifier().Verify(SpecId, timestamp, SpecSignature, Body()));

    [Fact]
    public void A_signature_that_isnt_v1_or_base64_is_refused() =>
        Assert.Equal(WebhookRejection.BadSignature, Verifier().Verify(SpecId, SpecTimestamp, "v2,abc v1,***", Body()));

    [Fact]
    public void A_secret_without_the_whsec_prefix_is_used_as_text_as_flock_does()
    {
        var signature = "v1," + Convert.ToBase64String(WebhookVerifier.Sign("plain secret", SpecId, SpecTimestamp, Body()));
        Assert.Equal(WebhookRejection.None, Verifier("plain secret").Verify(SpecId, SpecTimestamp, signature, Body()));
    }
}
