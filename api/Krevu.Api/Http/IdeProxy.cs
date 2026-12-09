using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Krevu.Api.Sandbox;
using Krevu.Api.Services;
using Krevu.Contracts;

namespace Krevu.Api.Http;

/// <summary>
/// Per-run authenticated reverse proxy into the isolated IDE sandbox (Part A/B).
/// Enforces per-session cryptographic token, strict Origin and Sec-Fetch-Site checks,
/// never exposes any host port on the IDE container, and tunnels HTTP + WebSocket + extension API calls over
/// docker exec -i stdio.
/// </summary>
public sealed class IdeProxy
{
    private sealed record IdeSession(string Token, string ContainerName);
    private sealed record PreviewSession(string Token, string ContainerName, int Port);

    private sealed class AgentPump : IDisposable
    {
        private readonly Process _proc;
        private readonly CancellationTokenSource _cts = new();
        private readonly SemaphoreSlim _writeLock = new(1, 1);

        public AgentPump(string runId, IdeSession session, IdeSyncService? sync, IdeCompletionService? completion, ILogger? log)
        {
            _proc = SandboxService.StartIdeApiAgent(session.ContainerName);
            _ = Task.Run(() => RunLoopAsync(runId, session.Token, sync, completion, log));
        }

        private async Task RunLoopAsync(string runId, string token, IdeSyncService? sync, IdeCompletionService? completion, ILogger? log)
        {
            try
            {
                using var reader = _proc.StandardOutput;
                while (!_cts.IsCancellationRequested)
                {
                    var line = await reader.ReadLineAsync(_cts.Token);
                    if (line is null) break;
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    _ = Task.Run(() => HandleLineAsync(runId, token, line, sync, completion, log), _cts.Token);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                log?.LogDebug("IDE agent pump ended for {RunId}: {Message}", runId, e.Message);
            }
        }

        private async Task HandleLineAsync(string runId, string token, string line, IdeSyncService? sync, IdeCompletionService? completion, ILogger? log)
        {
            string? id = null;
            int status = 500;
            object body = new { error = "internal", message = "Invalid request." };
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                var path = root.TryGetProperty("path", out var pathEl) ? pathEl.GetString() : "";
                var rawBody = root.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() ?? "{}" : "{}";
                string? givenToken = root.TryGetProperty("token", out var tokEl) ? tokEl.GetString() : null;
                if (string.IsNullOrEmpty(givenToken) && root.TryGetProperty("headers", out var hdrs) && hdrs.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in hdrs.EnumerateObject())
                    {
                        if (string.Equals(prop.Name, "x-krevu-ide-token", StringComparison.OrdinalIgnoreCase))
                        {
                            givenToken = prop.Value.GetString();
                            break;
                        }
                    }
                }
                if (string.IsNullOrEmpty(givenToken) || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(givenToken), Encoding.UTF8.GetBytes(token)))
                {
                    status = 401;
                    body = new { error = "unauthorized", message = "Invalid IDE session token." };
                }
                else if (path == "/ide-state")
                {
                    var req = JsonSerializer.Deserialize<IdeStateUpdatePayload>(rawBody, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    var saved = sync is not null
                        ? await sync.ApplyIdeStateAsync(runId, req?.Dirty, req?.Saved, _cts.Token)
                        : [];
                    status = 200;
                    body = new { ok = true, saved };
                }
                else if (path == "/ide-complete")
                {
                    if (completion is null)
                    {
                        status = 503;
                        body = new { error = "internal", message = "IDE completion is unavailable." };
                    }
                    else
                    {
                        var req = JsonSerializer.Deserialize<IdeCompleteRequest>(rawBody, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                            ?? new IdeCompleteRequest(null, null);
                        var outcome = await completion.CompleteAsync(runId, req, _cts.Token);
                        status = outcome.StatusCode;
                        body = outcome.Body;
                    }
                }
                else
                {
                    status = 404;
                    body = new { error = "not_found", message = $"Unknown path {path}" };
                }
            }
            catch (Exception e)
            {
                log?.LogWarning("IDE agent request error on {RunId}: {Message}", runId, e.Message);
                status = 400;
                body = new { error = "invalid_body", message = e.Message };
            }

            if (id is null) return;
            var reply = JsonSerializer.Serialize(new { id, status, body }) + "\n";
            await _writeLock.WaitAsync(_cts.Token);
            try
            {
                await _proc.StandardInput.WriteAsync(reply.AsMemory(), _cts.Token);
                await _proc.StandardInput.FlushAsync(_cts.Token);
            }
            catch { }
            finally { _writeLock.Release(); }
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { if (!_proc.HasExited) _proc.Kill(entireProcessTree: true); } catch { }
            _proc.Dispose();
            _cts.Dispose();
            _writeLock.Dispose();
        }
    }

    private sealed record IdeStateUpdatePayload(List<string>? Dirty, List<string>? Saved);

    private readonly ConcurrentDictionary<string, IdeSession> _sessions = new();
    private readonly ConcurrentDictionary<string, PreviewSession> _previews = new();
    private readonly ConcurrentDictionary<string, AgentPump> _pumps = new();
    private readonly SandboxService _sandbox;
    private readonly KrevuOptions _options;
    private readonly IdeSyncService? _sync;
    private readonly IdeCompletionService? _completion;
    private readonly ILogger<IdeProxy>? _log;

    public IdeProxy(SandboxService sandbox, KrevuOptions options,
        IdeSyncService? sync = null, IdeCompletionService? completion = null, ILogger<IdeProxy>? log = null)
    {
        _sandbox = sandbox;
        _options = options;
        _sync = sync;
        _completion = completion;
        _log = log;
        _sandbox.Destroyed += runId =>
        {
            _sessions.TryRemove(runId, out _);
            _previews.TryRemove(runId, out _);
            if (_pumps.TryRemove(runId, out var pump)) pump.Dispose();
            _sync?.Clear(runId);
            return Task.CompletedTask;
        };
    }

    public async Task<IResult> StartSessionAsync(string runId, string projectFolder, CancellationToken ct)
    {
        var info = await _sandbox.EnsureIdeAsync(runId, projectFolder, ct);
        var session = _sessions.GetOrAdd(runId, _ => new IdeSession(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)), info.ContainerName));
        var token = session.Token;
        await _sandbox.WriteIdeFileAsync(runId, "/tmp/.krevu-ide.token", token, ct);
        if (_sync is not null && _sync.GetAgentEdited(runId) is { Count: > 0 } edited)
            await _sandbox.WriteIdeAgentEditedAsync(runId, edited, ct);
        _pumps.GetOrAdd(runId, _ => new AgentPump(runId, session, _sync, _completion, _log));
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

    /// <summary>Validates Origin, Sec-Fetch-Site, and per-run IDE session token. Returns null when allowed, else 401/403 IResult.</summary>
    public IResult? AuthorizeRequest(HttpContext ctx, string runId)
    {
        var origin = ctx.Request.Headers.Origin.ToString();
        if (origin.Length > 0 && !OriginAllowed(ctx, origin))
            return Wire.Error(403, ApiErrorError.Forbidden, "This origin may not access the IDE proxy.");
        if (string.Equals(ctx.Request.Headers["Sec-Fetch-Site"].ToString(), "cross-site", StringComparison.OrdinalIgnoreCase))
            return Wire.Error(403, ApiErrorError.Forbidden, "Cross-site requests to the IDE proxy are forbidden.");
        if (!TryAuthorize(ctx, runId, out _, out _))
            return Wire.Error(401, ApiErrorError.Unauthorized, "Missing or invalid IDE session token.");
        return null;
    }

    public Task<(string Container, int Port, string Token)> StartPreviewBridgeSessionAsync(string runId, string projectFolder, bool isFinished = false, CancellationToken ct = default) =>
        StartPreviewSessionInternalAsync(runId, projectFolder, isFinished, ct);

    private async Task<(string Container, int Port, string Token)> StartPreviewSessionInternalAsync(string runId, string projectFolder, bool isFinished, CancellationToken ct)
    {
        var (container, port) = await _sandbox.EnsurePreviewServerAsync(runId, projectFolder, isFinished, ct);
        var session = _previews.AddOrUpdate(
            runId,
            _ => new PreviewSession(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)), container, port),
            (_, old) => old with { ContainerName = container, Port = port });
        return (session.ContainerName, session.Port, session.Token);
    }

    public async Task<IResult> StartPreviewSessionAsync(string runId, string projectFolder, CancellationToken ct)
    {
        var (container, port, token) = await StartPreviewSessionInternalAsync(runId, projectFolder, false, ct);
        return Results.Json(new
        {
            url = $"/api/runs/{runId}/preview/?krevu_preview_token={token}",
            previewToken = token,
            port,
            containerName = container,
        });
    }

    public async Task HandlePreviewAsync(HttpContext ctx, string runId, string? rest)
    {
        var origin = ctx.Request.Headers.Origin.ToString();
        if (origin.Length > 0 && !OriginAllowed(ctx, origin))
        {
            await Wire.Error(403, ApiErrorError.Forbidden, "This origin may not access the sandbox preview.").ExecuteAsync(ctx);
            return;
        }
        if (string.Equals(ctx.Request.Headers["Sec-Fetch-Site"].ToString(), "cross-site", StringComparison.OrdinalIgnoreCase))
        {
            await Wire.Error(403, ApiErrorError.Forbidden, "Cross-site requests to the sandbox preview are forbidden.").ExecuteAsync(ctx);
            return;
        }
        if (!_previews.TryGetValue(runId, out var session))
        {
            await Wire.Error(401, ApiErrorError.Unauthorized, "Missing or invalid preview session token.").ExecuteAsync(ctx);
            return;
        }
        var fromQuery = false;
        var candidate = ctx.Request.Headers["X-Krevu-Preview-Token"].ToString();
        if (string.IsNullOrEmpty(candidate) && ctx.Request.Query.TryGetValue("krevu_preview_token", out var qv))
        {
            candidate = qv.ToString();
            fromQuery = true;
        }
        if (string.IsNullOrEmpty(candidate) && ctx.Request.Cookies.TryGetValue($"krevu_preview_{runId}", out var ck))
            candidate = ck;
        if (string.IsNullOrEmpty(candidate) || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(candidate), Encoding.UTF8.GetBytes(session.Token)))
        {
            await Wire.Error(401, ApiErrorError.Unauthorized, "Missing or invalid preview session token.").ExecuteAsync(ctx);
            return;
        }
        if (fromQuery)
        {
            ctx.Response.Cookies.Append($"krevu_preview_{runId}", session.Token, new CookieOptions
            {
                Path = $"/api/runs/{runId}/preview",
                HttpOnly = true,
                SameSite = SameSiteMode.Strict,
                IsEssential = true,
            });
        }
        var upstreamPath = "/" + (rest ?? "").TrimStart('/');
        var pairs = ctx.Request.Query
            .Where(kv => !string.Equals(kv.Key, "krevu_preview_token", StringComparison.Ordinal))
            .SelectMany(kv => kv.Value, (kv, v) => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(v ?? "")}")
            .ToList();
        var qs = pairs.Count == 0 ? "" : "?" + string.Join('&', pairs);
        using var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectCallback = (_, _) => ValueTask.FromResult<Stream>(new BridgeProcessStream(SandboxService.StartPreviewBridge(session.ContainerName, session.Port))),
        };
        if (ctx.WebSockets.IsWebSocketRequest)
        {
            await ProxyWebSocketAsync(ctx, handler, session.Port, upstreamPath, qs);
            return;
        }
        using var invoker = new HttpMessageInvoker(handler);
        using var reqMsg = new HttpRequestMessage(new HttpMethod(ctx.Request.Method), $"http://127.0.0.1:{session.Port}{upstreamPath}{qs}");
        foreach (var (k, v) in ctx.Request.Headers)
        {
            if (SkipRequestHeader(k) || k.Equals("X-Krevu-Preview-Token", StringComparison.OrdinalIgnoreCase)) continue;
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
            if (SkipResponseHeader(k)) continue;
            if (string.Equals(k, "Set-Cookie", StringComparison.OrdinalIgnoreCase))
                ctx.Response.Headers.AppendCommaSeparatedValues("Set-Cookie", [.. v.Select(NormalizeLocalSetCookie)]);
            else
                ctx.Response.Headers[k] = v.ToArray();
        }
        foreach (var (k, v) in resp.Content.Headers)
        {
            if (!SkipResponseHeader(k)) ctx.Response.Headers[k] = v.ToArray();
        }
        var frameOrigins = string.Join(' ', _options.AllowedOrigins.Append("'self'"));
        ctx.Response.Headers["Content-Security-Policy"] = $"frame-ancestors {frameOrigins}";
        await resp.Content.CopyToAsync(ctx.Response.Body, ctx.RequestAborted);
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
            await ProxyWebSocketAsync(ctx, handler, 8080, upstreamPath, qs);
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

    internal static async Task ProxyWebSocketAsync(HttpContext ctx, SocketsHttpHandler handler, int targetPort, string upstreamPath, string qs)
    {
        using var invoker = new HttpMessageInvoker(handler);
        using var upstream = new ClientWebSocket();
        foreach (var proto in ctx.WebSockets.WebSocketRequestedProtocols)
            upstream.Options.AddSubProtocol(proto);

        await upstream.ConnectAsync(new Uri($"ws://127.0.0.1:{targetPort}{upstreamPath}{qs}"), invoker, ctx.RequestAborted);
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

    internal static string NormalizeLocalSetCookie(string raw)
    {
        var parts = raw.Split(';').Select(p => p.Trim()).Where(p =>
            p.Length > 0
            && !string.Equals(p, "Secure", StringComparison.OrdinalIgnoreCase)
            && !p.StartsWith("Domain=", StringComparison.OrdinalIgnoreCase));
        return string.Join("; ", parts);
    }

    internal static bool SkipRequestHeader(string name) =>
        name.Equals("Cookie", StringComparison.OrdinalIgnoreCase)
        || name.Equals("X-Krevu-Ide-Token", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Host", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Origin", StringComparison.OrdinalIgnoreCase);

    internal static bool SkipResponseHeader(string name) =>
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

    internal sealed class BridgeProcessStream(Process proc) : Stream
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
