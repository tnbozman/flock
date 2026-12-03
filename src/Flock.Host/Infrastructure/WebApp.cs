using Flock.BuildingBlocks.Mediator;
using Flock.Modules.Identity.Contracts;

namespace Flock.Host.Infrastructure;

/// <summary>Serves the Vue web app from <c>wwwroot</c> when it's there (the container image always has it).</summary>
public static class WebApp
{
    private static bool IsPresent(WebApplication app) =>
        app.Environment.WebRootFileProvider.GetFileInfo("index.html").Exists;

    public static WebApplication UseFlockWebApp(this WebApplication app)
    {
        if (IsPresent(app))
        {
            app.UseDefaultFiles();
            app.UseStaticFiles();
        }

        return app;
    }

    /// <summary>
    /// Sends the web app's own routes (such as <c>/review</c>) to <c>index.html</c>. Unknown
    /// <c>/api</c> paths stay a 404 problem rather than turning into a page.
    /// </summary>
    public static WebApplication MapFlockWebAppFallback(this WebApplication app)
    {
        app.Map("/api/{**rest}", () => Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "Not found"))
            .AllowAnonymous();

        if (IsPresent(app))
        {
            app.MapFallbackToFile("index.html").AllowAnonymous();
        }

        return app;
    }
}

/// <summary>
/// Security headers on every response. The Content-Security-Policy lets the web app talk only
/// to flock and to the configured identity providers.
/// </summary>
public sealed class SecurityHeadersMiddleware(RequestDelegate next)
{
    private string? _policy;

    public async Task InvokeAsync(HttpContext context)
    {
        _policy ??= await BuildPolicyAsync(context);

        var headers = context.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers.XFrameOptions = "DENY";
        headers["Referrer-Policy"] = "no-referrer";
        headers["Cross-Origin-Opener-Policy"] = "same-origin";
        headers.ContentSecurityPolicy = _policy;
        await next(context);
    }

    private static async Task<string> BuildPolicyAsync(HttpContext context)
    {
        var origins = await context.RequestServices.GetRequiredService<ISender>()
            .SendAsync(new GetSignInOrigins(), context.RequestAborted);
        var connect = string.Join(' ', origins.Prepend("'self'"));

        // PrimeVue's styled mode injects its theme as <style> elements, hence 'unsafe-inline' for styles only.
        return $"default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; " +
               $"font-src 'self' data:; connect-src {connect}; frame-ancestors 'none'; " +
               "base-uri 'self'; form-action 'self'; object-src 'none'";
    }
}
