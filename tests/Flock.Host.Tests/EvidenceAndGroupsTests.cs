using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Flock.Modules.Assurance.Services;
using Flock.Modules.Catalogue.Contracts;
using Flock.Tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;

namespace Flock.Host.Tests;

/// <summary>
/// Sprint 12's demo, kept as a regression test. An admin registers an application, a developer's request shows
/// up under it in Insights, and a cyber lead approves the review policy as the risk profile. A download whose
/// bytes don't match their approval is refused; once the day is over it seals as a failed
/// <c>supplychain.gate.hash_verified</c>, signed, and a GRC collector (which can read nothing else) fetches it
/// and verifies the signature with the published key.
/// </summary>
public sealed class EvidenceAndGroupsTests : IAsyncLifetime
{
    private readonly FlockHostFactory _host = new();

    public async Task InitializeAsync()
    {
        _host.Settings["Assurance:Signing:Ephemeral"] = "true";
        _ = _host.Server;
        await _host.RecordAsync("npm", "tampered", "1.0.0", PackageState.Approved, RecordedUpstream.LeftPad130Integrity);
        _host.Upstream.Bytes("/tampered/-/tampered-1.0.0.tgz", Encoding.UTF8.GetBytes("not what was approved"));
    }

    public Task DisposeAsync()
    {
        _host.Dispose();
        return Task.CompletedTask;
    }

    private HttpClient Dev() => _host.CreateClient(TestTokens.Keycloak("dev", "flock.reader", "flock.developer"));

    private HttpClient Lead() => _host.CreateClient(TestTokens.Keycloak("shepherd", "flock.reader", "flock.team-lead"));

    private HttpClient Admin() => _host.CreateClient(TestTokens.Keycloak("admin", "flock.admin"));

    private HttpClient Cyber() => _host.CreateClient(TestTokens.Keycloak("cy", "flock.cyber-lead"));

    /// <summary>A GRC collector, signed in with client credentials as a service account.</summary>
    private HttpClient Collector() => _host.CreateClient(TestTokens.Keycloak("service-account-evidence-hound", "flock.evidence-collector"));

    private static Uri Path(string path) => new(path, UriKind.Relative);

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"expected {expected}, got {response.StatusCode}: {body}");
        return JsonElement.Parse(body);
    }

    private static string Today(DateTimeOffset now) => now.UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task A_day_with_an_integrity_mismatch_seals_as_a_failed_check_that_a_collector_verifies()
    {
        // An admin registers Billing; only admins create groups.
        var billing = new { key = "billing", name = "Billing", kind = "application", criticality = "high", internetFacing = true, environments = new[] { "production" }, projects = new[] { "billing-web" }, repositories = new[] { "github.com/acme/billing" } };
        Assert.Equal(HttpStatusCode.Forbidden, (await Dev().PostAsJsonAsync(Path("/api/v1/groups"), billing)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Lead().PostAsJsonAsync(Path("/api/v1/groups"), billing)).StatusCode);
        var created = await Json(await Admin().PostAsJsonAsync(Path("/api/v1/groups"), billing), HttpStatusCode.Created);
        Assert.True(created.GetProperty("canManage").GetBoolean());

        // A team lead whose team doesn't own it can't change it; everyone sees it.
        Assert.Equal(HttpStatusCode.Forbidden, (await Lead().PutAsJsonAsync(Path("/api/v1/groups/billing"), billing)).StatusCode);
        var seen = await Json(await Dev().GetAsync(Path("/api/v1/groups")), HttpStatusCode.OK);
        Assert.Equal(["billing-web"], seen[0].GetProperty("projects").EnumerateArray().Select(p => p.GetString()));
        Assert.False(seen[0].GetProperty("canManage").GetBoolean());

        // A developer's request for billing-web counts in Billing's Insights; another project's doesn't.
        var lockfile = await File.ReadAllTextAsync(RecordedUpstream.Fixture("npm", "package-lock.json"));
        await Json(await Dev().PostAsJsonAsync(Path("/api/v1/requests"), new { ecosystem = "npm", project = "billing-web", justification = "Invoices", lockfile }), HttpStatusCode.Created);
        var dashboard = await Json(await Dev().GetAsync(Path("/api/v1/insights/dashboard?days=7&group=billing")), HttpStatusCode.OK);
        Assert.Equal(1, dashboard.GetProperty("requests").GetProperty("submitted").GetInt32());
        Assert.Equal("billing", dashboard.GetProperty("group").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await Dev().GetAsync(Path("/api/v1/insights/dashboard?group=nope"))).StatusCode);

        // A cyber lead approves the review policy in force as the risk profile; nobody else can.
        Assert.Equal(HttpStatusCode.Forbidden, (await Admin().PostAsync(Path("/api/v1/evidence/risk-profile"), null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Collector().PostAsync(Path("/api/v1/evidence/risk-profile"), null)).StatusCode);
        var profile = await Json(await Cyber().PostAsync(Path("/api/v1/evidence/risk-profile"), null), HttpStatusCode.OK);
        Assert.True(profile.GetProperty("matches").GetBoolean());

        // The flock is scanned for advisories, as the hourly watch would.
        await Json(await Cyber().PostAsync(Path("/api/v1/advisories/scan"), null), HttpStatusCode.OK);

        // The gate refuses bytes that don't match their approval.
        Assert.Equal(HttpStatusCode.BadGateway, (await Dev().GetAsync(Path("/npm/tampered/-/tampered-1.0.0.tgz"))).StatusCode);
        var today = Today(_host.Clock.GetUtcNow());
        var live = await Json(await Cyber().GetAsync(Path($"/api/v1/evidence/days/{today}/checks")), HttpStatusCode.OK);
        Assert.False(live.GetProperty("sealed").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await Collector().GetAsync(Path($"/api/v1/evidence/days/{today}"))).StatusCode);

        // The day ends and is sealed.
        _host.Clock.Offset = TimeSpan.FromDays(1);
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            Assert.True(await scope.ServiceProvider.GetRequiredService<IEvidenceService>().SealDueAsync(default) >= 1);
        }

        // The collector reads the evidence and nothing else.
        Assert.Equal(HttpStatusCode.Forbidden, (await Collector().GetAsync(Path("/api/v1/requests"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Collector().GetAsync(Path("/api/v1/insights/audit"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Dev().GetAsync(Path($"/api/v1/evidence/days/{today}/checks"))).StatusCode);
        var days = await Json(await Collector().GetAsync(Path("/api/v1/evidence/days")), HttpStatusCode.OK);
        var day = days.EnumerateArray().Single(d => d.GetProperty("date").GetString() == today);
        Assert.Equal(1, day.GetProperty("failed").GetInt32());
        var checks = await Json(await Collector().GetAsync(Path($"/api/v1/evidence/days/{today}/checks")), HttpStatusCode.OK);
        Assert.True(checks.GetProperty("sealed").GetBoolean());
        var hash = checks.GetProperty("checks").EnumerateArray().Single(c => c.GetProperty("id").GetString() == "supplychain.gate.hash_verified");
        Assert.Equal("fail", hash.GetProperty("outcome").GetString());
        Assert.Equal("pass", checks.GetProperty("checks").EnumerateArray().Single(c => c.GetProperty("id").GetString() == "supplychain.policy.matches_profile").GetProperty("outcome").GetString());

        // Billing's view counts the request but not the mismatch: no request put tampered in Billing.
        var scoped = await Json(await Collector().GetAsync(Path($"/api/v1/evidence/days/{today}/checks?group=billing")), HttpStatusCode.OK);
        Assert.Equal(1, scoped.GetProperty("counts").GetProperty("requestsSubmitted").GetInt32());
        Assert.Equal(0, scoped.GetProperty("counts").GetProperty("integrityMismatches").GetInt32());

        // Anyone can fetch the key and the schema; the signed day verifies with the key.
        using var anonymous = _host.CreateClient();
        var keys = await Json(await anonymous.GetAsync(Path("/api/v1/evidence/keys")), HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync(Path("/api/v1/evidence/schemas/checks-v1.json"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Path("/api/v1/evidence/days"))).StatusCode);
        var envelope = await Json(await Collector().GetAsync(Path($"/api/v1/evidence/days/{today}")), HttpStatusCode.OK);
        var payload = Convert.FromBase64String(envelope.GetProperty("payload").GetString()!);
        var signature = envelope.GetProperty("signatures")[0];
        Assert.Equal(keys[0].GetProperty("keyId").GetString(), signature.GetProperty("keyid").GetString());
        using var key = ECDsa.Create();
        key.ImportFromPem(keys[0].GetProperty("publicKeyPem").GetString());
        var pae = Encoding.UTF8.GetBytes($"DSSEv1 28 application/vnd.in-toto+json {payload.Length} ").Concat(payload).ToArray();
        Assert.True(key.VerifyData(pae, Convert.FromBase64String(signature.GetProperty("sig").GetString()!), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
        Assert.Equal(day.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(payload)));

        // Who registered Billing, who approved the risk profile, and the seal are all in the audit trail.
        var trail = await Json(await Cyber().GetAsync(Path("/api/v1/insights/audit?type=flock.assurance.")), HttpStatusCode.OK);
        Assert.Equal(
            ["flock.assurance.day-sealed.v1", "flock.assurance.group-changed.v1", "flock.assurance.risk-profile-approved.v1"],
            trail.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("type").GetString()).Distinct().Order(StringComparer.Ordinal));
    }
}
