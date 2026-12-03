using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Flock.Modules.Catalogue.Contracts;
using Flock.Tests.Fixtures;

namespace Flock.Host.Tests;

/// <summary>
/// Personal access tokens for package managers on laptops: long-lived enough for .npmrc, read-only,
/// revocable, and never a way to do more than install.
/// </summary>
public sealed class AccessTokenTests : IAsyncLifetime
{
    private readonly FlockHostFactory _host = new();

    public async Task InitializeAsync()
    {
        _ = _host.Server;
        await _host.RecordAsync("npm", "left-pad", "1.3.0", PackageState.Approved, RecordedUpstream.LeftPad130Integrity);
    }

    public Task DisposeAsync()
    {
        _host.Dispose();
        return Task.CompletedTask;
    }

    private HttpClient Dev() => _host.CreateClient(TestTokens.Keycloak("dev", "flock.reader", "flock.developer"));

    private HttpClient WithToken(string token)
    {
        var client = _host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private async Task<(string Id, string Token)> CreateAsync(HttpClient client, int days = 30)
    {
        var response = await client.PostAsJsonAsync(new Uri("/api/v1/tokens", UriKind.Relative), new { name = "laptop", days });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return (body.GetProperty("id").GetString()!, body.GetProperty("token").GetString()!);
    }

    [Fact]
    public async Task A_personal_token_installs_through_the_gate()
    {
        var (_, token) = await CreateAsync(Dev());

        Assert.StartsWith("flock_", token, StringComparison.Ordinal);
        var tarball = await WithToken(token).GetAsync(new Uri("/npm/left-pad/-/left-pad-1.3.0.tgz", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, tarball.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await WithToken(token).GetAsync(new Uri("/api/v1/status?purl=pkg:npm/left-pad@1.3.0", UriKind.Relative))).StatusCode);
    }

    [Fact]
    public async Task A_personal_token_only_reads()
    {
        var (_, token) = await CreateAsync(Dev());

        var request = await WithToken(token).PostAsJsonAsync(new Uri("/api/v1/requests", UriKind.Relative), new { ecosystem = "npm", project = "x", justification = "y", lockfile = "{}" });
        var another = await WithToken(token).PostAsJsonAsync(new Uri("/api/v1/tokens", UriKind.Relative), new { name = "chain", days = 90 });
        var me = await WithToken(token).GetFromJsonAsync<JsonElement>("/api/v1/me");

        Assert.Equal(HttpStatusCode.Forbidden, request.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, another.StatusCode);
        Assert.Equal(["flock.reader"], me.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
    }

    [Fact]
    public async Task The_token_is_shown_once_and_listed_without_it()
    {
        var (id, token) = await CreateAsync(Dev());

        var list = await Dev().GetFromJsonAsync<JsonElement>("/api/v1/tokens");

        var listed = Assert.Single(list.EnumerateArray());
        Assert.Equal(id, listed.GetProperty("id").GetString());
        Assert.False(listed.TryGetProperty("token", out _));
        Assert.DoesNotContain(token, listed.GetRawText(), StringComparison.Ordinal);
        Assert.StartsWith(listed.GetProperty("prefix").GetString()!, token, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_revoked_token_stops_working()
    {
        var (id, token) = await CreateAsync(Dev());

        Assert.Equal(HttpStatusCode.NoContent, (await Dev().DeleteAsync(new Uri($"/api/v1/tokens/{id}", UriKind.Relative))).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await WithToken(token).GetAsync(new Uri("/npm/left-pad", UriKind.Relative))).StatusCode);
    }

    [Fact]
    public async Task Someone_else_cannot_revoke_your_token()
    {
        var (id, token) = await CreateAsync(Dev());
        var other = _host.CreateClient(TestTokens.Keycloak("mallory", "flock.reader"));

        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync(new Uri($"/api/v1/tokens/{id}", UriKind.Relative))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await WithToken(token).GetAsync(new Uri("/api/v1/status?purl=pkg:npm/left-pad@1.3.0", UriKind.Relative))).StatusCode);
    }

    [Fact]
    public async Task Losing_every_role_revokes_your_tokens_at_your_next_sign_in()
    {
        var (_, token) = await CreateAsync(Dev());

        Assert.Equal(HttpStatusCode.OK, (await _host.CreateClient(TestTokens.Keycloak("dev")).GetAsync(new Uri("/api/v1/me", UriKind.Relative))).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await WithToken(token).GetAsync(new Uri("/npm/left-pad", UriKind.Relative))).StatusCode);
    }

    [Theory]
    [InlineData("flock_not-a-real-token")]
    [InlineData("flock_")]
    public async Task An_unknown_token_is_unauthenticated(string token)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await WithToken(token).GetAsync(new Uri("/npm/left-pad", UriKind.Relative))).StatusCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(91)]
    public async Task Tokens_last_between_one_and_ninety_days(int days)
    {
        var response = await Dev().PostAsJsonAsync(new Uri("/api/v1/tokens", UriKind.Relative), new { name = "laptop", days });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Someone_without_a_role_cannot_create_one()
    {
        var newcomer = _host.CreateClient(TestTokens.Keycloak("newcomer"));

        var response = await newcomer.PostAsJsonAsync(new Uri("/api/v1/tokens", UriKind.Relative), new { name = "laptop", days = 30 });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
