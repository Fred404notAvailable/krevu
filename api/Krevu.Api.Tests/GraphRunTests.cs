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
/// starts again. Phase 4: the Developer writes in the Docker sandbox, so these need Docker.
/// </summary>
[Trait("Category", "Docker")]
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

    [DockerFact]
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

        var project = await TestApi.Read<Project>(await c.GetAsync($"/api/projects/{(await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{runId}"))).ProjectId}"));
        var before = SandboxFixture.Hash(project.Folder);
        await Answer(c, runId, gate1);
        var review = await WaitFor(f, c, runId, "gate.opened", 2);
        Assert.Equal("review", (string)review["payload"]!["kind"]!);

        // The Developer's four sub-agents wrote the plan's files in the sandbox, each through the gate.
        events = await Events(c, runId);
        var changed = events.Where(e => Type(e) == "file.changed").Select(e => (string)e["payload"]!["path"]!).ToHashSet();
        Assert.True(new HashSet<string> { "src/db.ts", "src/auth.ts", "src/users.ts", "src/server.ts", "tests/users.test.ts" }.IsSubsetOf(changed),
            string.Join(" | ", events.Where(e => (string?)e["payload"]?["agent"] == "developer").Select(e => Type(e) + ": " + (e["payload"]!["message"] ?? e["payload"]!["text"] ?? e["payload"]!["path"] ?? e["payload"]!["step"]))));
        var subagents = events.Where(e => Type(e) == "agent.started" && (string?)e["payload"]!["subagent"] is not null).Select(e => (string)e["payload"]!["subagent"]!).ToHashSet();
        Assert.Equal(new HashSet<string> { "db", "api_backend", "test_engineer" }, subagents);
        // QA ran the real tests in Docker: users.delete failed once, one heal attempt fixed it, then 5 of 5 passed.
        var failed = events.Single(e => Type(e) == "tests.failed")["payload"]!;
        Assert.Equal("users.delete", (string)failed["failed"]!["name"]!);
        Assert.Contains("expected 404", (string)failed["failed"]!["message"]!);
        var heal = events.Single(e => Type(e) == "heal.attempt")["payload"]!;
        Assert.Equal((1, "src/users.ts"), ((int)heal["attempt"]!, (string)heal["path"]!));
        Assert.Contains("+    if (!findUser(id)) {", (string)heal["diff"]!);
        var passed = events.Single(e => Type(e) == "tests.passed")["payload"]!["results"]!.AsArray();
        Assert.Equal(5, passed.Count);
        Assert.All(passed, r => Assert.Equal("pass", (string)r!["status"]!));
        var diff = await f.Service<Krevu.Api.Sandbox.SandboxService>().DiffAsync(runId);
        Assert.Equal(["src/auth.ts", "src/db.ts", "src/server.ts", "src/users.ts", "tests/users.test.ts"], diff.Select(d => d.Path));
        Assert.Equal(before, SandboxFixture.Hash(project.Folder));     // nothing reached the project folder

        // Gate 2 shows the real diff from the sandbox, the tests and the heal attempt.
        var opened = events.Single(e => Type(e) == "review.opened")["payload"]!;
        Assert.Equal(["src/auth.ts", "src/db.ts", "src/server.ts", "src/users.ts", "tests/users.test.ts"], opened["diff"]!.AsArray().Select(d => (string)d!["path"]!));
        var server = opened["diff"]!.AsArray().Single(d => (string)d!["path"]! == "src/server.ts")!;
        Assert.Equal(("changed", 2, 0), ((string)server["status"]!, (int)server["added"]!, (int)server["removed"]!));
        Assert.Contains("+import { usersRoutes } from './users.ts';", (string)server["diff"]!);
        Assert.Equal(1, (int)opened["healAttempts"]!);
        Assert.True((bool)opened["tests"]!["passed"]!);
        using (var scope = f.Services.CreateScope())
        {
            var writes = await scope.ServiceProvider.GetRequiredService<KrevuDb>().ToolAudit.Where(a => a.RunId == runId && a.Tool == "fs.write").ToListAsync();
            Assert.All(writes, a => Assert.Equal("allowed", a.Decision));
            Assert.Contains(writes, a => a.Subagent == "db" && a.ArgumentsJson.Contains("src/db.ts"));
        }

        // Approve two of the five files: only those reach the project.
        var keep = await c.PostAsync($"/api/runs/{runId}/gates/{review["payload"]!["gateId"]}",
            TestApi.Body(new JsonObject { ["decision"] = "approve", ["approvedPaths"] = new JsonArray("src/db.ts", "src/server.ts") }));
        Assert.True(keep.IsSuccessStatusCode, await keep.Content.ReadAsStringAsync());
        var finished = await WaitFor(f, c, runId, "run.finished");
        Assert.Equal(2, (int)finished["payload"]!["stats"]!["filesChanged"]!);
        Assert.Equal(RunPhase.Done, (await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{runId}"))).Phase);
        Assert.True(File.Exists(Path.Combine(project.Folder, "src", "db.ts")));
        Assert.Contains("usersRoutes", File.ReadAllText(Path.Combine(project.Folder, "src", "server.ts")));
        Assert.False(File.Exists(Path.Combine(project.Folder, "src", "users.ts")));
        Assert.False(File.Exists(Path.Combine(project.Folder, "tests", "users.test.ts")));
        await Wait.Until(async () => (await f.Service<Krevu.Api.Sandbox.SandboxService>().ContainersAsync()).Count == 0, "the sandbox to be removed", f);
    }

    [DockerFact]
    public async Task RejectAtGate2LeavesTheProjectExactlyAsItWas()
    {
        using var f = Graph();
        var c = await Ready(f);
        var (_, _, runId) = await TestApi.StartRun(f);
        var project = await TestApi.Read<Project>(await c.GetAsync($"/api/projects/{(await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{runId}"))).ProjectId}"));
        var before = SandboxFixture.Hash(project.Folder);
        await Answer(c, runId, await WaitFor(f, c, runId, "gate.opened"));
        var review = await WaitFor(f, c, runId, "gate.opened", 2);

        // One round of requested changes first: the Developer and QA run again, and the gate opens again.
        var res = await c.PostAsync($"/api/runs/{runId}/gates/{review["payload"]!["gateId"]}", TestApi.Body(new JsonObject { ["decision"] = "edit", ["comment"] = "Say 'No such user' in the 404." }));
        Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        var again = await WaitFor(f, c, runId, "gate.opened", 3);
        var events = await Events(c, runId);
        Assert.Contains(events, e => Type(e) == "gate.resolved" && (string)e["payload"]!["decision"]! == "changes_requested");
        Assert.Equal(2, (int)events.Last(e => Type(e) == "review.opened")["payload"]!["round"]!);

        await Answer(c, runId, again, "reject");
        await WaitFor(f, c, runId, "run.failed");
        Assert.Equal(before, SandboxFixture.Hash(project.Folder));
        await Wait.Until(async () => (await f.Service<Krevu.Api.Sandbox.SandboxService>().ContainersAsync()).Count == 0, "the sandbox to be removed", f);
    }

    [DockerFact]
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

    [DockerFact]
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
