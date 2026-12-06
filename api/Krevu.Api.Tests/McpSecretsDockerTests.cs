using System.Text.Json.Nodes;
using Krevu.Api.Data;
using Krevu.Api.Mcp;
using Krevu.Api.Sandbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Krevu.Api.Tests;

/// <summary>
/// Phase 7 Step 5, test 12, against Docker with the real Playwright server: the model key (stored through the API
/// and in the API's own environment) and a secret planted in the checked page appear in no tool response, event,
/// trace, audit row, audit export, log line, screenshot name, container environment or container command,
/// including after errors (a refused call, a failed one).
/// </summary>
[Trait("Category", "Docker")]
[Collection("ProcessEnvironment")]
public sealed class McpSecretsDockerTests : IDisposable
{
    private const string Key = "sk-deepseek-MCP-LEAK-CHECK-4b9d";
    private const string Planted = "ghp_PLANTEDpageSecret0123456789";
    private readonly string? _before = Environment.GetEnvironmentVariable("KREVU_DEEPSEEK_API_KEY");

    public McpSecretsDockerTests() => Environment.SetEnvironmentVariable("KREVU_DEEPSEEK_API_KEY", Key);
    public void Dispose() => Environment.SetEnvironmentVariable("KREVU_DEEPSEEK_API_KEY", _before);

    /// <summary>The page shows both secrets, logs them to the console, and asks for a URL that holds one.</summary>
    private const string Page = "<!doctype html><html><head><title>Leak " + Key + "</title></head><body>" +
        "<h1>Token " + Planted + "</h1><p>" + Key + "</p><img src=\"/missing.png?t=" + Planted + "\" alt=\"x\">" +
        "<script>console.error('key " + Key + " token " + Planted + "');</script></body></html>\n";

    private static JsonObject Mcp(string tool, JsonObject? args = null) =>
        new() { ["server"] = "playwright", ["tool"] = tool, ["arguments"] = args ?? [] };

    private static void Clean(string what, string text)
    {
        Assert.False(text.Contains(Key, StringComparison.Ordinal), $"the key is in {what}");
        Assert.False(text.Contains(Planted, StringComparison.Ordinal), $"the planted secret is in {what}");
    }

    [DockerFact]
    public async Task NoSecretLeavesThroughTheMcpHostTheGateOrTheBrowser()
    {
        using var f = new KrevuFactory(record: true, services: s =>
        {
            s.RemoveAll<IMcpRegistry>();
            s.AddSingleton<IMcpRegistry>(new FakeMcpRegistry());
        });
        var c = f.CreateClient();
        Assert.True((await c.PutAsync("/api/secrets/model-key", TestApi.Body(new JsonObject { ["provider"] = "DeepSeek", ["key"] = Key }))).IsSuccessStatusCode);
        using var r = await WorkToolsTests.ApprovedOn(f, f.ActAsWorker());
        Directory.CreateDirectory(Path.Combine(r.Workspace, "public"));
        await File.WriteAllTextAsync(Path.Combine(r.Workspace, "public", "index.html"), Page);
        await r.Ok("check.run", [], "api_backend");
        Assert.True((bool)(await r.Ask("serve.start", new() { ["frontend"] = true }, "qa"))["result"]!["started"]!);

        var answers = new List<JsonObject>
        {
            await r.Ask("mcp.call", Mcp("browser_navigate", new() { ["url"] = "http://localhost:4173/" }), "qa"),
            await r.Ask("mcp.call", Mcp("browser_evaluate", new() { ["function"] = "page-facts" }), "qa"),
            await r.Ask("mcp.call", Mcp("browser_take_screenshot", new() { ["type"] = "png", ["fullPage"] = true }), "qa"),
            await r.Ask("mcp.call", Mcp("browser_console_messages", new() { ["level"] = "error" }), "qa"),
            await r.Ask("mcp.call", Mcp("browser_network_requests", new() { ["static"] = false }), "qa"),
            // After errors: a refused URL that carries a secret, and a refused agent.
            await r.Ask("mcp.call", Mcp("browser_navigate", new() { ["url"] = "http://example.com/?k=" + Key }), "qa"),
            await r.Ask("mcp.call", Mcp("browser_navigate", new() { ["url"] = "http://localhost:4173/?t=" + Planted }), "developer"),
        };
        Assert.Contains("[redacted]", (string)answers[0]["result"]!["text"]!);            // the page was read, its secrets masked
        Assert.Contains("[redacted]", (string)answers[3]["result"]!["text"]!);
        for (var i = 0; i < answers.Count; i++) Clean($"tool answer {i}", answers[i].ToJsonString());

        // The browser sidecar: its environment and command, and every process in it.
        var docker = new DockerCli();
        var inspect = (await docker.RunAsync(["inspect", SandboxService.BrowserName(r.RunId)], timeout: TimeSpan.FromSeconds(30))).Text;
        Clean("the browser sidecar", inspect);
        Assert.DoesNotContain("KREVU_DEEPSEEK_API_KEY", inspect);
        var ps = (await docker.RunAsync(["exec", SandboxService.BrowserName(r.RunId), "sh", "-c", "cat /proc/*/cmdline /proc/*/environ 2>/dev/null | tr '\\0' '\\n'"], timeout: TimeSpan.FromSeconds(30))).Text;
        Assert.DoesNotContain(Key, ps);
        Assert.DoesNotContain("KREVU_DEEPSEEK_API_KEY", ps);
        Clean("the sandbox", await f.Service<SandboxService>().InspectAsync(r.RunId));

        // What the API keeps and serves: the audit rows, the audit export, the trace, the events, the run files, the logs.
        using (var scope = f.Services.CreateScope())
        {
            var rows = await scope.ServiceProvider.GetRequiredService<KrevuDb>().ToolAudit.Where(a => a.RunId == r.RunId).ToListAsync();
            Assert.Contains(rows, a => a.Tool == "mcp.call" && a.Decision == "denied");
            foreach (var a in rows) Clean($"audit row {a.RequestId}", a.ArgumentsJson + a.Reason + a.ResultSummary);
        }
        Clean("the audit export", await c.GetStringAsync($"/api/runs/{r.RunId}/audit"));
        Clean("the trace", await c.GetStringAsync($"/api/runs/{r.RunId}/trace"));
        Clean("the events", await c.GetStringAsync($"/api/runs/{r.RunId}/events"));
        var shots = Path.Combine(f.DataDir, "runs", r.RunId, "files");
        Assert.NotEmpty(Directory.GetFiles(shots));
        Assert.All(Directory.GetFiles(shots), p => Assert.Matches("^f_[0-9a-f]{20}\\.png$", Path.GetFileName(p)));
        Assert.DoesNotContain(f.Logs.Lines, l => l.Contains(Key) || l.Contains(Planted));

        await f.Service<SandboxService>().DestroyAsync(r.RunId);
        Assert.DoesNotContain(await f.Service<SandboxService>().ContainersAsync(), n => n.Contains(r.RunId));
    }
}
