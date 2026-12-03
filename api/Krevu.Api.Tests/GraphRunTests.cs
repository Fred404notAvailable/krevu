using System.Text.Json.Nodes;
using Krevu.Api.Data;
using Krevu.Api.Worker;
using Krevu.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Krevu.Api.Tests;

/// <summary>
/// Step 9: whole runs through the real API and the worker's LangGraph engine with the scripted
/// model: the real Prompt Optimizer and Architect read the project and the vault through the
/// tool gate, Gate 1 waits, and a run waiting at Gate 1 is approved after the worker or the API
/// starts again.
/// </summary>
public sealed class GraphRunTests : IDisposable
{
    private readonly VaultFixture _vault = new();
    public void Dispose() => _vault.Dispose();

    private KrevuFactory Graph(string? dataDir = null) => new(new()
    {
        ["Krevu:Worker:Enabled"] = "true",
        ["Krevu:Worker:Python"] = KrevuFactory.Python,
        ["Krevu:Worker:WorkingDir"] = Path.Combine(KrevuFactory.RepoRoot, "worker"),
        ["Krevu:Worker:Env:KREVU_WORKER_SPEED"] = "0",
        ["Krevu:Worker:Env:KREVU_WORKER_ENGINE"] = "graph",
        ["Krevu:Worker:MaxBackoffSeconds"] = "1",
        ["Krevu:Vault:DataDir"] = _vault.DataDir,
    }, dataDir: dataDir, kestrel: true);

    private static async Task<HttpClient> Ready(KrevuFactory f, int launches = 1)
    {
        var c = f.CreateClient();
        var link = f.Service<WorkerLink>();
        await Wait.Until(() => link.State == WorkerState.Running && link.Launches >= launches, $"worker launch {launches}", f);
        return c;
    }

    private static async Task<List<JsonObject>> Events(HttpClient c, string runId) =>
        JsonNode.Parse(await c.GetStringAsync($"/api/runs/{runId}/events"))!["events"]!.AsArray().Select(e => e!["event"]!.AsObject()).ToList();

    private static string Type(JsonObject e) => (string)e["type"]!;

    private static async Task<JsonObject> WaitFor(KrevuFactory f, HttpClient c, string runId, string type, int count = 1)
    {
        List<JsonObject> events = [];
        await Wait.Until(async () => (events = await Events(c, runId)).Count(e => Type(e) == type) >= count
                                     || events.Any(e => Type(e) is "run.failed" or "run.stopped"),
            $"{type} #{count}", f, async () => string.Join(", ", (await Events(c, runId)).Select(Type)));
        var hit = events.Where(e => Type(e) == type).Skip(count - 1).FirstOrDefault();
        Assert.True(hit is not null, $"the run ended first: {string.Join(", ", events.Select(Type))} :: {events[^1].ToJsonString()}");
        return hit!;
    }

    private static async Task Answer(HttpClient c, string runId, JsonObject gate, string decision = "approve")
    {
        var res = await c.PostAsync($"/api/runs/{runId}/gates/{gate["payload"]!["gateId"]}", TestApi.Body(new JsonObject { ["decision"] = decision }));
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task AWholeRunGoesThroughTheRealOptimizerAndArchitect()
    {
        using var f = Graph();
        var c = await Ready(f);
        var (_, _, runId) = await TestApi.StartRun(f);

        var gate1 = await WaitFor(f, c, runId, "gate.opened");
        var events = await Events(c, runId);
        var skills = events.Single(e => Type(e) == "skills.selected")["payload"]!["skills"]!.AsArray().Select(s => (string)s!["name"]!);
        Assert.Equal(["api-design-principles", "owasp-audit"], skills);
        var proposed = events.Single(e => Type(e) == "plan.proposed")["payload"]!;
        Assert.Equal("src/server.ts", (string)proposed["files"]![0]!);       // the demo project has it: a change
        Assert.Contains("`src/server.ts` (change)", (string)proposed["markdown"]!);
        Assert.Equal(RunPhase.PlanGate, (await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{runId}"))).Phase);
        Assert.True(events.Count(e => Type(e) == "cost.updated") >= 2);

        // The agents read only through the gate, only with read-only tools, and every call is audited.
        using (var scope = f.Services.CreateScope())
        {
            var audit = await scope.ServiceProvider.GetRequiredService<KrevuDb>().ToolAudit.Where(a => a.RunId == runId).ToListAsync();
            Assert.Contains(audit, a => a.Tool == "fs.read" && a.ArgumentsJson.Contains("package.json") && a.Decision == "allowed");
            Assert.Contains(audit, a => a.Tool == "vault.search_skills" && a.Decision == "allowed");
            Assert.All(audit, a => Assert.Contains(a.Tool, new[] { "fs.list", "fs.read", "vault.search_skills", "vault.read_skill" }));
        }

        await Answer(c, runId, gate1);
        var review = await WaitFor(f, c, runId, "gate.opened", 2);
        Assert.Equal("review", (string)review["payload"]!["kind"]!);
        await Answer(c, runId, review);
        await WaitFor(f, c, runId, "run.finished");
        Assert.Equal(RunPhase.Done, (await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{runId}"))).Phase);
    }

    [Fact]
    public async Task ARunAtGate1IsApprovedAfterTheWorkerStartsAgain()
    {
        using var f = Graph();
        var c = await Ready(f);
        var (_, _, runId) = await TestApi.StartRun(f);
        var gate1 = await WaitFor(f, c, runId, "gate.opened");

        f.Service<WorkerSupervisor>().KillWorkerForTest();
        await Ready(f, 2);
        // The relaunch is sent recover_run for the waiting run; it stays at its gate.
        Assert.Equal(RunPhase.PlanGate, (await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{runId}"))).Phase);
        await Wait.Until(() => f.Logs.Lines.Any(l => l.Contains($"run {runId} recover: waiting at a gate")), "the worker to load the run", f);

        await Answer(c, runId, gate1);
        await WaitFor(f, c, runId, "gate.opened", 2);
        var events = await Events(c, runId);
        Assert.Single(events, e => Type(e) == "plan.proposed");        // nothing ran twice
        Assert.Single(events, e => Type(e) == "skills.selected");
    }

    [Fact]
    public async Task ARunAtGate1IsApprovedAfterTheApiStartsAgain()
    {
        var dataDir = Path.Combine(Path.GetTempPath(), "krevu-graph-restart-" + Guid.NewGuid().ToString("N")[..8]);
        string runId;
        JsonObject gate1;
        using (var first = Graph(dataDir))
        {
            var c1 = await Ready(first);
            (_, _, runId) = await TestApi.StartRun(first);
            gate1 = await WaitFor(first, c1, runId, "gate.opened");
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        }
        using var second = Graph(dataDir);
        try
        {
            var c = await Ready(second);
            Assert.Equal(RunPhase.PlanGate, (await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{runId}"))).Phase);
            await Wait.Until(() => second.Logs.Lines.Any(l => l.Contains($"run {runId} recover: waiting at a gate")), "the worker to load the run", second);

            await Answer(c, runId, gate1);
            var review = await WaitFor(second, c, runId, "gate.opened", 2);
            await Answer(c, runId, review);
            await WaitFor(second, c, runId, "run.finished");
            var events = await Events(c, runId);
            Assert.Single(events, e => Type(e) == "plan.proposed");
            Assert.DoesNotContain(events, e => Type(e) == "run.failed");
        }
        finally
        {
            second.DeleteDataDir();
        }
    }
}
