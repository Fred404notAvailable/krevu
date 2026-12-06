using System.Text.Json.Nodes;
using Krevu.Api.Data;
using Krevu.Api.Services;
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

    /// <param name="speed">KREVU_WORKER_SPEED: seconds the Developer waits between waves (so a stop or a restart can land mid-Developer).</param>
    private KrevuFactory Graph(string? dataDir = null, string speed = "0") => new(new()
    {
        ["Krevu:Worker:Enabled"] = "true",
        ["Krevu:Worker:Python"] = KrevuFactory.Python,
        ["Krevu:Worker:WorkingDir"] = Path.Combine(KrevuFactory.RepoRoot, "worker"),
        ["Krevu:Worker:Env:KREVU_WORKER_SPEED"] = speed,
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

    private static async Task<JsonObject> WaitFor(KrevuFactory f, HttpClient c, string runId, string type, int count = 1, int seconds = 60)
    {
        List<JsonObject> events = [];
        // The run has ended when its last event is run.stopped, or run.failed for any reason but a restart
        // (an interrupted run continues: run.resumed follows).
        static bool Ended(List<JsonObject> ev) => ev.Count > 0 && (Type(ev[^1]) == "run.stopped"
            || (Type(ev[^1]) == "run.failed" && (string?)ev[^1]["payload"]!["reason"] != "interrupted"));
        await Wait.Until(async () => (events = await Events(c, runId)).Count(e => Type(e) == type) >= count || Ended(events),
            $"{type} #{count}", f, async () => string.Join(", ", (await Events(c, runId)).Select(Type)), seconds);
        var hit = events.Where(e => Type(e) == type).Skip(count - 1).FirstOrDefault();
        Assert.True(hit is not null, $"the run ended first: {string.Join(", ", events.Select(Type))} :: {events[^1].ToJsonString()}");
        return hit!;
    }

    private static async Task Answer(HttpClient c, string runId, JsonObject gate, string decision = "approve")
    {
        var body = new JsonObject { ["decision"] = decision };
        // Gate 2 in a folder that is not a repository asks what to do with the commit: these tests skip it.
        if ((string?)gate["payload"]!["kind"] == "review" && decision == "approve") body["commit"] = "skip";
        var res = await c.PostAsync($"/api/runs/{runId}/gates/{gate["payload"]!["gateId"]}", TestApi.Body(body));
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

        // Gate 2 says the demo folder is not a repository.
        Assert.False((bool)opened["git"]!["repository"]!);
        // Approve two of the five files, in a new repository: only those reach the project, and DevOps commits them.
        var keep = await c.PostAsync($"/api/runs/{runId}/gates/{review["payload"]!["gateId"]}",
            TestApi.Body(new JsonObject
            {
                ["decision"] = "approve", ["approvedPaths"] = new JsonArray("src/db.ts", "src/server.ts"), ["commit"] = "create_repository",
                ["gitAuthor"] = new JsonObject { ["name"] = "Krevu Test", ["email"] = "test@example.test" },
            }));
        Assert.True(keep.IsSuccessStatusCode, await keep.Content.ReadAsStringAsync());
        var finished = await WaitFor(f, c, runId, "run.finished");
        Assert.Equal(2, (int)finished["payload"]!["stats"]!["filesChanged"]!);
        Assert.Equal(RunPhase.Done, (await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{runId}"))).Phase);
        Assert.True(File.Exists(Path.Combine(project.Folder, "src", "db.ts")));
        Assert.Contains("usersRoutes", File.ReadAllText(Path.Combine(project.Folder, "src", "server.ts")));
        Assert.False(File.Exists(Path.Combine(project.Folder, "src", "users.ts")));
        Assert.False(File.Exists(Path.Combine(project.Folder, "tests", "users.test.ts")));
        var commit = await WaitFor(f, c, runId, "commit.created");
        Assert.Equal(["src/db.ts", "src/server.ts"], commit["payload"]!["files"]!.AsArray().Select(x => (string)x!).Order());
        Assert.True((bool)commit["payload"]!["initialized"]!);
        var (code, files, _) = await f.Service<GitTools>().RunAsync(project.Folder, ["ls-tree", "-r", "--name-only", (string)commit["payload"]!["branch"]!], default);
        Assert.Equal(0, code);
        // The new repository's first commit holds exactly the approved files.
        Assert.Equal(["src/db.ts", "src/server.ts"], files.Split('\n', StringSplitOptions.RemoveEmptyEntries).Order());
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
            await Wait.Until(async () => (await second.Service<Krevu.Api.Sandbox.SandboxService>().ContainersAsync()).Count == 0, "no container left", second);
        }
        finally
        {
            second.DeleteDataDir();
        }
    }

    /// <summary>Phase 5, test 13: the API restarts while the run waits at Gate 2 (after Security and Review); the answer
    /// then exports and commits once, and no container is left.</summary>
    [DockerFact]
    public async Task ARunAtGate2IsApprovedAfterTheApiStartsAgainAndCommitsOnce()
    {
        var dataDir = Path.Combine(Path.GetTempPath(), "krevu-graph-restart2-" + Guid.NewGuid().ToString("N")[..8]);
        string runId;
        JsonObject review;
        using (var first = Graph(dataDir))
        {
            var c1 = await Ready(first);
            (_, _, runId) = await TestApi.StartRun(first);
            await Answer(c1, runId, await WaitFor(first, c1, runId, "gate.opened"));
            review = await WaitFor(first, c1, runId, "gate.opened", 2);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        }
        using var second = Graph(dataDir);
        try
        {
            var c = await Ready(second);
            Assert.Equal(RunPhase.ReviewGate, (await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{runId}"))).Phase);
            await Wait.Until(() => second.Logs.Lines.Any(l => l.Contains($"run {runId} recover: waiting at a gate")), "the worker to load the run", second);
            var res = await c.PostAsync($"/api/runs/{runId}/gates/{review["payload"]!["gateId"]}", TestApi.Body(new JsonObject
            {
                ["decision"] = "approve", ["commit"] = "create_repository",
                ["gitAuthor"] = new JsonObject { ["name"] = "Krevu Test", ["email"] = "test@example.test" },
            }));
            Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
            await WaitFor(second, c, runId, "run.finished");
            var events = await Events(c, runId);
            Assert.Single(events, e => Type(e) == "commit.created");
            Assert.Single(events, e => Type(e) == "security.findings");
            Assert.Single(events, e => Type(e) == "review.verdict");
            var project = await TestApi.Read<Project>(await c.GetAsync($"/api/projects/{(await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{runId}"))).ProjectId}"));
            var (code, count, _) = await second.Service<GitTools>().RunAsync(project.Folder, ["rev-list", "--count", GitTools.BranchFor(runId)], default);
            Assert.Equal(0, code);
            Assert.Equal("1", count.Trim());
            Assert.Equal(RunPhase.Done, (await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{runId}"))).Phase);
            await Wait.Until(async () => await Containers(second) == 0, "no container left", second);
        }
        finally
        {
            second.DeleteDataDir();
        }
    }

    /// <summary>Phase 5, test 13: Stop at Gate 2 ends the run, exports and commits nothing, and leaves no container.</summary>
    [DockerFact]
    public async Task StopAtGate2EndsTheRunWithNothingExportedOrCommitted()
    {
        using var f = Graph();
        var c = await Ready(f);
        var (_, _, runId) = await TestApi.StartRun(f);
        var project = await TestApi.Read<Project>(await c.GetAsync($"/api/projects/{(await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{runId}"))).ProjectId}"));
        var before = SandboxFixture.Hash(project.Folder);
        await Answer(c, runId, await WaitFor(f, c, runId, "gate.opened"));
        await WaitFor(f, c, runId, "gate.opened", 2);
        Assert.True((await c.PostAsync($"/api/runs/{runId}/stop", null)).IsSuccessStatusCode);
        await WaitFor(f, c, runId, "run.stopped");
        var events = await Events(c, runId);
        Assert.DoesNotContain(events, e => Type(e) == "commit.created");
        Assert.Equal(before, SandboxFixture.Hash(project.Folder));
        Assert.False(Directory.Exists(Path.Combine(project.Folder, ".git")));
        await Wait.Until(async () => await Containers(f) == 0, "no container left", f);
    }

    private static async Task<int> Containers(KrevuFactory f) => (await f.Service<Krevu.Api.Sandbox.SandboxService>().ContainersAsync()).Count;

    [DockerFact]
    public async Task StopInTheMiddleOfTheDeveloperEndsTheRunAndRemovesTheSandbox()
    {
        using var f = Graph(speed: "4");
        var c = await Ready(f);
        var (_, _, runId) = await TestApi.StartRun(f);
        await Answer(c, runId, await WaitFor(f, c, runId, "gate.opened"));
        await WaitFor(f, c, runId, "file.changed");                    // wave 1 is writing; wave 2 has not started
        Assert.Equal(1, await Containers(f));
        Assert.Equal(System.Net.HttpStatusCode.NoContent, (await c.PostAsync($"/api/runs/{runId}/stop", null)).StatusCode);
        await WaitFor(f, c, runId, "run.stopped");
        Assert.Equal(RunPhase.Failed, (await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{runId}"))).Phase);   // a stopped run ends (phase failed, run.stopped last)
        await Wait.Until(async () => await Containers(f) == 0, "no container left", f);
        var events = await Events(c, runId);
        Assert.DoesNotContain(events, e => Type(e) == "tests.started");   // it never got to QA
    }

    [DockerFact]
    public async Task AnApiRestartInTheMiddleOfTheDeveloperRebuildsTheSandboxAndGoesOn()
    {
        var dataDir = Path.Combine(Path.GetTempPath(), "krevu-graph-mid-" + Guid.NewGuid().ToString("N")[..8]);
        string runId;
        using (var first = Graph(dataDir, speed: "6"))
        {
            var c1 = await Ready(first);
            (_, _, runId) = await TestApi.StartRun(first);
            await Answer(c1, runId, await WaitFor(first, c1, runId, "gate.opened"));
            // Wave 1 (db and auth) is done and checkpointed; the Developer waits before wave 2.
            await Wait.Until(async () => (await Events(c1, runId)).Count(e => Type(e) == "file.changed") >= 2
                                         && (await Events(c1, runId)).Count(e => Type(e) == "agent.finished" && (string?)e["payload"]!["subagent"] is not null) >= 2,
                "wave 1 to finish", first);
            Assert.Equal(1, await Containers(first));
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        }
        using var second = Graph(dataDir);
        try
        {
            // The old container is gone (removed at shutdown, and as an orphan on start).
            var c = await Ready(second);
            // A new container, the files written back, the rest of the Developer, QA, Security and Review: alone this takes
            // 45 to 62 s, so under the whole suite's load 60 s was too tight (it failed once on 2026-12-06).
            var review = await WaitFor(second, c, runId, "gate.opened", 2, seconds: 180);
            var events = await Events(c, runId);
            Assert.Contains(events, e => Type(e) == "log.line" && ((string)e["payload"]!["text"]!).StartsWith("Sandbox ready with the run's 2 saved files"));
            // Every file is in the rebuilt sandbox's diff, wave 1's included, and wave 1 did not run again.
            var diff = events.Last(e => Type(e) == "review.opened")["payload"]!["diff"]!.AsArray().Select(d => (string)d!["path"]!);
            Assert.Equal(["src/auth.ts", "src/db.ts", "src/server.ts", "src/users.ts", "tests/users.test.ts"], diff);
            Assert.Single(events, e => Type(e) == "agent.started" && (string?)e["payload"]!["subagent"] == "db");
            Assert.Equal(1, await Containers(second));
            await Answer(c, runId, review, "reject");
            await WaitFor(second, c, runId, "run.failed");
            await Wait.Until(async () => await Containers(second) == 0, "no container left", second);
        }
        finally
        {
            second.DeleteDataDir();
        }
    }
}
