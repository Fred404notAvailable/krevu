using System.Collections.Concurrent;
using Krevu.Api.Services;
using Krevu.Api.Worker;
using Krevu.Contracts;

namespace Krevu.Api.Http;

/// <summary>
/// Runs before every endpoint. Enforces /internal worker tokens, allowed CORS/WebSocket origins,
/// local passcode sessions, HTTP security response headers, and per-IP rate limiting on sensitive endpoints.
/// </summary>
public sealed class Guards(RequestDelegate next, KrevuOptions options, WorkerLink link, PasscodeService? passcode = null)
{
    private readonly ConcurrentDictionary<string, Queue<long>> _hits = new();

    public async Task InvokeAsync(HttpContext ctx)
    {
        ApplySecurityHeaders(ctx);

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

        if (options.RateLimitPerMinute > 0 && IsRateLimitedRoute(ctx.Request.Method, ctx.Request.Path))
        {
            var key = $"{ctx.Connection.RemoteIpAddress?.ToString() ?? "local"}:{RateBucket(ctx.Request.Path)}";
            if (!AllowHit(key, options.RateLimitPerMinute))
            {
                ctx.Response.Headers.RetryAfter = "60";
                await Refuse(ctx, 429, ApiErrorError.Forbidden, "Too many requests; please wait a moment and try again.");
                return;
            }
        }

        await next(ctx);
    }

    private static void ApplySecurityHeaders(HttpContext ctx)
    {
        var h = ctx.Response.Headers;
        h.TryAdd("X-Content-Type-Options", "nosniff");
        h.TryAdd("Referrer-Policy", "no-referrer");
        var path = ctx.Request.Path.Value ?? "";
        if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) || path.StartsWith("/internal/", StringComparison.OrdinalIgnoreCase))
            h.TryAdd("Cache-Control", "no-store");
    }

    private static bool IsRateLimitedRoute(string method, PathString path)
    {
        if (!HttpMethods.IsPost(method) && !HttpMethods.IsPut(method)) return false;
        var p = path.Value ?? "";
        return p.Equals("/api/runs", StringComparison.OrdinalIgnoreCase)
            || p.EndsWith("/exec", StringComparison.OrdinalIgnoreCase)
            || p.StartsWith("/api/secrets/", StringComparison.OrdinalIgnoreCase)
            || p.Equals("/api/auth/unlock", StringComparison.OrdinalIgnoreCase)
            || p.Equals("/api/sandbox/prune", StringComparison.OrdinalIgnoreCase);
    }

    private static string RateBucket(PathString path)
    {
        var p = path.Value ?? "";
        if (p.EndsWith("/exec", StringComparison.OrdinalIgnoreCase)) return "exec";
        if (p.StartsWith("/api/secrets/", StringComparison.OrdinalIgnoreCase)) return "secrets";
        if (p.Equals("/api/auth/unlock", StringComparison.OrdinalIgnoreCase)) return "unlock";
        return "mut";
    }

    private bool AllowHit(string key, int limitPerMinute)
    {
        var nowMs = Environment.TickCount64;
        var cutoff = nowMs - 60_000L;
        var q = _hits.GetOrAdd(key, _ => new Queue<long>());
        lock (q)
        {
            while (q.Count > 0 && q.Peek() < cutoff) q.Dequeue();
            if (q.Count >= limitPerMinute) return false;
            q.Enqueue(nowMs);
            return true;
        }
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
