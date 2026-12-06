using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using Krevu.Api.Sandbox;
using Krevu.Contracts;

namespace Krevu.Api.Http;

/// <summary>
/// Per-run authenticated reverse proxy into the isolated IDE sandbox (Part A spike).
/// Enforces per-session cryptographic token, strict Origin and Sec-Fetch-Site checks,
/// never exposes any host port on the IDE container, and tunnels HTTP + WebSocket over
/// docker exec -i stdio -> 127.0.0.1:8080.
/// </summary>
public sealed class IdeProxy
{
    private sealed record IdeSession(string Token, string ContainerName);

    private readonly ConcurrentDictionary<string, IdeSession> _sessions = new();
    private readonly SandboxService _sandbox;
    private readonly KrevuOptions _options;

    public IdeProxy(SandboxService sandbox, KrevuOptions options)
    {
        _sandbox = sandbox;
        _options = options;
        _sandbox.Destroyed += runId =>
        {
            _sessions.TryRemove(runId, out _);
            return Task.CompletedTask;
        };
    }

    public async Task<IResult> StartSessionAsync(string runId, string projectFolder, CancellationToken ct)
    {
        var info = await _sandbox.EnsureIdeAsync(runId, projectFolder, ct);
        var token = _sessions.GetOrAdd(runId, _ => new IdeSession(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)), info.ContainerName)).Token;
        return Results.Json(new
        {
            url = $"/api/runs/{runId}/ide/?krevu_ide_token={token}&folder=/workspace",
            sessionToken = token,
            startupMs = info.StartupMs,
            imageSizeBytes = info.ImageSizeBytes,
            memoryUsage = info.MemoryUsage,
            containerName = info.ContainerName,
        });
    }

    private bool TryAuthorize(HttpContext ctx, string runId, out IdeSession? session, out bool fromQuery)
    {
        fromQuery = false;
        session = null;
        if (!_sessions.TryGetValue(runId, out var stored)) return false;

        var secFetch = ctx.Request.Headers["Sec-Fetch-Site"].ToString();
        if (string.Equals(secFetch, "cross-site", StringComparison.OrdinalIgnoreCase))
            return false;

        var origin = ctx.Request.Headers.Origin.ToString();
        if (origin.Length > 0 && !OriginAllowed(ctx, origin))
            return false;

        var candidate = ctx.Request.Headers["X-Krevu-Ide-Token"].ToString();
        if (string.IsNullOrEmpty(candidate) && ctx.Request.Query.TryGetValue("krevu_ide_token", out var qv))
        {
            candidate = qv.ToString();
            fromQuery = true;
        }
        if (string.IsNullOrEmpty(candidate) && ctx.Request.Cookies.TryGetValue(CookieName(runId), out var ck))
            candidate = ck;

        if (string.IsNullOrEmpty(candidate)) return false;
        var ok = CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(candidate),
            System.Text.Encoding.UTF8.GetBytes(stored.Token));
        if (!ok) return false;

        session = stored;
        return true;
    }

    private bool OriginAllowed(HttpContext ctx, string origin)
    {
        var self = $"{ctx.Request.Scheme}://{ctx.Request.Host}";
        if (string.Equals(origin.TrimEnd('/'), self.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
            return true;
        return _options.AllowedOrigins.Any(o => string.Equals(o.TrimEnd('/'), origin.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
    }

    private static string CookieName(string runId) => $"krevu_ide_{runId}";

    public async Task HandleAsync(HttpContext ctx, string runId, string? rest)
    {
        var origin = ctx.Request.Headers.Origin.ToString();
        if (origin.Length > 0 && !OriginAllowed(ctx, origin))
        {
            await Wire.Error(403, ApiErrorError.Forbidden, "This origin may not access the IDE proxy.").ExecuteAsync(ctx);
            return;
        }
        if (string.Equals(ctx.Request.Headers["Sec-Fetch-Site"].ToString(), "cross-site", StringComparison.OrdinalIgnoreCase))
        {
            await Wire.Error(403, ApiErrorError.Forbidden, "Cross-site requests to the IDE proxy are forbidden.").ExecuteAsync(ctx);
            return;
        }
        if (!TryAuthorize(ctx, runId, out var session, out var fromQuery) || session is null)
        {
            await Wire.Error(401, ApiErrorError.Unauthorized, "Missing or invalid IDE session token.").ExecuteAsync(ctx);
            return;
        }

        if (fromQuery)
        {
            ctx.Response.Cookies.Append(CookieName(runId), session.Token, new CookieOptions
            {
                Path = $"/api/runs/{runId}/ide",
                HttpOnly = true,
                SameSite = SameSiteMode.Strict,
                IsEssential = true,
            });
        }

        var upstreamPath = "/" + (rest ?? "").TrimStart('/');
        var qs = BuildCleanQuery(ctx.Request.Query);
        using var handler = CreateBridgeHandler(session.ContainerName);

        if (ctx.WebSockets.IsWebSocketRequest)
        {
            await ProxyWebSocketAsync(ctx, handler, upstreamPath, qs);
            return;
        }

        using var invoker = new HttpMessageInvoker(handler);
        using var reqMsg = new HttpRequestMessage(new HttpMethod(ctx.Request.Method), $"http://127.0.0.1:8080{upstreamPath}{qs}");
        foreach (var (k, v) in ctx.Request.Headers)
        {
            if (SkipRequestHeader(k)) continue;
            if (!reqMsg.Headers.TryAddWithoutValidation(k, v.ToArray()) && reqMsg.Content is null)
            {
                // Content headers wait until content is attached below.
            }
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
        var basePrefix = $"/api/runs/{runId}/ide";
        foreach (var (k, v) in resp.Headers)
        {
            if (SkipResponseHeader(k)) continue;
            if (string.Equals(k, "Location", StringComparison.OrdinalIgnoreCase))
            {
                var loc = v.FirstOrDefault() ?? "";
                if (loc.StartsWith('/') && !loc.StartsWith(basePrefix, StringComparison.OrdinalIgnoreCase))
                    loc = basePrefix + loc;
                ctx.Response.Headers[k] = loc;
            }
            else
            {
                ctx.Response.Headers[k] = v.ToArray();
            }
        }
        foreach (var (k, v) in resp.Content.Headers)
        {
            if (!SkipResponseHeader(k)) ctx.Response.Headers[k] = v.ToArray();
        }
        var frameOrigins = string.Join(' ', _options.AllowedOrigins.Append("'self'"));
        ctx.Response.Headers["Content-Security-Policy"] = $"frame-ancestors {frameOrigins}";
        await resp.Content.CopyToAsync(ctx.Response.Body, ctx.RequestAborted);
    }

    private static async Task ProxyWebSocketAsync(HttpContext ctx, SocketsHttpHandler handler, string upstreamPath, string qs)
    {
        using var invoker = new HttpMessageInvoker(handler);
        using var upstream = new ClientWebSocket();
        foreach (var proto in ctx.WebSockets.WebSocketRequestedProtocols)
            upstream.Options.AddSubProtocol(proto);

        await upstream.ConnectAsync(new Uri($"ws://127.0.0.1:8080{upstreamPath}{qs}"), invoker, ctx.RequestAborted);
        using var downstream = await ctx.WebSockets.AcceptWebSocketAsync(upstream.SubProtocol);

        static async Task Pump(WebSocket src, WebSocket dst, CancellationToken ct)
        {
            var buf = new byte[16 * 1024];
            try
            {
                while (!ct.IsCancellationRequested && src.State == WebSocketState.Open && dst.State is WebSocketState.Open or WebSocketState.CloseSent or WebSocketState.CloseReceived)
                {
                    var r = await src.ReceiveAsync(buf, ct);
                    if (r.MessageType == WebSocketMessageType.Close)
                    {
                        if (dst.State is WebSocketState.Open or WebSocketState.CloseReceived)
                            await dst.CloseOutputAsync(r.CloseStatus ?? WebSocketCloseStatus.NormalClosure, r.CloseStatusDescription, CancellationToken.None);
                        break;
                    }
                    if (dst.State == WebSocketState.Open)
                        await dst.SendAsync(buf.AsMemory(0, r.Count), r.MessageType, r.EndOfMessage, ct);
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                if (dst.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    try { await dst.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None); } catch { }
                }
            }
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
        await Task.WhenAll(Pump(downstream, upstream, linked.Token), Pump(upstream, downstream, linked.Token));
    }

    private static string BuildCleanQuery(IQueryCollection query)
    {
        var pairs = query
            .Where(kv => !string.Equals(kv.Key, "krevu_ide_token", StringComparison.Ordinal))
            .SelectMany(kv => kv.Value, (kv, v) => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(v ?? "")}")
            .ToList();
        return pairs.Count == 0 ? "" : "?" + string.Join('&', pairs);
    }

    private static bool SkipRequestHeader(string name) =>
        name.Equals("Cookie", StringComparison.OrdinalIgnoreCase)
        || name.Equals("X-Krevu-Ide-Token", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Host", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Origin", StringComparison.OrdinalIgnoreCase);

    private static bool SkipResponseHeader(string name) =>
        name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase)
        || name.Equals("X-Frame-Options", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Content-Security-Policy", StringComparison.OrdinalIgnoreCase);

    private static SocketsHttpHandler CreateBridgeHandler(string containerName) => new()
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.None,
        ConnectCallback = (_, _) => ValueTask.FromResult<Stream>(new BridgeProcessStream(SandboxService.StartIdeBridge(containerName))),
    };

    private sealed class BridgeProcessStream(Process proc) : Stream
    {
        private readonly Stream _in = proc.StandardInput.BaseStream;
        private readonly Stream _out = proc.StandardOutput.BaseStream;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => _in.Flush();
        public override Task FlushAsync(CancellationToken ct) => _in.FlushAsync(ct);
        public override int Read(byte[] buffer, int offset, int count) => _out.Read(buffer, offset, count);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => _out.ReadAsync(buffer, offset, count, ct);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => _out.ReadAsync(buffer, ct);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => _in.Write(buffer, offset, count);
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => _in.WriteAsync(buffer, offset, count, ct);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => _in.WriteAsync(buffer, ct);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                proc.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
