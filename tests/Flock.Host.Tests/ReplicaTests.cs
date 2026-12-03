using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Flock.BuildingBlocks.Data;
using Flock.BuildingBlocks.Mediator;
using Flock.Modules.Advisories.Services;
using Flock.Modules.Catalogue.Contracts;
using Flock.Tests.Fixtures;
using Microsoft.Extensions.DependencyInjection;

namespace Flock.Host.Tests;

/// <summary>
/// Sprint 8: flock is stateless, so it scales out. Two replicas share one database: a decision,
/// a token or the watch's status made on one is seen on the other, every scheduled job runs on one
/// replica at a time, and each replica says it's ready only while it can reach the database.
/// </summary>
public sealed class ReplicaTests : IAsyncLifetime
{
    private const string LeftPad120 = "sha512-OQadpCyFCT/VLniZQgym8d3/ofIJtuZyw2ibsVeIUOexKgW/osn8+mMFJbwGMPeDC4GnLzD8q115WPCDx4YRWg==";

    private readonly FlockHostFactory _a = new();
    private FlockHostFactory _b = null!;

    public Task InitializeAsync()
    {
        _ = _a.Server;
        _b = _a.Replica();
        _ = _b.Server;
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _b.Dispose();
        _a.Dispose();
        return Task.CompletedTask;
    }

    private static HttpClient Dev(FlockHostFactory host) => host.CreateClient(TestTokens.Keycloak("dev", "flock.reader", "flock.developer"));

    private static Uri Path(string path) => new(path, UriKind.Relative);

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"expected {expected}, got {response.StatusCode}: {body}");
        return JsonElement.Parse(body);
    }

    [Fact]
    public async Task A_version_approved_through_one_replica_installs_through_the_other()
    {
        await _a.RecordAsync("npm", "left-pad", "1.2.0", PackageState.Approved, LeftPad120);
        var lockfile = "{\"lockfileVersion\":3,\"packages\":{\"\":{\"dependencies\":{\"left-pad\":\"1.3.0\"}}," +
            "\"node_modules/left-pad\":{\"version\":\"1.3.0\",\"resolved\":\"https://registry.npmjs.org/left-pad/-/left-pad-1.3.0.tgz\",\"integrity\":\"" + RecordedUpstream.LeftPad130Integrity + "\"}}}";

        var submitted = await Json(await Dev(_a).PostAsJsonAsync(Path("/api/v1/requests"), new { ecosystem = "npm", project = "billing-web", justification = "Padding invoice numbers", lockfile }), HttpStatusCode.Created);
        Assert.Equal("Approved", submitted.GetProperty("summary").GetProperty("status").GetString());

        var request = await Json(await Dev(_b).GetAsync(Path($"/api/v1/requests/{submitted.GetProperty("summary").GetProperty("id").GetGuid()}")), HttpStatusCode.OK);
        Assert.Equal("Approved", request.GetProperty("summary").GetProperty("status").GetString());
        var tarball = await Dev(_b).GetAsync(Path("/npm/left-pad/-/left-pad-1.3.0.tgz"));
        Assert.Equal(HttpStatusCode.OK, tarball.StatusCode);
        Assert.Equal(RecordedUpstream.LeftPad130Integrity, RecordedUpstream.Sha512(await tarball.Content.ReadAsByteArrayAsync()));
    }

    [Fact]
    public async Task A_token_made_on_one_replica_works_on_the_other_and_revoking_it_anywhere_ends_it()
    {
        await _a.RecordAsync("npm", "left-pad", "1.3.0", PackageState.Approved, RecordedUpstream.LeftPad130Integrity);
        var made = await Json(await Dev(_a).PostAsJsonAsync(Path("/api/v1/tokens"), new { name = "ci", days = 30 }), HttpStatusCode.Created);
        var token = made.GetProperty("token").GetString()!;

        using var withToken = _b.CreateClient(token);
        Assert.Equal(HttpStatusCode.OK, (await withToken.GetAsync(Path("/npm/left-pad/-/left-pad-1.3.0.tgz"))).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await Dev(_b).DeleteAsync(Path($"/api/v1/tokens/{made.GetProperty("id").GetString()}"))).StatusCode);
        using var onA = _a.CreateClient(token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await onA.GetAsync(Path("/npm/left-pad/-/left-pad-1.3.0.tgz"))).StatusCode);
    }

    [Fact]
    public async Task The_watch_runs_on_one_replica_and_every_replica_reports_it()
    {
        Assert.True(await _a.Services.GetRequiredService<IFlockWatch>().RunAsync(CancellationToken.None));
        Assert.False(await _b.Services.GetRequiredService<IFlockWatch>().RunAsync(CancellationToken.None));

        var onA = await Json(await Dev(_a).GetAsync(Path("/api/v1/advisories/watch")), HttpStatusCode.OK);
        var onB = await Json(await Dev(_b).GetAsync(Path("/api/v1/advisories/watch")), HttpStatusCode.OK);
        Assert.Equal(JsonValueKind.String, onB.GetProperty("lastRunAt").ValueKind);
        Assert.Equal(onA.GetProperty("lastRunAt").GetDateTimeOffset(), onB.GetProperty("lastRunAt").GetDateTimeOffset());
        Assert.Equal(onA.GetProperty("lastResult").GetRawText(), onB.GetProperty("lastResult").GetRawText());
    }

    [Theory]
    [InlineData("advisories")]
    [InlineData("notifications")]
    [InlineData("catalogue")]
    public async Task Each_scheduled_job_is_held_by_one_replica(string schema)
    {
        await using var a = _a.Services.CreateAsyncScope();
        await using var b = _b.Services.CreateAsyncScope();

        Assert.True(await a.ServiceProvider.GetRequiredKeyedService<IJobLease>(schema).TryClaimAsync("test.job", TimeSpan.FromMinutes(5), CancellationToken.None));
        Assert.False(await b.ServiceProvider.GetRequiredKeyedService<IJobLease>(schema).TryClaimAsync("test.job", TimeSpan.FromMinutes(5), CancellationToken.None));
    }

    [Fact]
    public async Task The_nightly_head_count_is_claimed_through_the_catalogue_by_one_replica()
    {
        await using var a = _a.Services.CreateAsyncScope();
        await using var b = _b.Services.CreateAsyncScope();

        Assert.True(await a.ServiceProvider.GetRequiredService<ISender>().SendAsync(new ClaimJob("gateway.head-count", TimeSpan.FromHours(20)), CancellationToken.None));
        Assert.False(await b.ServiceProvider.GetRequiredService<ISender>().SendAsync(new ClaimJob("gateway.head-count", TimeSpan.FromHours(20)), CancellationToken.None));
    }

    [Fact]
    public async Task Each_replica_is_ready_while_it_reaches_the_database()
    {
        using var client = _b.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Path("/health/ready"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Path("/health/live"))).StatusCode);
    }
}
