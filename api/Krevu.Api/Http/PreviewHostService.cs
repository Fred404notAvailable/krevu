using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Krevu.Api.Sandbox;
using Krevu.Contracts;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace Krevu.Api.Http;

/// <summary>
/// Ephemeral dedicated-origin preview server per run (http://127.0.0.1:&lt;hostPort&gt;).
/// Serves any generated website (static SPA or full-stack) at origin root '/' over Krevu's
/// sandbox stdio bridge so root-relative assets, SPA deep links, cookies, localStorage, and
/// redirects work in a standalone browser window without colliding with Krevu's API/UI origin.
/// </summary>
public sealed class PreviewHostService : IAsyncDisposable
{
    public sealed record WindowPreviewInfo(
        string IframeUrl,
        string WindowUrl,
        string PreviewToken,
        int ContainerPort,
        int HostPort,
        string ContainerName);

    private sealed class PreviewHostSession(
        string runId,
        string token,
        int hostPort,
        string containerName,
        int containerPort,
        WebApplication app) : IAsyncDisposable
    {
        public string RunId { get; } = runId;
        public string Token { get; } = token;
        public int HostPort { get; } = hostPort;
        public string ContainerName { get; set; } = containerName;
        public int ContainerPort { get; set; } = containerPort;
        public WebApplication App { get; } = app;

        public async ValueTask DisposeAsync()
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
            try { await App.StopAsync(cts.Token); } catch { }
            try { await App.DisposeAsync(); } catch { }
        }
    }

    private readonly SandboxService _sandbox;
    private readonly IdeProxy _ideProxy;
    private readonly KrevuOptions _options;
    private readonly ILogger<PreviewHostService> _log;
    private readonly ConcurrentDictionary<string, PreviewHostSession> _sessions = new();
    private readonly SemaphoreSlim _startLock = new(1, 1);

    public PreviewHostService(SandboxService sandbox, IdeProxy ideProxy, KrevuOptions options, ILogger<PreviewHostService> log)
    {
        _sandbox = sandbox;
        _ideProxy = ideProxy;
        _options = options;
        _log = log;
        _sandbox.Destroyed += runId => StopAsync(runId, CancellationToken.None);
    }

    public async Task<WindowPreviewInfo> StartAsync(string runId, string projectFolder, bool isFinished = false, CancellationToken ct = default)
    {
        var (container, port, token) = await _ideProxy.StartPreviewBridgeSessionAsync(runId, projectFolder, isFinished, ct);

        await _startLock.WaitAsync(ct);
        try
        {
            if (_sessions.TryGetValue(runId, out var existing))
            {
                existing.ContainerName = container;
                existing.ContainerPort = port;
                return ToInfo(existing);
            }

            var created = await StartListenerAsync(runId, token, container, port, ct);
            _sessions[runId] = created;
            _log.LogInformation("Preview window host listening on http://127.0.0.1:{HostPort} for {RunId} (-> {Container}:{ContainerPort})",
                created.HostPort, runId, container, port);
            return ToInfo(created);
        }
        finally
        {
            _startLock.Release();
        }
    }

    public async Task StopAsync(string runId, CancellationToken ct = default)
    {
        if (_sessions.TryRemove(runId, out var session))
            await session.DisposeAsync();
        await _sandbox.StopPreviewServerAsync(runId, ct);
    }

    public bool IsRunning(string runId) => _sessions.ContainsKey(runId);

    private WindowPreviewInfo ToInfo(PreviewHostSession s) => new(
        IframeUrl: $"/api/runs/{s.RunId}/preview/?krevu_preview_token={s.Token}",
        WindowUrl: $"http://127.0.0.1:{s.HostPort}/_krevu_preview?token={s.Token}",
        PreviewToken: s.Token,
        ContainerPort: s.ContainerPort,
        HostPort: s.HostPort,
        ContainerName: s.ContainerName);

    private async Task<PreviewHostSession> StartListenerAsync(string runId, string token, string containerName, int containerPort, CancellationToken ct)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        var app = builder.Build();
        app.UseWebSockets();

        PreviewHostSession? holder = null;
        var authCookieName = $"__krevu_preview_{runId}";

        app.Run(async ctx =>
        {
            if (string.Equals(ctx.Request.Headers["Sec-Fetch-Site"].ToString(), "cross-site", StringComparison.OrdinalIgnoreCase))
            {
                await Wire.Error(403, ApiErrorError.Forbidden, "Cross-site requests to the preview window are forbidden.").ExecuteAsync(ctx);
                return;
            }
            if (holder is null)
            {
                ctx.Response.StatusCode = 503;
                return;
            }

            var origin = ctx.Request.Headers.Origin.ToString();
            if (origin.Length > 0 && !PreviewOriginAllowed(origin, holder.HostPort))
            {
                await Wire.Error(403, ApiErrorError.Forbidden, "This origin may not access the preview window.").ExecuteAsync(ctx);
                return;
            }

            var fromQuery = false;
            var candidate = ctx.Request.Headers["X-Krevu-Preview-Token"].ToString();
            if (string.IsNullOrEmpty(candidate) && ctx.Request.Query.TryGetValue("token", out var qv))
            {
                candidate = qv.ToString();
                fromQuery = true;
            }
            if (string.IsNullOrEmpty(candidate) && ctx.Request.Cookies.TryGetValue(authCookieName, out var ck))
                candidate = ck;

            var valid = !string.IsNullOrEmpty(candidate) && CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(candidate),
                Encoding.UTF8.GetBytes(holder.Token));
            if (!valid)
            {
                await Wire.Error(401, ApiErrorError.Unauthorized, "Missing or invalid preview session token.").ExecuteAsync(ctx);
                return;
            }

            if (fromQuery && ctx.Request.Path.Equals("/_krevu_preview", StringComparison.OrdinalIgnoreCase))
            {
                ctx.Response.Cookies.Append(authCookieName, holder.Token, new CookieOptions
                {
                    Path = "/",
                    HttpOnly = true,
                    SameSite = SameSiteMode.Lax,
                    IsEssential = true,
                });
                ctx.Response.Redirect("/");
                return;
            }

            using var handler = new SocketsHttpHandler
            {
                UseProxy = false,
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.None,
                ConnectCallback = (_, _) => ValueTask.FromResult<Stream>(
                    new IdeProxy.BridgeProcessStream(SandboxService.StartPreviewBridge(holder.ContainerName, holder.ContainerPort))),
            };

            var upstreamPath = ctx.Request.Path.HasValue ? ctx.Request.Path.Value! : "/";
            var qs = ctx.Request.QueryString.HasValue ? ctx.Request.QueryString.Value! : "";

            if (ctx.WebSockets.IsWebSocketRequest)
            {
                await IdeProxy.ProxyWebSocketAsync(ctx, handler, holder.ContainerPort, upstreamPath, qs);
                return;
            }

            using var invoker = new HttpMessageInvoker(handler);
            using var reqMsg = new HttpRequestMessage(new HttpMethod(ctx.Request.Method), $"http://127.0.0.1:{holder.ContainerPort}{upstreamPath}{qs}");
            reqMsg.Headers.Host = $"127.0.0.1:{holder.ContainerPort}";

            foreach (var (k, v) in ctx.Request.Headers)
            {
                if (k.Equals("Host", StringComparison.OrdinalIgnoreCase)
                    || k.Equals("X-Krevu-Preview-Token", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (k.Equals("Cookie", StringComparison.OrdinalIgnoreCase))
                {
                    var filtered = FilterOutPreviewCookie(v.ToArray(), authCookieName);
                    if (!string.IsNullOrEmpty(filtered))
                        reqMsg.Headers.TryAddWithoutValidation("Cookie", filtered);
                    continue;
                }
                if (k.Equals("Origin", StringComparison.OrdinalIgnoreCase))
                {
                    reqMsg.Headers.TryAddWithoutValidation("Origin", $"http://127.0.0.1:{holder.ContainerPort}");
                    continue;
                }
                reqMsg.Headers.TryAddWithoutValidation(k, v.ToArray());
            }

            if (ctx.Request.ContentLength is > 0 || ctx.Request.Headers.ContainsKey("Transfer-Encoding"))
            {
                reqMsg.Content = new StreamContent(ctx.Request.Body);
                foreach (var (k, v) in ctx.Request.Headers)
                {
                    if (k.StartsWith("Content-", StringComparison.OrdinalIgnoreCase))
                        reqMsg.Content.Headers.TryAddWithoutValidation(k, v.ToArray());
                }
            }

            using var resp = await invoker.SendAsync(reqMsg, ctx.RequestAborted);
            ctx.Response.StatusCode = (int)resp.StatusCode;
            foreach (var (k, v) in resp.Headers)
            {
                if (IdeProxy.SkipResponseHeader(k)) continue;
                if (string.Equals(k, "Set-Cookie", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var sc in v)
                        ctx.Response.Headers.Append("Set-Cookie", IdeProxy.NormalizeLocalSetCookie(sc));
                }
                else
                    ctx.Response.Headers[k] = v.ToArray();
            }
            foreach (var (k, v) in resp.Content.Headers)
            {
                if (!IdeProxy.SkipResponseHeader(k)) ctx.Response.Headers[k] = v.ToArray();
            }
            await resp.Content.CopyToAsync(ctx.Response.Body, ctx.RequestAborted);
        });

        await app.StartAsync(ct);
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses;
        var hostPort = new Uri(addresses.First()).Port;
        holder = new PreviewHostSession(runId, token, hostPort, containerName, containerPort, app);
        return holder;
    }

    private bool PreviewOriginAllowed(string origin, int hostPort)
    {
        var clean = origin.TrimEnd('/');
        if (string.Equals(clean, $"http://127.0.0.1:{hostPort}", StringComparison.OrdinalIgnoreCase)
            || string.Equals(clean, $"http://localhost:{hostPort}", StringComparison.OrdinalIgnoreCase))
            return true;
        return _options.AllowedOrigins.Any(o => string.Equals(o.TrimEnd('/'), clean, StringComparison.OrdinalIgnoreCase));
    }

    private static string FilterOutPreviewCookie(string?[] values, string authCookieName)
    {
        var kept = new List<string>();
        foreach (var header in values)
        {
            if (string.IsNullOrEmpty(header)) continue;
            foreach (var part in header.Split(';'))
            {
                var trimmed = part.Trim();
                if (trimmed.Length == 0) continue;
                if (trimmed.StartsWith(authCookieName + "=", StringComparison.OrdinalIgnoreCase)) continue;
                kept.Add(trimmed);
            }
        }
        return string.Join("; ", kept);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var key in _sessions.Keys.ToList())
        {
            if (_sessions.TryRemove(key, out var s))
                await s.DisposeAsync();
        }
        _startLock.Dispose();
    }
}
