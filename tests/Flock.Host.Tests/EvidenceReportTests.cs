using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Flock.Modules.Assurance.Data;
using Flock.Modules.Assurance.Services;
using Flock.Modules.Catalogue.Contracts;
using Flock.Tests.Fixtures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Flock.Host.Tests;

/// <summary>
/// Sprint 14: the committee and board report. One line per check across the period, whether every day was sealed,
/// and one line per product in the portfolio (inside its patch windows or not, how late the oldest fix is, risks
/// accepted by criticality), so a board reads products rather than CVEs.
/// </summary>
public sealed class EvidenceReportTests : IAsyncLifetime
{
    private readonly FlockHostFactory _host = new();

    public async Task InitializeAsync()
    {
        _host.Settings["Assurance:Signing:Ephemeral"] = "true";
        _ = _host.Server;
        await _host.RecordAsync("npm", "@types/node", "22.1.0", PackageState.Approved, "sha512-old");
        await _host.RecordAsync("npm", "@types/node", "22.2.0", PackageState.Approved, "sha512-new");
        await _host.RecordAsync("npm", "left-pad", "1.3.0", PackageState.Approved, "sha512-pad");
    }

    public Task DisposeAsync()
    {
        _host.Dispose();
        return Task.CompletedTask;
    }

    private HttpClient Dev() => _host.CreateClient(TestTokens.Keycloak("dev", "flock.reader", "flock.developer"));

    private HttpClient Admin() => _host.CreateClient(TestTokens.Keycloak("admin", "flock.admin"));

    private HttpClient Cyber() => _host.CreateClient(TestTokens.Keycloak("cy", "flock.cyber-lead"));

    private HttpClient Collector() => _host.CreateClient(TestTokens.Keycloak("service-account-evidence-hound", "flock.evidence-collector"));

    private static Uri Path(string path) => new(path, UriKind.Relative);

    private static string Text(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"expected {expected}, got {response.StatusCode}: {body}");
        return JsonElement.Parse(body);
    }

    [Fact]
    public async Task The_board_reads_one_line_per_product_and_sees_every_day_was_sealed()
    {
        // Retail holds Payments (internet-facing, with a release) and Cards (judged from its lockfiles).
        await Json(await Admin().PostAsJsonAsync(Path("/api/v1/groups"), new { key = "retail", name = "Retail", kind = "portfolio", criticality = "high" }), HttpStatusCode.Created);
        await Json(await Admin().PostAsJsonAsync(Path("/api/v1/groups"), new { key = "payments", name = "Payments", kind = "application", parent = "retail", criticality = "high", internetFacing = true, environments = new[] { "production" }, projects = new[] { "payments-api" }, repositories = new[] { "github.com/acme/payments-api" } }), HttpStatusCode.Created);
        await Json(await Admin().PostAsJsonAsync(Path("/api/v1/groups"), new { key = "cards", name = "Cards", kind = "application", parent = "retail", criticality = "low", projects = new[] { "cards-web" } }), HttpStatusCode.Created);
        var sbom = new JsonObject
        {
            ["bomFormat"] = "CycloneDX",
            ["specVersion"] = "1.6",
            ["components"] = new JsonArray(new JsonObject { ["type"] = "library", ["purl"] = "pkg:npm/%40types/node@22.1.0" }, new JsonObject { ["type"] = "library", ["purl"] = "pkg:npm/left-pad@1.3.0" }),
        }.ToJsonString();
        await Json(await Admin().PostAsync(Path("/api/v1/applications/payments/sboms?version=1.0.0"), new StringContent(sbom, Encoding.UTF8, "application/vnd.cyclonedx+json")), HttpStatusCode.Created);
        var lockfile = await File.ReadAllTextAsync(RecordedUpstream.Fixture("npm", "package-lock.json"));
        await Json(await Dev().PostAsJsonAsync(Path("/api/v1/requests"), new { ecosystem = "npm", project = "cards-web", justification = "Cards", lockfile }), HttpStatusCode.Created);

        // Fifteen days go by, each sealed.
        var first = Text(_host.Clock.GetUtcNow());
        _host.Clock.Offset = TimeSpan.FromDays(15);
        var last = Text(_host.Clock.GetUtcNow().AddDays(-1));
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            Assert.Equal(15, await scope.ServiceProvider.GetRequiredService<IEvidenceService>().SealDueAsync(default));
        }

        // Evidence readers read the report; a developer can't.
        Assert.Equal(HttpStatusCode.Forbidden, (await Dev().GetAsync(Path("/api/v1/evidence/report"))).StatusCode);
        var report = await Json(await Cyber().GetAsync(Path("/api/v1/evidence/report")), HttpStatusCode.OK);
        Assert.Equal("flock.evidence.report/v1", report.GetProperty("schema").GetString());
        Assert.Equal(first, report.GetProperty("from").GetString());
        Assert.Equal(last, report.GetProperty("to").GetString());
        var continuity = report.GetProperty("continuity");
        Assert.Equal(15, continuity.GetProperty("expected").GetInt32());
        Assert.Equal(15, continuity.GetProperty("sealed").GetInt32());
        Assert.Empty(continuity.GetProperty("missing").EnumerateArray());
        var egress = report.GetProperty("checks").EnumerateArray().Single(c => c.GetProperty("id").GetString() == "supplychain.egress.bypass_blocked");
        Assert.Equal(15, egress.GetProperty("manual").GetInt32());
        Assert.Equal(15, report.GetProperty("days").GetArrayLength());

        // Retail: Payments is a day past its two-week window; Cards is fine.
        var retail = await Json(await Collector().GetAsync(Path("/api/v1/evidence/report?group=retail")), HttpStatusCode.OK);
        Assert.Equal("portfolio", retail.GetProperty("scope").GetProperty("kind").GetString());
        var products = retail.GetProperty("products").EnumerateArray().ToList();
        Assert.Equal(["cards", "payments"], products.Select(p => p.GetProperty("key").GetString()).Order(StringComparer.Ordinal));
        var payments = products.Single(p => p.GetProperty("key").GetString() == "payments");
        Assert.Equal(1, payments.GetProperty("overdue").GetInt32());
        Assert.Equal(1, payments.GetProperty("oldestOverdueDays").GetInt32());
        Assert.Equal("fail", payments.GetProperty("checks").GetProperty("supplychain.app.fixes_in_window").GetString());
        Assert.Equal("lockfile", products.Single(p => p.GetProperty("key").GetString() == "cards").GetProperty("source").GetString());
        var portfolio = retail.GetProperty("portfolio");
        Assert.Equal(2, portfolio.GetProperty("applications").GetInt32());
        Assert.Equal(1, portfolio.GetProperty("withinWindow").GetInt32());
        Assert.Equal(1, portfolio.GetProperty("oldestOverdueDays").GetInt32());

        // A sealed day goes missing from the database: the report shows the gap.
        var gone = Text(_host.Clock.GetUtcNow().AddDays(-8));
        await using (var scope = _host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AssuranceDbContext>().Days.Where(d => d.Date == gone).ExecuteDeleteAsync();
        }

        var after = await Json(await Collector().GetAsync(Path("/api/v1/evidence/report")), HttpStatusCode.OK);
        Assert.Equal([gone], after.GetProperty("continuity").GetProperty("missing").EnumerateArray().Select(d => d.GetString()));
        Assert.Equal(14, after.GetProperty("continuity").GetProperty("sealed").GetInt32());

        // A period that makes no sense is refused.
        Assert.Equal(HttpStatusCode.BadRequest, (await Collector().GetAsync(Path("/api/v1/evidence/report?from=2026-13-01"))).StatusCode);

        // The schema and the check catalogue are public.
        using var anonymous = _host.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync(Path("/api/v1/evidence/schemas/report-v1.json"))).StatusCode);
        var catalogue = await Json(await anonymous.GetAsync(Path("/api/v1/evidence/catalogue")), HttpStatusCode.OK);
        Assert.Equal(17, catalogue.GetProperty("checks").GetArrayLength());
    }
}
