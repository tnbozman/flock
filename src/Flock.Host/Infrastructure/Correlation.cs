using Flock.BuildingBlocks.Events;

namespace Flock.Host.Infrastructure;

/// <summary>
/// Reads <c>X-Correlation-Id</c> from the request, or starts one, and echoes it on
/// the response so a caller can quote it. Every event raised in the request carries it.
/// </summary>
public sealed class CorrelationIdMiddleware(RequestDelegate next)
{
    public const string Header = "X-Correlation-Id";

    public Task InvokeAsync(HttpContext context)
    {
        var id = context.Request.Headers[Header].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(id) || id.Length > 128)
        {
            id = Guid.NewGuid().ToString("N");
        }

        context.Items[Header] = id;
        context.Response.Headers[Header] = id;
        using (context.RequestServices.GetRequiredService<ILogger<CorrelationIdMiddleware>>()
                   .BeginScope(new Dictionary<string, object> { ["CorrelationId"] = id }))
        {
            return next(context);
        }
    }
}

/// <summary>The correlation id of the current HTTP request.</summary>
public sealed class HttpCorrelationContext(IHttpContextAccessor accessor) : ICorrelationContext
{
    public string CorrelationId =>
        accessor.HttpContext?.Items[CorrelationIdMiddleware.Header] as string ?? Guid.NewGuid().ToString("N");
}
