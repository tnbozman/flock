using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Flock.Host.Infrastructure;

/// <summary>
/// Turns any unhandled exception into an RFC 9457 problem response carrying the
/// trace id, and logs it once with a stable event id. Expected failures never get
/// here: services return them as results.
/// </summary>
public sealed partial class GlobalExceptionHandler(
    IProblemDetailsService problemDetails,
    ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var (status, title) = exception switch
        {
            OperationCanceledException when httpContext.RequestAborted.IsCancellationRequested => (499, "Client closed request"),
            BadHttpRequestException => (StatusCodes.Status400BadRequest, "Bad request"),
            _ => (StatusCodes.Status500InternalServerError, "Unexpected error"),
        };

        LogUnhandled(logger, exception, httpContext.Request.Method, httpContext.Request.Path, status);

        httpContext.Response.StatusCode = status;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = new ProblemDetails
            {
                Status = status,
                Title = title,
                Type = "https://github.com/tnbozman/flock/blob/main/docs/errors.md#unexpected",
                Detail = "flock hit an error it didn't expect. Quote the traceId when you report it.",
            },
        });
    }

    [LoggerMessage(EventId = 9000, Level = LogLevel.Error, Message = "Unhandled exception on {Method} {Path}, returning {Status}")]
    private static partial void LogUnhandled(ILogger logger, Exception exception, string method, string path, int status);
}
