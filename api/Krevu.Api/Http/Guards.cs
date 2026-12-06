using Krevu.Api.Services;
using Krevu.Api.Worker;
using Krevu.Contracts;

namespace Krevu.Api.Http;

/// <summary>
/// Runs before every endpoint. /internal needs the worker's token (checked before the
/// body is read) and refuses browsers. Elsewhere a request from an origin not on the
/// list is refused, a WebSocket must come from an allowed origin, and when local
/// passcode auth is enabled, every /api/* endpoint (REST, WebSocket, IDE/preview proxy)
/// requires an authenticated session.
/// </summary>
public sealed class Guards(RequestDelegate next, KrevuOptions options, WorkerLink link, PasscodeService? passcode = null)
{
    public async Task InvokeAsync(HttpContext ctx)
    {
        var origin = ctx.Request.Headers.Origin.ToString();
        if (ctx.Request.Path.StartsWithSegments("/internal"))
        {
            if (!link.Accepts(ctx.Request.Headers.Authorization.ToString()))
            {
                await Refuse(ctx, 401, ApiErrorError.Unauthorized, "The worker token is missing or wrong.");
                return;
            }
            if (origin.Length > 0)
            {
                await Refuse(ctx, 403, ApiErrorError.Forbidden, "Internal endpoints do not take browser requests.");
                return;
            }
        }
        else if (ctx.WebSockets.IsWebSocketRequest ? !Allowed(origin) : origin.Length > 0 && !Allowed(origin))
        {
            await Refuse(ctx, 403, ApiErrorError.Forbidden, "This origin may not use the API.");
            return;
        }
        else if (passcode is not null && ctx.Request.Path.StartsWithSegments("/api") && !IsPublicAuthRoute(ctx.Request.Path))
        {
            if (await passcode.IsEnabledAsync(ctx.RequestAborted) && !passcode.HasValidSession(ctx))
            {
                await Refuse(ctx, 401, ApiErrorError.Unauthorized, "Unlock Krevu with your local passcode first.");
                return;
            }
        }
        await next(ctx);
    }

    private static bool IsPublicAuthRoute(PathString path) =>
        path.Equals("/api/auth/status", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/api/auth/unlock", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/api/auth/logout", StringComparison.OrdinalIgnoreCase);

    private bool Allowed(string origin) =>
        origin.Length > 0 && options.AllowedOrigins.Any(o => string.Equals(o.TrimEnd('/'), origin.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));

    private static Task Refuse(HttpContext ctx, int status, ApiErrorError error, string message) =>
        Wire.Error(status, error, message).ExecuteAsync(ctx);
}
