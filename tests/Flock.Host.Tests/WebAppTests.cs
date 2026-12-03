using System.Net;
using Microsoft.AspNetCore.Hosting;

namespace Flock.Host.Tests;

/// <summary>The host serving the built web app, as it does in the container image.</summary>
public sealed class WebAppHostFactory : IDisposable
{
    private readonly string _webRoot = Directory.CreateTempSubdirectory("flock-web").FullName;

    public WebAppHostFactory()
    {
        File.WriteAllText(Path.Combine(_webRoot, "index.html"), "<!doctype html><title>flock</title><div id=\"app\"></div>");
        Factory = new FlockHostFactory();
        Hosted = Factory.WithWebHostBuilder(b => b.UseWebRoot(_webRoot));
    }

    public FlockHostFactory Factory { get; }

    public Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Hosted { get; }

    public void Dispose()
    {
        Hosted.Dispose();
        Factory.Dispose();
        Directory.Delete(_webRoot, recursive: true);
    }
}

public sealed class WebAppTests(WebAppHostFactory host) : IClassFixture<WebAppHostFactory>
{
    [Theory]
    [InlineData("/")]
    [InlineData("/review")]
    [InlineData("/flock/npm/left-pad")]
    public async Task Web_app_routes_serve_the_app_without_signing_in(string path)
    {
        var response = await host.Hosted.CreateClient().GetAsync(new Uri(path, UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Unknown_api_paths_are_a_404_problem_not_the_app()
    {
        var response = await host.Hosted.CreateClient().GetAsync(new Uri("/api/v1/nope", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Responses_carry_security_headers_that_only_allow_flock_and_its_identity_providers()
    {
        var response = await host.Hosted.CreateClient().GetAsync(new Uri("/", UriKind.Relative));

        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        var csp = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("script-src 'self';", csp, StringComparison.Ordinal);
        Assert.Contains("connect-src 'self' https://login.microsoftonline.com https://keycloak.test;", csp, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", csp, StringComparison.Ordinal);
    }
}
