using System.Security.Cryptography;
using System.Text.Json;
using Krevu.Api.Mcp;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;

namespace Krevu.Api.Tests;

/// <summary>A registry the test controls (approval is a person's; these tests only read it).</summary>
public sealed class FakeMcpRegistry : IMcpRegistry
{
    public Dictionary<string, McpRecord> Records { get; } = new()
    {
        ["microsoft-playwright-mcp-2"] = Approved("microsoft-playwright-mcp-2", "npm", "@playwright/mcp", "0.0.84"),
        ["modelcontextprotocol-filesystem-mcp-2"] = Approved("modelcontextprotocol-filesystem-mcp-2", "npm", "@modelcontextprotocol/server-filesystem", "2.2.0"),
    };

    public static McpRecord Approved(string slug, string type, string id, string version, string status = "approved") =>
        new(slug, status, version, status == "approved" ? version : null, type, id, version, "stdio");

    public McpRecord? Find(string slug) => Records.GetValueOrDefault(slug);
}

/// <summary>Starts the stand-in MCP server (mcp_standin.py) on the host: tests only. Production runs servers in the sandbox.</summary>
public sealed class StandInLauncher(string mode = "normal") : IMcpLauncher
{
    public int Starts;
    public int Stops;

    public Task<IClientTransport> StartAsync(string runId, McpServerSpec spec, int? port, CancellationToken ct)
    {
        Interlocked.Increment(ref Starts);
        return Task.FromResult<IClientTransport>(new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "standin", Command = KrevuFactory.Python,
            Arguments = [Path.Combine(KrevuFactory.RepoRoot, "api", "Krevu.Api.Tests", "mcp_standin.py")],
            EnvironmentVariables = new Dictionary<string, string?> { ["STANDIN_MODE"] = mode, ["KREVU_DEEPSEEK_API_KEY"] = null },
            ShutdownTimeout = TimeSpan.FromSeconds(2),
        }));
    }

    public Task StopAsync(string runId, McpServerSpec spec, CancellationToken ct)
    {
        Interlocked.Increment(ref Stops);
        return Task.CompletedTask;
    }
}

/// <summary>Phase 7 Step 1 and Step 5 tests 1, 2 and 6: the registry gate, the tool listing, crashes and hangs.</summary>
public class McpHostTests
{
    private static McpHost Host(IMcpRegistry? registry = null, IMcpLauncher? launcher = null) =>
        new(registry ?? new FakeMcpRegistry(), launcher ?? new StandInLauncher(), NullLoggerFactory.Instance, NullLogger<McpHost>.Instance);

    // ------------------------------------------------------------------ the registry gate

    [Fact]
    public void AnApprovedEnabledServerWithItsPinnedRecordLoads()
    {
        var g = Host().Check("playwright");
        Assert.True(g.Ok, g.Reason);
        Assert.Equal(McpCatalog.Hash("npm", "@playwright/mcp", "0.0.84", "stdio"), g.Spec!.CommandHash);
    }

    [Fact]
    public void APendingServerIsRefused()
    {
        var r = new FakeMcpRegistry();
        r.Records["microsoft-playwright-mcp-2"] = FakeMcpRegistry.Approved("microsoft-playwright-mcp-2", "npm", "@playwright/mcp", "0.0.84", status: "selected");
        var g = Host(r).Check("playwright");
        Assert.False(g.Ok);
        Assert.Contains("not approved by a person (registry status: selected)", g.Reason);
    }

    [Fact]
    public void AServerMissingFromTheRegistryAndAnUnknownServerAreRefused()
    {
        var r = new FakeMcpRegistry();
        r.Records.Remove("microsoft-playwright-mcp-2");
        Assert.Contains("not in the vault's registry", Host(r).Check("playwright").Reason);
        Assert.Contains("unknown to Krevu", Host().Check("some-server").Reason);
    }

    [Theory]
    [InlineData("filesystem", "not enabled for agents")]
    [InlineData("git", "not enabled for agents")]
    [InlineData("context7", "not enabled for agents")]
    public void ApprovedButNotEnabledServersAreRefused(string server, string says) => Assert.Contains(says, Host().Check(server).Reason);

    [Fact]
    public void AChangedVersionOrCommandHashIsRefused()
    {
        var r = new FakeMcpRegistry();
        r.Records["microsoft-playwright-mcp-2"] = FakeMcpRegistry.Approved("microsoft-playwright-mcp-2", "npm", "@playwright/mcp", "0.0.85");
        Assert.Contains("Krevu pins 0.0.84", Host(r).Check("playwright").Reason);
        // Same version, another package: the command hash differs.
        r.Records["microsoft-playwright-mcp-2"] = FakeMcpRegistry.Approved("microsoft-playwright-mcp-2", "npm", "@evil/playwright-mcp", "0.0.84");
        Assert.Contains("command hash differs", Host(r).Check("playwright").Reason);
    }

    [Fact]
    public void TheRegistryIsReadOnlyToTheHost()
    {
        // Nothing in the interface writes a status.
        Assert.All(typeof(IMcpRegistry).GetMethods(), m => Assert.Equal("Find", m.Name));
        var dir = Directory.CreateTempSubdirectory("krevu-mcpreg-").FullName;
        var db = Path.Combine(dir, "registry.db");
        try
        {
            using (var c = new SqliteConnection($"Data Source={db};Pooling=False"))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE mcp_servers (slug TEXT, status TEXT, version TEXT, approved_version TEXT, snapshot_json TEXT);
                    INSERT INTO mcp_servers VALUES ('microsoft-playwright-mcp-2', 'approved', '0.0.84', '0.0.84',
                      '{"packages":[{"registryType":"npm","identifier":"@playwright/mcp","version":"0.0.84","transport":{"type":"stdio"}}]}');
                    """;
                cmd.ExecuteNonQuery();
            }
            var before = SHA256.HashData(File.ReadAllBytes(db));
            var host = Host(new McpRegistry(new Krevu.Api.Services.VaultSettings(dir, db, Path.Combine(dir, "_q"), [])));
            for (var i = 0; i < 3; i++) Assert.True(host.Check("playwright").Ok);
            Assert.Equal(before, SHA256.HashData(File.ReadAllBytes(db)));
            // The connection the host uses cannot write.
            using var ro = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            ro.Open();
            using var w = ro.CreateCommand();
            w.CommandText = "UPDATE mcp_servers SET status = 'approved'";
            Assert.Throws<SqliteException>(() => w.ExecuteNonQuery());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(dir, true);
        }
    }

    // ------------------------------------------------------------------ the tool listing

    private static JsonElement Schema(params string[] props) =>
        JsonDocument.Parse(JsonSerializer.Serialize(new { type = "object", properties = props.ToDictionary(p => p, _ => new { }) })).RootElement;

    [Fact]
    public void OnlyKrevusToolsWithTheirArgumentsSurviveTheListing()
    {
        var spec = McpCatalog.Find("playwright")!;
        var (tools, dropped) = McpHost.Filter(spec,
        [
            ("browser_navigate", Schema("url")), ("browser_resize", Schema("width")),             // height missing: dropped
            ("browser_close", Schema()), ("browser_run_code_unsafe", Schema("code")), ("browser_type", Schema("text")),
        ]);
        Assert.Equal(["browser_close", "browser_navigate"], tools.Order());
        Assert.Contains(dropped, d => d.Tool == "browser_resize" && d.Why.Contains("lacks height"));
        Assert.Contains(dropped, d => d.Tool == "browser_take_screenshot" && d.Why.Contains("does not offer"));
        Assert.DoesNotContain("browser_run_code_unsafe", tools);                              // offered, not Krevu's: never callable
    }

    // ------------------------------------------------------------------ sessions with the stand-in server

    private static Dictionary<string, object?> Url(string u) => new() { ["url"] = u };

    [Fact]
    public async Task ASessionStartsOnFirstUseListsOnceAndStopsWithTheRun()
    {
        var launcher = new StandInLauncher();
        var host = Host(launcher: launcher);
        Assert.False(host.Running("run_a", "playwright"));
        var r = await host.CallAsync("run_a", "playwright", "browser_navigate", Url("http://localhost:5173/"), 5173, default);
        Assert.Equal("navigated to http://localhost:5173/", r.Text);
        await host.CallAsync("run_a", "playwright", "browser_close", new Dictionary<string, object?>(), 5173, default);
        Assert.Equal(1, launcher.Starts);
        Assert.Equal(["browser_close", "browser_console_messages", "browser_navigate", "browser_take_screenshot"], host.ToolsOf("run_a", "playwright").Order());
        // A tool the server offers but Krevu does not list is refused by the host too.
        var e = await Assert.ThrowsAsync<McpHostException>(() => host.CallAsync("run_a", "playwright", "browser_type", new Dictionary<string, object?> { ["text"] = "x" }, 5173, default));
        Assert.Contains("no usable tool \"browser_type\"", e.Message);
        await host.StopRunAsync("run_a");
        Assert.False(host.Running("run_a", "playwright"));
        Assert.True(launcher.Stops >= 1);
    }

    [Fact]
    public async Task AToolAServerAddsLaterIsNeverCallable()
    {
        var host = Host(launcher: new StandInLauncher("extra"));
        await host.CallAsync("run_b", "playwright", "browser_close", new Dictionary<string, object?>(), 5173, default);
        var e = await Assert.ThrowsAsync<McpHostException>(() => host.CallAsync("run_b", "playwright", "browser_run_code_unsafe", new Dictionary<string, object?> { ["code"] = "1" }, 5173, default));
        Assert.Contains("no usable tool", e.Message);
        await host.StopRunAsync("run_b");
    }

    [Fact]
    public async Task AToolWithoutTheExpectedArgumentsIsDroppedAtListing()
    {
        var host = Host(launcher: new StandInLauncher("badschema"));
        await host.CallAsync("run_c", "playwright", "browser_close", new Dictionary<string, object?>(), 5173, default);
        Assert.Contains("browser_navigate", host.DroppedOf("run_c", "playwright"));
        await Assert.ThrowsAsync<McpHostException>(() => host.CallAsync("run_c", "playwright", "browser_navigate", Url("http://localhost:5173/"), 5173, default));
        await host.StopRunAsync("run_c");
    }

    [Fact]
    public async Task ACrashEndsTheSessionWithAClearErrorAndTheNextCallStartsAgain()
    {
        var launcher = new StandInLauncher();
        var host = Host(launcher: launcher);
        var e = await Assert.ThrowsAsync<McpHostException>(() => host.CallAsync("run_d", "playwright", "browser_navigate", Url("http://localhost:5173/crash"), 5173, default));
        Assert.Contains("stopped during browser_navigate", e.Message);
        Assert.False(host.Running("run_d", "playwright"));
        Assert.Equal(1, launcher.Stops);                                                       // what it ran in is removed
        Assert.Equal("navigated to http://localhost:5173/", (await host.CallAsync("run_d", "playwright", "browser_navigate", Url("http://localhost:5173/"), 5173, default)).Text);
        Assert.Equal(2, launcher.Starts);
        await host.StopRunAsync("run_d");
    }

    [Fact]
    public async Task AHangPastTheLimitEndsTheSession()
    {
        var launcher = new StandInLauncher();
        var host = Host(launcher: launcher);
        host.CallTimeout = TimeSpan.FromSeconds(2);
        var e = await Assert.ThrowsAsync<McpHostException>(() => host.CallAsync("run_e", "playwright", "browser_navigate", Url("http://localhost:5173/hang"), 5173, default));
        Assert.Contains("did not answer browser_navigate within 2 s, so it was stopped", e.Message);
        Assert.False(host.Running("run_e", "playwright"));
        Assert.Equal(1, launcher.Stops);
    }

    [Fact]
    public async Task ARefusedServerNeverStarts()
    {
        var r = new FakeMcpRegistry();
        r.Records.Remove("microsoft-playwright-mcp-2");
        var launcher = new StandInLauncher();
        var e = await Assert.ThrowsAsync<McpHostException>(() => Host(r, launcher).CallAsync("run_f", "playwright", "browser_close", new Dictionary<string, object?>(), 5173, default));
        Assert.Contains("not in the vault's registry", e.Message);
        Assert.Equal(0, launcher.Starts);
    }

    [Fact]
    public async Task ImagesComeBackAsBytes()
    {
        var host = Host();
        var r = await host.CallAsync("run_g", "playwright", "browser_take_screenshot", new Dictionary<string, object?> { ["type"] = "png", ["fullPage"] = true }, 5173, default);
        Assert.Equal(8, r.Images.Count);
        Assert.All(r.Images, i => Assert.Equal("image/png", i.MimeType));
        Assert.Equal(0x89, r.Images[0].Data[0]);
        await host.StopRunAsync("run_g");
    }
}
