using System.Diagnostics;
using System.Security.Claims;
using System.IdentityModel.Tokens.Jwt;

namespace MyGPASS.Api.Middleware;

public sealed class RequestLoggingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<RequestLoggingMiddleware> _logger;

    public RequestLoggingMiddleware(RequestDelegate next, ILogger<RequestLoggingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            await _next(context);
        }
        finally
        {
            stopwatch.Stop();
            _logger.LogInformation(
                "Action={Action} Outcome={Outcome} Method={Method} Path={Path} StatusCode={StatusCode} DurationMs={DurationMs} TraceId={TraceId} ActorUserId={ActorUserId} Utc={UtcNow}",
                "HttpRequest",
                context.Response.StatusCode >= 400 ? "Failed" : "Success",
                context.Request.Method,
                context.Request.Path.Value,
                context.Response.StatusCode,
                (long)stopwatch.Elapsed.TotalMilliseconds,
                context.TraceIdentifier,
                GetAuthenticatedUserId(context.User),
                DateTime.UtcNow);
        }
    }

    private static long? GetAuthenticatedUserId(ClaimsPrincipal user)
    {
        if (user.Identity?.IsAuthenticated != true)
        {
            return null;
        }

        var userIdValue = user.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? user.FindFirstValue(JwtRegisteredClaimNames.Sub);
        return long.TryParse(userIdValue, out var userId) ? userId : null;
    }
}

public static class RequestLoggingMiddlewareExtensions
{
    public static IApplicationBuilder UseRequestLogging(this IApplicationBuilder app)
    {
        return app.UseMiddleware<RequestLoggingMiddleware>();
    }
}
