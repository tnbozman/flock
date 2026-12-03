using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Flock.Modules.Catalogue.Contracts;

namespace Flock.Host.Tests;

public sealed class HostTests(FlockHostFactory factory) : IClassFixture<FlockHostFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    [Fact]
    public async Task Liveness_endpoint_is_up()
    {
        var response = await factory.CreateClient().GetAsync(new Uri("/health/live", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Catalogue_status_endpoint_is_hosted()
    {
        var response = await factory.CreateClient(TestTokens.Keycloak("reader", "flock.reader")).GetAsync(new Uri("/api/v1/status?purl=pkg:npm/left-pad@1.3.0", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var status = await response.Content.ReadFromJsonAsync<PackageStatus>(Json);
        Assert.Equal(PackageState.Unknown, status!.State);
    }

    [Fact]
    public async Task Expected_errors_are_problem_details_with_a_trace_id()
    {
        var response = await factory.CreateClient(TestTokens.Keycloak("reader", "flock.reader")).GetAsync(new Uri("/api/v1/status?purl=nonsense", UriKind.Relative));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(problem.TryGetProperty("traceId", out _));
    }

    [Fact]
    public async Task Unhandled_exceptions_become_500_problem_details_without_internals()
    {
        var response = await factory.CreateClient().GetAsync(new Uri("/__test/throw", UriKind.Relative));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("traceId", body, StringComparison.Ordinal);
        Assert.DoesNotContain("secret internals", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Correlation_id_is_echoed_or_created()
    {
        var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.Add("X-Correlation-Id", "abc-123");

        var echoed = await client.SendAsync(request);
        var created = await client.GetAsync(new Uri("/health/live", UriKind.Relative));

        Assert.Equal("abc-123", echoed.Headers.GetValues("X-Correlation-Id").Single());
        Assert.False(string.IsNullOrEmpty(created.Headers.GetValues("X-Correlation-Id").Single()));
    }
}
