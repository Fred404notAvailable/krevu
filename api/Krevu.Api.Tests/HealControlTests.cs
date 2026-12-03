using System.Net;
using System.Text.Json.Nodes;
using Krevu.Contracts;

namespace Krevu.Api.Tests;

/// <summary>Step 4: Stop healing and Retry with a hint go to the worker, only when they make sense.</summary>
public class HealControlTests
{
    private static string CommandType(WorkerCommand c) => (string)JsonNode.Parse(KrevuJson.Write(c))!["type"]!;

    private static async Task Post(HttpClient worker, JsonObject e) =>
        Assert.True((await worker.PostAsync("/internal/events", TestApi.Body(e))).IsSuccessStatusCode);

    [Fact]
    public async Task StopHealingWhileHealingAndRetryWithAHintAfterTheHandBack()
    {
        using var f = new KrevuFactory(record: true);
        var token = f.ActAsWorker();
        var (_, _, runId) = await TestApi.StartRun(f);
        var c = f.CreateClient();
        var worker = TestApi.Worker(f, token);

        // Not healing yet: neither is accepted.
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsync($"/api/runs/{runId}/heal/stop", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsync($"/api/runs/{runId}/heal/retry", TestApi.Body(new JsonObject { ["hint"] = "x" }))).StatusCode);

        await Post(worker, TestApi.Event("tests.failed", runId));
        Assert.Equal(RunPhase.Healing, (await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{runId}"))).Phase);
        Assert.Equal(HttpStatusCode.Accepted, (await c.PostAsync($"/api/runs/{runId}/heal/stop", null)).StatusCode);
        Assert.Equal("stop_healing", CommandType(f.Worker.Commands.Last()));

        await Post(worker, TestApi.Event("heal.stopped", runId));
        Assert.Equal(RunPhase.Handback, (await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{runId}"))).Phase);
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsync($"/api/runs/{runId}/heal/stop", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsync($"/api/runs/{runId}/heal/retry", TestApi.Body(new JsonObject { ["hint"] = "" }))).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await c.PostAsync($"/api/runs/{runId}/heal/retry", TestApi.Body(new JsonObject { ["hint"] = "  Check the 404 first.  " }))).StatusCode);
        var retry = JsonNode.Parse(KrevuJson.Write(f.Worker.Commands.Last()))!;
        Assert.Equal(("retry_with_hint", "Check the 404 first."), ((string)retry["type"]!, (string)retry["hint"]!));

        // The Developer's fix after the hand-back moves the run back to healing.
        await Post(worker, TestApi.Event("agent.started", runId, p => { p["agent"] = "developer"; p["step"] = "Fixing"; p["subagent"] = "api_backend"; }));
        Assert.Equal(RunPhase.Healing, (await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{runId}"))).Phase);
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsync("/api/runs/run_nope/heal/stop", null)).StatusCode);
    }
}
