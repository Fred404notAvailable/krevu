using System.Text.Json.Nodes;
using Krevu.Contracts;

namespace Krevu.Api.Tests;

/// <summary>
/// Step 8, test 13: the cost cap is reached while a sub-agent works. The db sub-agent's first call
/// costs $3 or more (scripted usage) against the $2 cap: its write lands in the sandbox, then the next
/// call's precheck stops the run cleanly (budget.reached, run.stopped cost_cap) and the sandbox goes.
/// </summary>
[Trait("Category", "Docker")]
public sealed class CostCapSandboxTests : IDisposable
{
    private readonly VaultFixture _vault = new();
    private readonly string _script = Path.Combine(Path.GetTempPath(), $"krevu-script-cap-{Guid.NewGuid():N}.json");

    public void Dispose()
    {
        _vault.Dispose();
        try { File.Delete(_script); } catch (IOException) { }
    }

    [DockerFact]
    public async Task ACapReachedDuringASubAgentStopsTheRunAndRemovesTheSandbox()
    {
        File.WriteAllText(_script, new JsonObject
        {
            ["developer/task:db"] = new JsonArray(
                new JsonObject
                {
                    ["tool_calls"] = new JsonArray(new JsonObject { ["name"] = "fs_write", ["arguments"] = new JsonObject { ["path"] = "src/db.ts", ["content"] = "export const db = 1;\n" } }),
                    ["usage"] = new JsonObject { ["input"] = 20_000_000, ["output"] = 10 },   // $3 off-peak, $6 at peak: over the $2 cap either way
                },
                new JsonObject { ["tool_calls"] = new JsonArray(new JsonObject { ["name"] = "finish", ["arguments"] = new JsonObject { ["summary"] = "db" } }) }),
            // auth waits on db's thread's cost: give it nothing expensive.
        }.ToJsonString());
        using var f = new KrevuFactory(new()
        {
            ["Krevu:Worker:Enabled"] = "true",
            ["Krevu:Worker:Python"] = KrevuFactory.Python,
            ["Krevu:Worker:WorkingDir"] = Path.Combine(KrevuFactory.RepoRoot, "worker"),
            ["Krevu:Worker:Env:KREVU_WORKER_SPEED"] = "0",
            ["Krevu:Worker:Env:KREVU_WORKER_ENGINE"] = "graph",
            ["Krevu:Worker:Env:KREVU_MODEL_SCRIPT"] = _script,
            ["Krevu:Worker:MaxBackoffSeconds"] = "1",
            ["Krevu:Vault:DataDir"] = _vault.DataDir,
        }, kestrel: true);
        var c = f.CreateClient();
        var link = f.Service<Krevu.Api.Worker.WorkerLink>();
        await Wait.Until(() => link.State == Krevu.Api.Worker.WorkerState.Running, "the worker", f);
        var (_, _, runId) = await TestApi.StartRun(f);
        await GraphWait.Answer(c, runId, await GraphWait.For(f, c, runId, "gate.opened"));

        var stopped = await GraphWait.For(f, c, runId, "run.stopped", 1, TimeSpan.FromMinutes(3));
        Assert.Equal("cost_cap", (string)stopped["payload"]!["reason"]!);
        var events = await GraphWait.Events(c, runId);
        Assert.Contains(events, e => (string)e["type"]! == "budget.reached");
        Assert.Contains(events, e => (string)e["type"]! == "file.changed" && (string)e["payload"]!["path"]! == "src/db.ts");   // it was mid-Developer
        Assert.DoesNotContain(events, e => (string)e["type"]! == "tests.started");
        Assert.DoesNotContain(events, e => (string)e["type"]! == "run.failed");
        await Wait.Until(async () => (await f.Service<Krevu.Api.Sandbox.SandboxService>().ContainersAsync()).Count == 0, "the sandbox to be removed", f);
    }
}
