using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Krevu.Api.Sandbox;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Krevu.Api.Mcp;

/// <summary>Where a server is started for a run, and how it is stopped. Production: <see cref="DockerMcpLauncher"/>.</summary>
public interface IMcpLauncher
{
    /// <summary>Starts the server for the run and returns the stdio transport to it. <paramref name="port"/>: the project's dev server.</summary>
    Task<IClientTransport> StartAsync(string runId, McpServerSpec spec, int? port, CancellationToken ct);

    /// <summary>Stops the run's server and removes everything it ran in. Always safe to call.</summary>
    Task StopAsync(string runId, McpServerSpec spec, CancellationToken ct);
}

/// <summary>
/// Runs Playwright's MCP server inside the run's browser sidecar (docs/mcp-host.md, "Where servers run"), over
/// stdio through `docker exec -i`: never on the host. The browser may load only the project's own dev server.
/// </summary>
public sealed class DockerMcpLauncher(SandboxService sandbox) : IMcpLauncher
{
    public async Task<IClientTransport> StartAsync(string runId, McpServerSpec spec, int? port, CancellationToken ct)
    {
        if (spec.Key != "playwright") throw new McpHostException($"Krevu has no way to run the {spec.Key} server.");
        var name = await sandbox.EnsureBrowserAsync(runId, ct);
        List<string> args =
        [
            "exec", "-i", "-u", "1000:1000", name, "node", McpCatalog.PlaywrightCli,
            "--headless", "--browser", "chromium", "--isolated", "--no-sandbox", "--block-service-workers",
            "--output-dir", "/tmp/krevu-mcp", "--image-responses", "allow", "--viewport-size", "1280,800",
            "--timeout-navigation", "30000",
        ];
        if (port is { } p) args.AddRange(["--allowed-origins", $"http://localhost:{p};http://127.0.0.1:{p}"]);
        return new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = spec.Key, Command = sandbox.Docker.Exe, Arguments = args,
            // The docker client needs no Krevu settings; the model key in particular never reaches it.
            EnvironmentVariables = new Dictionary<string, string?>
            {
                ["KREVU_DEEPSEEK_API_KEY"] = null,
                ["KREVU_GROQ_API_KEY"] = null,
                ["GROQ_API_KEY"] = null,
            },
            ShutdownTimeout = TimeSpan.FromSeconds(5),
        });
    }

    public Task StopAsync(string runId, McpServerSpec spec, CancellationToken ct) => sandbox.RemoveBrowserAsync(runId, ct);
}

public sealed class McpHostException(string message) : Exception(message);

/// <summary>Whether a server may load now, and why not (docs/mcp-host.md, "Registry gate").</summary>
public sealed record McpGate(bool Ok, McpServerSpec? Spec, string Reason);

/// <summary>What a server returned, before the tool gate caps it: its text, its images, and whether it said it failed.</summary>
public sealed record McpRawResult(string Text, IReadOnlyList<(string MimeType, byte[] Data)> Images, bool IsError);

/// <summary>
/// The API's MCP host (Phase 7, docs/mcp-host.md): loads only servers a person approved in the vault's registry and
/// Krevu enabled, one session per run and server, started on first use and stopped with the run. Each session lists
/// the server's tools once and keeps only Krevu's allowed ones whose arguments match. A crash or a hang ends the
/// session (and removes what it ran in) and returns a clear error. Callers go through the tool gate (mcp.call).
/// </summary>
public sealed class McpHost(IMcpRegistry registry, IMcpLauncher launcher, ILoggerFactory loggers, ILogger<McpHost> log)
{
    /// <summary>How long one call may take before the session is ended.</summary>
    public TimeSpan CallTimeout { get; set; } = TimeSpan.FromSeconds(60);
    public TimeSpan StartTimeout { get; set; } = TimeSpan.FromSeconds(90);

    private sealed class Session(McpClient client, IReadOnlySet<string> tools, IReadOnlyList<string> dropped)
    {
        public McpClient Client { get; } = client;
        public IReadOnlySet<string> Tools { get; } = tools;
        public IReadOnlyList<string> Dropped { get; } = dropped;
    }

    private readonly ConcurrentDictionary<(string Run, string Server), Session> _sessions = new();
    private readonly ConcurrentDictionary<(string Run, string Server), SemaphoreSlim> _starting = new();

    /// <summary>The registry gate: Krevu enables it, the registry says approved, and version and command hash match the pinned record.</summary>
    public McpGate Check(string server)
    {
        var spec = McpCatalog.Find(server);
        if (spec is null) return new(false, null, $"The MCP server \"{server}\" is unknown to Krevu.");
        if (!spec.Enabled) return new(false, spec, $"The MCP server \"{server}\" is not enabled for agents. {spec.Reason}");
        McpRecord? rec;
        try { rec = registry.Find(spec.Slug); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            return new(false, spec, $"The vault's registry could not be read, so \"{server}\" is not loaded.");
        }
        if (rec is null) return new(false, spec, $"The MCP server \"{server}\" is not in the vault's registry.");
        if (rec.Status != "approved") return new(false, spec, $"The MCP server \"{server}\" is not approved by a person (registry status: {rec.Status}).");
        if (rec.ApprovedVersion != spec.Version || rec.PackageVersion != spec.Version)
            return new(false, spec, $"The MCP server \"{server}\" changed: Krevu pins {spec.Version}, the registry has {rec.ApprovedVersion ?? "no approved version"} (package {rec.PackageVersion ?? "?"}).");
        if (rec.CommandHash != spec.CommandHash)
            return new(false, spec, $"The MCP server \"{server}\" changed: its command hash differs from the one Krevu pinned.");
        return new(true, spec, "approved");
    }

    /// <summary>At API start: one line per approved and enabled server, and why the others are not loaded (logged, no run yet to audit).</summary>
    public IReadOnlyList<McpGate> CheckAll()
    {
        var all = McpCatalog.Servers.Select(s => Check(s.Key)).ToList();
        foreach (var g in all)
            if (g.Ok) log.LogInformation("MCP server {Server} {Version}: approved and enabled", g.Spec!.Key, g.Spec.Version);
            else log.LogInformation("MCP server {Server}: not loaded: {Reason}", g.Spec?.Key, g.Reason);
        return all;
    }

    /// <summary>The tools a run's session may call (after the listing): empty when it has not started.</summary>
    public IReadOnlyCollection<string> ToolsOf(string runId, string server) =>
        _sessions.TryGetValue((runId, server), out var s) ? s.Tools : [];

    /// <summary>Krevu's tools the server did not offer with the expected arguments (dropped at listing).</summary>
    public IReadOnlyCollection<string> DroppedOf(string runId, string server) =>
        _sessions.TryGetValue((runId, server), out var s) ? s.Dropped : [];

    public bool Running(string runId, string server) => _sessions.ContainsKey((runId, server));

    private async Task<Session> SessionAsync(string runId, McpServerSpec spec, int? port, CancellationToken ct)
    {
        var key = (runId, spec.Key);
        if (_sessions.TryGetValue(key, out var s)) return s;
        var gate = _starting.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (_sessions.TryGetValue(key, out s)) return s;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(StartTimeout);
            McpClient? client = null;
            try
            {
                var transport = await launcher.StartAsync(runId, spec, port, cts.Token);
                client = await McpClient.CreateAsync(transport, new McpClientOptions
                {
                    ClientInfo = new Implementation { Name = "krevu", Version = "1" },
                }, loggers, cts.Token);
                var listed = await client.ListToolsAsync(cancellationToken: cts.Token);
                var (tools, dropped) = Filter(spec, listed.Select(t => (t.Name, (JsonElement?)t.ProtocolTool.InputSchema)));
                foreach (var d in dropped) log.LogWarning("MCP {Server}: tool {Tool} not usable: {Why}", spec.Key, d.Tool, d.Why);
                s = new Session(client, tools, [.. dropped.Select(d => d.Tool)]);
                _sessions[key] = s;
                log.LogInformation("MCP {Server} started for {Run}: {Count} tools usable", spec.Key, runId, tools.Count);
                return s;
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                if (client is not null) await client.DisposeAsync();
                await launcher.StopAsync(runId, spec, CancellationToken.None);
                throw new McpHostException(e is OperationCanceledException
                    ? $"The {spec.Key} server did not start within {StartTimeout.TotalSeconds:0} s."
                    : $"The {spec.Key} server could not start: {Short(e.Message)}");
            }
        }
        finally { gate.Release(); }
    }

    /// <summary>
    /// The listing check: each of Krevu's allowed tools must be offered, with an object schema that has every argument
    /// Krevu passes. Tools the server offers beyond Krevu's list are never callable, whatever it adds later.
    /// </summary>
    public static (IReadOnlySet<string> Tools, IReadOnlyList<(string Tool, string Why)> Dropped) Filter(McpServerSpec spec, IEnumerable<(string Name, JsonElement? Schema)> listed)
    {
        var offered = listed.GroupBy(t => t.Name).ToDictionary(g => g.Key, g => g.First().Schema);
        HashSet<string> ok = [];
        List<(string, string)> dropped = [];
        foreach (var t in spec.Tools)
        {
            if (!offered.TryGetValue(t.Name, out var schema)) { dropped.Add((t.Name, "the server does not offer it")); continue; }
            if (t.Arguments.Count > 0)
            {
                if (schema is not { ValueKind: JsonValueKind.Object } sc || !sc.TryGetProperty("properties", out var props) || props.ValueKind != JsonValueKind.Object)
                {
                    dropped.Add((t.Name, "its argument schema is not an object with properties"));
                    continue;
                }
                var missing = t.Arguments.Where(a => !props.TryGetProperty(a, out _)).ToList();
                if (missing.Count > 0) { dropped.Add((t.Name, "its schema lacks " + string.Join(", ", missing))); continue; }
            }
            ok.Add(t.Name);
        }
        return (ok, dropped);
    }

    /// <summary>
    /// Calls one tool. The tool gate has already decided the agent may, and checked the arguments. A tool the listing
    /// dropped (or never offered) is refused here too. A crash or a call past <see cref="CallTimeout"/> ends the session.
    /// </summary>
    public async Task<McpRawResult> CallAsync(string runId, string server, string tool, IReadOnlyDictionary<string, object?> args, int? port, CancellationToken ct)
    {
        var gate = Check(server);
        if (!gate.Ok) throw new McpHostException(gate.Reason);
        var spec = gate.Spec!;
        var session = await SessionAsync(runId, spec, port, ct);
        if (!session.Tools.Contains(tool))
            throw new McpHostException($"The {server} server has no usable tool \"{tool}\".");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(CallTimeout);
        CallToolResult result;
        try
        {
            result = await session.Client.CallToolAsync(tool, args, cancellationToken: cts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            await EndAsync(runId, spec);
            throw new McpHostException($"The {server} server did not answer {tool} within {CallTimeout.TotalSeconds:0} s, so it was stopped.");
        }
        catch (Exception e) when (e is not OperationCanceledException and not McpProtocolException)
        {
            await EndAsync(runId, spec);
            throw new McpHostException($"The {server} server stopped during {tool}: {Short(e.Message)}");
        }
        catch (McpProtocolException e)
        {
            return new McpRawResult(Short(e.Message), [], true);
        }
        var text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(b => b.Text));
        var images = result.Content.OfType<ImageContentBlock>()
            .Select(b => (b.MimeType ?? "application/octet-stream", b.DecodedData.ToArray())).ToList();
        return new McpRawResult(text, images, result.IsError == true);
    }

    private async Task EndAsync(string runId, McpServerSpec spec)
    {
        if (_sessions.TryRemove((runId, spec.Key), out var s))
        {
            try { await s.Client.DisposeAsync(); }
            catch (Exception e) { log.LogDebug(e, "MCP {Server}: closing the session failed", spec.Key); }
        }
        await launcher.StopAsync(runId, spec, CancellationToken.None);
    }

    /// <summary>The run ended, was stopped, or lost its sandbox: every server of the run goes, with what it ran in.</summary>
    public async Task StopRunAsync(string runId)
    {
        foreach (var spec in McpCatalog.Servers.Where(s => s.Enabled))
        {
            var had = _sessions.ContainsKey((runId, spec.Key));
            await EndAsync(runId, spec);
            if (had) log.LogInformation("MCP {Server} stopped for {Run}", spec.Key, runId);
        }
    }

    private static string Short(string s) => s.Length > 300 ? s[..300] + "..." : s;
}
