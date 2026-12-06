using Krevu.Api.Mcp;
using Krevu.Api.Sandbox;
using Microsoft.Extensions.Logging.Abstractions;

namespace Krevu.Api.Tests;

/// <summary>
/// Phase 7 Step 1 against real Docker: the approved Playwright MCP server runs in the run's browser sidecar (the
/// sandbox's network namespace, no network of its own), reaches the project's dev server on localhost, and leaves
/// nothing behind after the run ends, is stopped, or the API restarts.
/// </summary>
[Trait("Category", "Docker")]
public class McpDockerTests
{
    private const int Port = 4173;

    /// <summary>A sandbox with a tiny web server running in it on <see cref="Port"/>.</summary>
    private static async Task<SandboxFixture> Served()
    {
        var f = new SandboxFixture("1g");
        File.WriteAllText(Path.Combine(f.Project, "server.js"),
            "require('http').createServer((q, s) => { s.setHeader('content-type', 'text/html'); " +
            "s.end('<!doctype html><title>Todo</title><h1>Hello</h1>'); }).listen(" + Port + ", '127.0.0.1');\n");
        await f.Sandbox.CreateAsync(f.RunId, f.Project);
        var r = await f.Sandbox.ExecAsync(f.RunId, "nohup node server.js >/tmp/serve.log 2>&1 & sleep 1");
        Assert.Equal(0, r.ExitCode);
        return f;
    }

    private static McpHost Host(SandboxService s) =>
        new(new FakeMcpRegistry(), new DockerMcpLauncher(s), NullLoggerFactory.Instance, NullLogger<McpHost>.Instance);

    private static async Task<IReadOnlyList<string>> Containers(SandboxService s) => await s.ContainersAsync();

    [DockerFact]
    public async Task PlaywrightRunsInTheSidecarAndReachesOnlyTheSandboxsLocalhost()
    {
        using var f = await Served();
        var host = Host(f.Sandbox);
        host.StartTimeout = TimeSpan.FromMinutes(10);                                    // the first use builds the browser image
        var nav = await host.CallAsync(f.RunId, "playwright", "browser_navigate", new Dictionary<string, object?> { ["url"] = $"http://localhost:{Port}/" }, Port, default);
        Assert.False(nav.IsError, nav.Text);
        Assert.Contains("Todo", nav.Text);
        Assert.Equal(8, host.ToolsOf(f.RunId, "playwright").Count);                       // Krevu's eight, of the 25 it offers
        Assert.Contains(SandboxService.BrowserName(f.RunId), await Containers(f.Sandbox));
        var shot = await host.CallAsync(f.RunId, "playwright", "browser_take_screenshot", new Dictionary<string, object?> { ["type"] = "png", ["fullPage"] = true }, Port, default);
        var png = Assert.Single(shot.Images);
        Assert.Equal("image/png", png.MimeType);
        Assert.True(png.Data.Length > 1000);

        // No network of its own: an outside address does not load (the sidecar shares the sandbox's "none" network).
        var outside = await host.CallAsync(f.RunId, "playwright", "browser_navigate", new Dictionary<string, object?> { ["url"] = "http://example.com/" }, Port, default);
        Assert.True(outside.IsError || !outside.Text.Contains("Example Domain"), outside.Text);

        // The run ends: the sandbox goes, the sidecar with it, and nothing is left.
        await host.StopRunAsync(f.RunId);
        await f.Sandbox.DestroyAsync(f.RunId);
        Assert.Empty(await Containers(f.Sandbox));
    }

    [DockerFact]
    public async Task DestroyingTheSandboxEndsTheSessionAndAnApiRestartRemovesAnOrphanSidecar()
    {
        using var f = await Served();
        var host = Host(f.Sandbox);
        host.StartTimeout = TimeSpan.FromMinutes(10);
        f.Sandbox.Destroyed += id => host.StopRunAsync(id);                               // as Program.cs wires it
        await host.CallAsync(f.RunId, "playwright", "browser_navigate", new Dictionary<string, object?> { ["url"] = $"http://localhost:{Port}/" }, Port, default);
        Assert.True(host.Running(f.RunId, "playwright"));
        await f.Sandbox.CloseAsync(f.RunId);                                              // Stop
        Assert.False(host.Running(f.RunId, "playwright"));
        Assert.Empty(await Containers(f.Sandbox));

        // A crash leaves a sidecar behind; the next API start (CleanupOrphansAsync) removes it.
        var run2 = f.RunId + "b";
        await f.Sandbox.CreateAsync(run2, f.Project);
        await f.Sandbox.EnsureBrowserAsync(run2);
        Assert.Contains(SandboxService.BrowserName(run2), await Containers(f.Sandbox));
        var restarted = f.Make(f.Sandbox.Options.Instance);
        Assert.True(await restarted.CleanupOrphansAsync() >= 2);
        Assert.Empty(await Containers(restarted));
    }
}
