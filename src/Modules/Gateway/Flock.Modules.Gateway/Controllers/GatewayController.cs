using Flock.Modules.Gateway.Services;
using Flock.Modules.Identity.Contracts;
using Flock.Providers.Sdk;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace Flock.Modules.Gateway.Controllers;

/// <summary>Settings under <c>Gateway</c>.</summary>
public sealed class GatewayOptions
{
    public const string Section = "Gateway";

    /// <summary>The address package managers use for flock, when it differs from what requests show (behind a proxy).</summary>
    public Uri? PublicBaseUrl { get; set; }
}

/// <summary>
/// The gate: package managers point their registry at <c>/{ecosystem}/</c>; container clients pull from
/// <c>/v2/{ecosystem}/</c>, as the OCI Distribution API requires. Every answer is a decision; there is
/// no path that serves a package without one.
/// </summary>
[ApiController]
[Authorize(Policy = FlockPolicies.ReadFlock)]
[Route("{ecosystem:flockecosystem}/{**path}")]
[Route("v2/{ecosystem:flockregistry}/{**path}")]
public sealed class GatewayController(IGatewayService gateway, IOptions<GatewayOptions> options) : ControllerBase
{
    /// <summary>The Distribution API version header every registry answer carries.</summary>
    public const string RegistryVersionHeader = "Docker-Distribution-API-Version";

    [HttpGet]
    [HttpHead]
    public async Task Get(string ecosystem, string? path, CancellationToken cancellationToken)
    {
        var provider = gateway.FindProvider(ecosystem)
            ?? throw new InvalidOperationException($"The route constraint let through '{ecosystem}', which has no provider.");

        var baseUrl = options.Value.PublicBaseUrl is { } configured
            ? new Uri(configured, $"{provider.Ecosystem}/")
            : new Uri($"{Request.Scheme}://{Request.Host}{Request.PathBase}/{provider.Ecosystem}/");
        var context = new GatewayContext(baseUrl, Request.Headers.Accept.ToString());

        Response.Headers.CacheControl = "no-store";
        if (provider.UsesDistributionApi)
        {
            Response.Headers[RegistryVersionHeader] = "registry/2.0";
        }

        var outcome = await gateway.HandleAsync(provider, path ?? string.Empty, context, cancellationToken);
        switch (outcome)
        {
            case ServeMetadata metadata:
                Response.ContentType = metadata.ContentType;
                Response.ContentLength = metadata.Content.Length;
                if (!HttpMethods.IsHead(Request.Method))
                {
                    await Response.Body.WriteAsync(metadata.Content, cancellationToken);
                }

                break;
            case ServeArtifact artifact:
                await StreamAsync(provider, artifact, cancellationToken);
                break;
            case Refused refused:
                await RefuseAsync(provider, refused.Status, refused.Code, refused.Title, refused.Detail);
                break;
        }
    }

    private async Task StreamAsync(IEcosystemProvider provider, ServeArtifact serve, CancellationToken cancellationToken)
    {
        await using var artifact = serve.Artifact;
        Response.ContentType = artifact.ContentType;
        Response.ContentLength = artifact.Length;
        foreach (var (name, value) in artifact.Headers)
        {
            Response.Headers[name] = value;
        }

        // A HEAD says what would be served; no bytes leave, so there is nothing to verify.
        if (HttpMethods.IsHead(Request.Method))
        {
            return;
        }

        if (await VerifiedCopy.CopyAsync(artifact.Content, Response.Body, serve.Expected, cancellationToken))
        {
            return;
        }

        await gateway.ReportDownloadMismatchAsync(provider.Ecosystem, serve.Purl, serve.Expected, cancellationToken);
        if (Response.HasStarted)
        {
            // Part was sent before the hash was known; cut the connection so the client never gets it whole.
            HttpContext.Abort();
            return;
        }

        Response.ContentLength = null;
        await RefuseAsync(provider, 502, "gateway.integrity-mismatch", "Integrity mismatch",
            $"Upstream bytes for {serve.Purl} don't match the hash recorded at approval. Nothing was served.");
    }

    private async Task RefuseAsync(IEcosystemProvider provider, int status, string code, string title, string detail)
    {
        foreach (var name in new[] { "Docker-Content-Digest", HeaderNames.ContentLength })
        {
            Response.Headers.Remove(name);
        }

        var problem = ProblemDetailsFactory.CreateProblemDetails(
            HttpContext, status, title, $"https://github.com/tnbozman/flock/blob/main/docs/errors.md#{code}", detail);
        problem.Extensions["code"] = code;

        // npm, pip and NuGet print an "error" field when one is there.
        problem.Extensions["error"] = detail;

        // Container clients print the registry's "errors" (the Distribution API's error format).
        if (provider.UsesDistributionApi)
        {
            problem.Extensions["errors"] = new[] { new RegistryError(RegistryCode(status, code), detail, new { code }) };
        }

        Response.StatusCode = status;
        await Response.WriteAsJsonAsync(problem, (System.Text.Json.JsonSerializerOptions?)null, "application/problem+json", HttpContext.RequestAborted);
    }

    private static string RegistryCode(int status, string code) => code switch
    {
        "gateway.not-in-flock" => "NAME_UNKNOWN",
        "gateway.missing-upstream" => "MANIFEST_UNKNOWN",
        "gateway.unsupported" => "UNSUPPORTED",
        _ when status == 403 => "DENIED",
        _ => "UNAVAILABLE",
    };

    private sealed record RegistryError(
        [property: System.Text.Json.Serialization.JsonPropertyName("code")] string Code,
        [property: System.Text.Json.Serialization.JsonPropertyName("message")] string Message,
        [property: System.Text.Json.Serialization.JsonPropertyName("detail")] object Detail);
}

/// <summary>
/// The Distribution API's base endpoint: container clients call <c>GET /v2/</c> first to learn that this
/// is a registry and how to sign in (Basic, with a personal access token as the password).
/// </summary>
[ApiController]
[Authorize(Policy = FlockPolicies.ReadFlock)]
[Route("v2")]
public sealed class RegistryBaseController : ControllerBase
{
    [HttpGet]
    [HttpHead]
    public IActionResult Get()
    {
        Response.Headers[GatewayController.RegistryVersionHeader] = "registry/2.0";
        Response.Headers.CacheControl = "no-store";
        return new JsonResult(new { });
    }
}

/// <summary>Matches only ecosystems that have a provider, so <c>/{ecosystem}/</c> never shadows the web app's routes.</summary>
public sealed class EcosystemRouteConstraint(IEnumerable<IEcosystemProvider> providers) : IRouteConstraint
{
    public const string Name = "flockecosystem";

    public bool Match(HttpContext? httpContext, IRouter? route, string routeKey, RouteValueDictionary values, RouteDirection routeDirection) =>
        values.TryGetValue(routeKey, out var value) && value is string ecosystem
        && providers.Any(p => string.Equals(p.Ecosystem, ecosystem, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Matches only ecosystems whose provider speaks the OCI Distribution API, for <c>/v2/{ecosystem}/</c>.</summary>
public sealed class RegistryRouteConstraint(IEnumerable<IEcosystemProvider> providers) : IRouteConstraint
{
    public const string Name = "flockregistry";

    public bool Match(HttpContext? httpContext, IRouter? route, string routeKey, RouteValueDictionary values, RouteDirection routeDirection) =>
        values.TryGetValue(routeKey, out var value) && value is string ecosystem
        && providers.Any(p => p.UsesDistributionApi && string.Equals(p.Ecosystem, ecosystem, StringComparison.OrdinalIgnoreCase));
}
