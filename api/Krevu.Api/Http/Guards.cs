using System.Collections.Concurrent;
using Krevu.Api.Services;
using Krevu.Api.Worker;
using Krevu.Contracts;

namespace Krevu.Api.Http;

/// <summary>
/// Runs before every endpoint. Enforces /internal worker tokens, allowed CORS/WebSocket origins,
/// local passcode sessions, HTTP security response headers, and per-IP rate limiting on sensitive endpoints.
/// </summary>
public sealed class Guards(RequestDelegate next, KrevuOptions options, WorkerLink link, PasscodeService? passcode = null, UserAuthService? users = null)
{
    public const string UserItemKey = "KrevuUser";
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
        else if (ctx.Request.Path.StartsWithSegments("/api") && !IsPublicAuthRoute(ctx.Request.Path))
        {
            string? resolvedRole = null;
            if (users is not null && await users.AuthenticateAsync(ctx, ctx.RequestAborted) is { } principal)
            {
                ctx.Items[UserItemKey] = principal;
                resolvedRole = principal.Role;
            }
            else if (passcode is not null && passcode.HasValidSession(ctx))
            {
                resolvedRole = "admin";
            }
            else
            {
                var passcodeOn = passcode is not null && await passcode.IsEnabledAsync(ctx.RequestAborted);
                var hasUsers = users is not null && await users.HasUsersAsync(ctx.RequestAborted);
                if (options.RequireAuth || passcodeOn || hasUsers)
                {
                    await Refuse(ctx, 401, ApiErrorError.Unauthorized,
                        hasUsers && !passcodeOn ? "Sign in to Krevu first." : "Unlock Krevu with your local passcode or account first.");
                    return;
                }
            }

            if (resolvedRole is not null && RoleProblem(resolvedRole, ctx.Request.Method, ctx.Request.Path) is { } roleProblem)
            {
                await Refuse(ctx, 403, ApiErrorError.Forbidden, roleProblem);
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

    public static string? RoleProblem(string role, string method, PathString path)
    {
        if (string.Equals(role, "admin", StringComparison.OrdinalIgnoreCase))
            return null;
        if (string.Equals(role, "viewer", StringComparison.OrdinalIgnoreCase))
        {
            if (!HttpMethods.IsGet(method) && !HttpMethods.IsHead(method))
                return "Viewer role is read-only.";
            return null;
        }
        if (string.Equals(role, "developer", StringComparison.OrdinalIgnoreCase))
        {
            var p = path.Value ?? "";
            if (p.StartsWith("/api/secrets", StringComparison.OrdinalIgnoreCase)
                || p.StartsWith("/api/data", StringComparison.OrdinalIgnoreCase)
                || p.Equals("/api/sandbox/prune", StringComparison.OrdinalIgnoreCase)
                || p.StartsWith("/api/auth/passcode", StringComparison.OrdinalIgnoreCase)
                || p.Equals("/api/users", StringComparison.OrdinalIgnoreCase)
                || p.StartsWith("/api/users/", StringComparison.OrdinalIgnoreCase))
            {
                return "This action requires an admin role.";
            }
            if (!HttpMethods.IsGet(method) && !HttpMethods.IsHead(method) &&
                (p.StartsWith("/api/settings", StringComparison.OrdinalIgnoreCase)
                 || p.StartsWith("/api/crew", StringComparison.OrdinalIgnoreCase)
                 || p.StartsWith("/api/hooks", StringComparison.OrdinalIgnoreCase)
                 || p.StartsWith("/api/approval-rules", StringComparison.OrdinalIgnoreCase)))
            {
                return "This action requires an admin role.";
            }
        }
        return null;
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
            || p.Equals("/api/users/login", StringComparison.OrdinalIgnoreCase)
            || p.Equals("/api/users/register", StringComparison.OrdinalIgnoreCase)
            || p.Equals("/api/sandbox/prune", StringComparison.OrdinalIgnoreCase);
    }

    private static string RateBucket(PathString path)
    {
        var p = path.Value ?? "";
        if (p.EndsWith("/exec", StringComparison.OrdinalIgnoreCase)) return "exec";
        if (p.StartsWith("/api/secrets/", StringComparison.OrdinalIgnoreCase)) return "secrets";
        if (p.Equals("/api/auth/unlock", StringComparison.OrdinalIgnoreCase) || p.StartsWith("/api/users/", StringComparison.OrdinalIgnoreCase)) return "unlock";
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
        || path.Equals("/api/auth/logout", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/api/users/me", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/api/users/login", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/api/users/register", StringComparison.OrdinalIgnoreCase)
        || path.Equals("/api/users/logout", StringComparison.OrdinalIgnoreCase);

    private bool Allowed(string origin) =>
        origin.Length > 0 && options.AllowedOrigins.Any(o => string.Equals(o.TrimEnd('/'), origin.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));

    private static Task Refuse(HttpContext ctx, int status, ApiErrorError error, string message) =>
        Wire.Error(status, error, message).ExecuteAsync(ctx);
}
