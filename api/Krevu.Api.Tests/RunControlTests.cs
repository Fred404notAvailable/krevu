using System.Net;
using System.Text.Json.Nodes;
using Krevu.Api.Services;
using Krevu.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Krevu.Api.Tests;

/// <summary>Step 3: pause, continue, raise the cap, recover, and what a restart does to runs.</summary>
public class RunControlTests
{
    private static string CommandType(WorkerCommand c) => (string)JsonNode.Parse(KrevuJson.Write(c))!["type"]!;

    private static async Task Post(HttpClient worker, JsonObject e) =>
        Assert.True((await worker.PostAsync("/internal/events", TestApi.Body(e))).IsSuccessStatusCode);

    [Fact]
    public async Task PauseContinueAndRaiseCapAreSentToTheWorker()
    {
        using var f = new KrevuFactory(record: true);
        var token = f.ActAsWorker();
        var (_, _, runId) = await TestApi.StartRun(f);
        var c = f.CreateClient();

        Assert.Equal(HttpStatusCode.Accepted, (await c.PostAsync($"/api/runs/{runId}/pause", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await c.PostAsync($"/api/runs/{runId}/continue", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await c.PostAsync($"/api/runs/{runId}/cap", TestApi.Body(new JsonObject { ["by"] = 1.5 }))).StatusCode);
        var sent = f.Worker.Commands.Select(CommandType).ToList();
        Assert.Equal(["start_run", "pause_run", "continue_run", "raise_cap"], sent);
        var raise = JsonNode.Parse(KrevuJson.Write(f.Worker.Commands.Last()))!;
        Assert.Equal(3.5, (double)raise["costCap"]!);       // the default cap of $2 plus $1.50

        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsync($"/api/runs/{runId}/cap", TestApi.Body(new JsonObject { ["by"] = 0 }))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsync("/api/runs/run_nope/pause", null)).StatusCode);

        // The worker's run.paused and run.resumed move the summary.
        var worker = TestApi.Worker(f, token);
        await Post(worker, TestApi.Event("run.paused", runId));
        Assert.True((await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{runId}"))).Paused);
        await Post(worker, TestApi.Event("run.resumed", runId));
        Assert.False((await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{runId}"))).Paused);
    }

    [Fact]
    public async Task ARunStoppedAtItsCapContinuesWhenTheCapIsRaised()
    {
        using var f = new KrevuFactory(record: true);
        var token = f.ActAsWorker();
        var (_, _, runId) = await TestApi.StartRun(f);
        var c = f.CreateClient();
        var worker = TestApi.Worker(f, token);
        await Post(worker, TestApi.Event("agent.started", runId));
        await Post(worker, TestApi.Event("run.stopped", runId, p => { p["reason"] = "cost_cap"; p["detail"] = "Stopped at your cost cap of $2.00."; }));
        Assert.Equal(RunPhase.Failed, (await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{runId}"))).Phase);

        Assert.Equal(HttpStatusCode.Accepted, (await c.PostAsync($"/api/runs/{runId}/cap", TestApi.Body(new JsonObject { ["by"] = 1 }))).StatusCode);
        await Post(worker, TestApi.Event("run.resumed", runId));
        var run = await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{runId}"));
        Assert.Equal(RunPhase.Planning, run.Phase);
        Assert.Null(run.FinishedAt);

        // A run the person stopped cannot be brought back by raising the cap.
        await Post(worker, TestApi.Event("run.stopped", runId, p => { p["reason"] = "user"; p["detail"] = "You stopped the run."; }));
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsync($"/api/runs/{runId}/cap", TestApi.Body(new JsonObject { ["by"] = 1 }))).StatusCode);
    }

    [Fact]
    public async Task ARestartInterruptsRunsMidStepButNotRunsWaitingAtAGateAndRecoversBoth()
    {
        var dataDir = Path.Combine(Path.GetTempPath(), "krevu-recover-" + Guid.NewGuid().ToString("N")[..8]);
        string moving, waiting;
        using (var first = new KrevuFactory(dataDir: dataDir, record: true))
        {
            var token = first.ActAsWorker();
            var worker = TestApi.Worker(first, token);
            (_, _, moving) = await TestApi.StartRun(first);
            await Post(worker, TestApi.Event("agent.started", moving));
            (_, _, waiting) = await TestApi.StartRun(first);
            await Post(worker, TestApi.Event("gate.opened", waiting));
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        }
        using var second = new KrevuFactory(dataDir: dataDir, record: true);
        try
        {
            var token = second.ActAsWorker();
            var c = second.CreateClient();
            Assert.Equal(RunPhase.Interrupted, (await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{moving}"))).Phase);
            Assert.Equal(RunPhase.PlanGate, (await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{waiting}"))).Phase);

            // The worker is ready: both runs are sent to it to recover from their checkpoints.
            using (var scope = second.Services.CreateScope())
                Assert.Equal(2, await scope.ServiceProvider.GetRequiredService<RunService>().RecoverAfterRestartAsync());
            var recovered = second.Worker.Commands.Where(cmd => CommandType(cmd) == "recover_run")
                .Select(cmd => (string)JsonNode.Parse(KrevuJson.Write(cmd))!["runId"]!).ToHashSet();
            Assert.Equal(new[] { moving, waiting }.Order(), recovered.Order());
            // Only once: the interrupted run is no longer pending; the waiting one is sent again on each launch.
            using (var scope = second.Services.CreateScope())
                Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<RunService>().RecoverAfterRestartAsync());

            // The worker resumes the interrupted run: it is back in its phase.
            await Post(TestApi.Worker(second, token), TestApi.Event("run.resumed", moving, p => p["note"] = "Resumed after a restart, from the last completed step."));
            var run = await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{moving}"));
            Assert.Equal(RunPhase.Planning, run.Phase);
            Assert.Null(run.FinishedAt);
        }
        finally
        {
            second.DeleteDataDir();
        }
    }

    [Fact]
    public async Task OnlyAnInterruptedRunCanBeRecoveredByHand()
    {
        using var f = new KrevuFactory(record: true);
        var token = f.ActAsWorker();
        var (_, _, runId) = await TestApi.StartRun(f);
        var c = f.CreateClient();
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsync($"/api/runs/{runId}/recover", null)).StatusCode);
        await Post(TestApi.Worker(f, token), TestApi.Event("run.failed", runId, p => { p["reason"] = "interrupted"; p["message"] = "x"; }));
        Assert.Equal(HttpStatusCode.Accepted, (await c.PostAsync($"/api/runs/{runId}/recover", null)).StatusCode);
        Assert.Equal("recover_run", CommandType(f.Worker.Commands.Last()));
        f.Worker.Reachable = false;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await c.PostAsync($"/api/runs/{runId}/recover", null)).StatusCode);
    }
}
