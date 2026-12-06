using System.Text.Json.Nodes;
using Krevu.Api.Mcp;
using Krevu.Api.Sandbox;
using Krevu.Api.Services;

namespace Krevu.Api.Tests;

/// <summary>
/// Phase 7 Step 5, test 6: however a run ends (finished, stopped by you, stopped at its cost cap), the API
/// removes its sandbox and its browser sidecar, and the MCP session with them: <c>docker ps</c> shows nothing
/// of the run. A run that is only interrupted keeps them, to continue. (Stop through the endpoint, a whole graph
/// run, and an API restart are in VisualDockerTests and McpDockerTests.)
/// </summary>
[Trait("Category", "Docker")]
public class RunEndDockerTests
{
    [DockerFact]
    public Task Finished() => Ends("run.finished", null);

    [DockerFact]
    public Task StoppedAtTheCostCap() => Ends("run.stopped", "cost_cap");

    [DockerFact]
    public Task StoppedByYou() => Ends("run.stopped", "user");

    /// <summary>A run that ends leaves no sandbox and no browser behind.</summary>
    private static async Task Ends(string type, string? reason)
    {
        using var f = new KrevuFactory(record: true);
        var (_, _, runId) = await TestApi.StartRun(f);
        var sandbox = f.Service<SandboxService>();
        var folder = Directory.CreateTempSubdirectory("krevu-runend-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "package.json"), "{ \"name\": \"runend\", \"private\": true }\n");
            await sandbox.CreateAsync(runId, folder);
            await sandbox.EnsureBrowserAsync(runId);
            Assert.Contains(SandboxService.BrowserName(runId), await sandbox.ContainersAsync());

            var hub = f.Service<EventHub>();
            var payload = type == "run.finished"
                ? new JsonObject { ["stats"] = new JsonObject { ["filesChanged"] = 1, ["testsPassing"] = 1, ["testsTotal"] = 1, ["cost"] = 0.01, ["durationMs"] = 1000 } }
                : new JsonObject { ["reason"] = reason, ["detail"] = reason == "cost_cap" ? "Stopped at your cost cap of $2.00." : "You stopped the run." };
            await hub.AppendAsync(hub.Make(type, runId, payload));
            await Wait.Until(async () => !(await sandbox.ContainersAsync()).Any(n => n.Contains(runId)), "no container of the run", f);
            Assert.False(f.Service<McpHost>().Running(runId, "playwright"));
        }
        finally
        {
            await sandbox.DestroyAsync(runId);
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }

    [DockerFact]
    public async Task AnInterruptedRunKeepsItsSandboxToContinue()
    {
        using var f = new KrevuFactory(record: true);
        var (_, _, runId) = await TestApi.StartRun(f);
        var sandbox = f.Service<SandboxService>();
        var folder = Directory.CreateTempSubdirectory("krevu-runend-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "package.json"), "{ \"name\": \"runend\", \"private\": true }\n");
            await sandbox.CreateAsync(runId, folder);
            var hub = f.Service<EventHub>();
            await hub.AppendAsync(hub.Make("run.failed", runId, new JsonObject { ["reason"] = "interrupted", ["message"] = "The worker stopped." }));
            await Task.Delay(1500);
            Assert.Contains(await sandbox.ContainersAsync(), n => n.Contains(runId));
        }
        finally
        {
            await sandbox.DestroyAsync(runId);
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }
}
