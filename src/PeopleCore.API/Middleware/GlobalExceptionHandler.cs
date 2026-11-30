using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using PeopleCore.Application.Common.Exceptions;
using PeopleCore.Domain.Exceptions;

namespace PeopleCore.API.Middleware;

/// <summary>
/// Maps exceptions to RFC 7807 problem details with a consistent shape:
/// <c>{ type, title, status, detail, instance, traceId, code?, errors? }</c>.
/// Unexpected errors return a generic 500 message; details are only logged server-side.
/// </summary>
public sealed class GlobalExceptionHandler(IProblemDetailsService problemDetails, ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        (int Status, string Title, string Detail, string Code, IReadOnlyDictionary<string, string[]>? Errors) mapped = exception switch
        {
            AppValidationException v => (StatusCodes.Status400BadRequest, "Validation failed", v.Message, "validation_error", v.Errors),
            UnauthorizedException u => (StatusCodes.Status401Unauthorized, "Unauthorized", u.Message, "unauthorized", null),
            ForbiddenAccessException f => (StatusCodes.Status403Forbidden, "Forbidden", f.Message, "forbidden", null),
            NotFoundException n => (StatusCodes.Status404NotFound, "Not found", n.Message, "not_found", null),
            ConflictException c => (StatusCodes.Status409Conflict, "Conflict", c.Message, "conflict", null),
            DomainException d => (StatusCodes.Status422UnprocessableEntity, "Business rule violation", d.Message, d.Code, null),
            BadHttpRequestException b => (b.StatusCode, "Bad request", "The request could not be read.", "bad_request", null),
            OperationCanceledException when context.RequestAborted.IsCancellationRequested =>
                (499, "Client closed request", "The request was cancelled.", "cancelled", null),
            _ => (StatusCodes.Status500InternalServerError, "Server error", "An unexpected error occurred.", "server_error", null)
        };
        var (status, title, detail, code, errors) = mapped;

        if (status >= 500) logger.LogError(exception, "Unhandled exception for {Method} {Path}", context.Request.Method, context.Request.Path);
        else logger.LogInformation("Request failed with {Status} ({Code}) for {Method} {Path}", status, code, context.Request.Method, context.Request.Path);

        context.Response.StatusCode = status;
        var problem = new ProblemDetails
        {
            Status = status,
            Title = title,
            Detail = detail,
            Type = $"https://httpstatuses.io/{status}",
            Instance = context.Request.Path
        };
        problem.Extensions["code"] = code;
        if (errors is not null) problem.Extensions["errors"] = errors;

        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = problem,
            Exception = exception
        });
    }
}

/// <summary>Adds conservative security headers to every response.</summary>
public sealed class SecurityHeadersMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        var headers = context.Response.Headers;
        headers["X-Content-Type-Options"] = "nosniff";
        headers["X-Frame-Options"] = "DENY";
        headers["Referrer-Policy"] = "no-referrer";
        headers["Cache-Control"] = "no-store";
        return next(context);
    }
}

/// <summary>Structured request log: method, path, status, duration and caller id — never bodies, headers or tokens.</summary>
public sealed class RequestLoggingMiddleware(RequestDelegate next, ILogger<RequestLoggingMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            await next(context);
        }
        finally
        {
            var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            logger.LogInformation("HTTP {Method} {Path} responded {StatusCode} in {ElapsedMs:F1} ms (user {UserId}, trace {TraceId})",
                context.Request.Method, context.Request.Path.Value, context.Response.StatusCode, elapsed,
                context.User.FindFirst("sub")?.Value ?? "anonymous", context.TraceIdentifier);
        }
    }
}
