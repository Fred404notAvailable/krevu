using System.Text.Json.Nodes;
using Krevu.Api.Worker;
using Krevu.Contracts;

namespace Krevu.Api.Tests;

/// <summary>
/// Step 8: whole runs through the real API and the Python fake worker process
/// (worker/krevu_worker, KREVU_WORKER_SPEED=0). The events stored by the API must be
/// the mock's events, in the mock's order (contracts/golden, recorded from the web mock).
/// </summary>
public class FakeWorkerTests
{
    private const string Prompt = "Build a REST API with auth";
    private static readonly string[] Stops = ["gate.opened", "heal.exhausted", "run.finished", "run.failed", "run.stopped"];

    private static KrevuFactory WithFakeWorker(Dictionary<string, string?>? extra = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Krevu:Worker:Enabled"] = "true",
            ["Krevu:Worker:Python"] = KrevuFactory.Python,
            ["Krevu:Worker:WorkingDir"] = Path.Combine(KrevuFactory.RepoRoot, "worker"),
            ["Krevu:Worker:Env:KREVU_WORKER_SPEED"] = "0",
            // The Phase 2 scripted engine: these runs must match the mock's golden events exactly.
            ["Krevu:Worker:Env:KREVU_WORKER_ENGINE"] = "fake",
        };
        foreach (var (k, v) in extra ?? []) settings[k] = v;
        return new KrevuFactory(settings, kestrel: true);
    }

    private static Task WaitFor(Func<Task<bool>> condition, string what) => Wait.Until(condition, what);

    private static async Task<HttpClient> Ready(KrevuFactory f)
    {
        var c = f.CreateClient();
        var link = f.Service<WorkerLink>();
        await Wait.Until(() => link.State == WorkerState.Running, "the worker to be ready", f);
        return c;
    }

    /// <summary>The run's event types and summary, for a failure message.</summary>
    private static Func<Task<string>> RunState(HttpClient c, string runId) => async () =>
        string.Join(", ", (await Events(c, runId)).Select(Type)) + Environment.NewLine + await c.GetStringAsync($"/api/runs/{runId}");

    private static async Task<List<JsonObject>> Events(HttpClient c, string runId)
    {
        var list = JsonNode.Parse(await c.GetStringAsync($"/api/runs/{runId}/events"))!["events"]!.AsArray();
        var seqs = list.Select(e => (int)e!["seq"]!).ToList();
        Assert.Equal(Enumerable.Range(1, seqs.Count), seqs);   // no gaps, no repeats
        return list.Select(e => e!["event"]!.AsObject()).ToList();
    }

    private static string Type(JsonObject e) => (string)e["type"]!;

    /// <summary>Answers each gate like golden.test.ts; a hand-back or "stop" stops the run.</summary>
    private static async Task<List<JsonObject>> Play(HttpClient c, string runId, Func<int, string> answer)
    {
        var seen = 0;
        for (var n = 0; n < 10; n++)
        {
            List<JsonObject> events = [];
            await WaitFor(async () =>
            {
                events = await Events(c, runId);
                return events.Count > seen && Stops.Contains(Type(events[^1]));
            }, $"the run to stop at a gate (round {n})");
            seen = events.Count;
            var last = events[^1];
            if (Type(last) is "run.finished" or "run.failed" or "run.stopped") return events;
            var a = Type(last) == "heal.exhausted" ? "stop" : answer(n);
            var res = a == "stop"
                ? await c.PostAsync($"/api/runs/{runId}/stop", null)
                : await c.PostAsync($"/api/runs/{runId}/gates/{last["payload"]!["gateId"]}", TestApi.Body(a == "reject"
                    ? new JsonObject { ["decision"] = "reject", ["comment"] = "Use sessions." }
                    : new JsonObject { ["decision"] = "approve" }));
            Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        }
        throw new InvalidOperationException("The run did not end.");
    }

    /// <summary>web/src/api/mock/golden.ts normalizeRun.</summary>
    private static JsonArray Normalize(IEnumerable<JsonObject> events)
    {
        var ids = new Dictionary<string, string>();
        var counts = new Dictionary<string, int>();
        string Id(string kind, string v)
        {
            if (!ids.TryGetValue(v, out var id))
            {
                counts[kind] = counts.GetValueOrDefault(kind) + 1;
                ids[v] = id = $"<{kind}{counts[kind]}>";
            }
            return id;
        }
        JsonNode? Walk(JsonNode? v, string? key = null) => v switch
        {
            JsonArray a => new JsonArray([.. a.Select(x => Walk(x))]),
            JsonObject o => new JsonObject(o.Select(p => KeyValuePair.Create(p.Key, Walk(p.Value, p.Key)))),
            JsonValue s when s.TryGetValue<string>(out var str) => key switch
            {
                "gateId" => Id("gate", str),
                "requestId" => Id("req", str),
                "chatId" => "<chat>",
                "projectId" => "<project>",
                "sha" => "<sha>",
                "branch" when str.StartsWith("krevu/", StringComparison.Ordinal) => "krevu/<run>",
                _ => str,
            },
            _ when key == "durationMs" => 0,
            _ => v?.DeepClone(),
        };
        return new JsonArray([.. events.Select(e => new JsonObject { ["type"] = Type(e), ["payload"] = Walk(e["payload"]) })]);
    }

    public static TheoryData<string> Scenarios => ["approve", "reject-then-approve", "reject-twice", "stop-at-plan", "heal-exhausted"];

    private static Func<int, string> AnswerFor(string scenario) => scenario switch
    {
        "reject-then-approve" => n => n == 0 ? "reject" : "approve",
        "reject-twice" => _ => "reject",
        "stop-at-plan" => _ => "stop",
        _ => _ => "approve",
    };

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task AWholeRunThroughTheApiAndTheWorkerPlaysTheMocksEvents(string scenario)
    {
        // The mock's "healing exhausted" dev switch is the worker's KREVU_FAKE_QA_FAILS=always.
        using var f = WithFakeWorker(scenario == "heal-exhausted" ? new() { ["Krevu:Worker:Env:KREVU_FAKE_QA_FAILS"] = "always" } : null);
        var c = await Ready(f);
        var (_, _, runId) = await TestApi.StartRun(f, Prompt);
        var events = await Play(c, runId, AnswerFor(scenario));

        var expected = JsonNode.Parse(File.ReadAllText(Path.Combine(KrevuFactory.RepoRoot, "contracts", "golden", scenario + ".json")))!.AsArray();
        var got = Normalize(events);
        for (var i = 0; i < Math.Min(got.Count, expected.Count); i++)
            Assert.True(JsonNode.DeepEquals(expected[i], got[i]), $"event {i} differs:\n expected {expected[i]!.ToJsonString()}\n got      {got[i]!.ToJsonString()}");
        Assert.Equal(expected.Count, got.Count);

        // The run summary follows the events.
        var run = await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{runId}"));
        Assert.Equal(scenario == "approve" || scenario == "reject-then-approve" ? RunPhase.Done : RunPhase.Failed, run.Phase);
    }

    [Fact]
    public async Task HealingStopsAtTheCapAndHandsTheRunBack()
    {
        using var f = WithFakeWorker();
        var c = await Ready(f);
        var (_, _, runId) = await TestApi.StartRun(f, Prompt + " [qa-fails=always]");
        await c.PostAsync($"/api/runs/{runId}/gates/{await GateId(c, runId)}", TestApi.Body(new JsonObject { ["decision"] = "approve" }));

        List<JsonObject> events = [];
        await WaitFor(async () => (events = await Events(c, runId)).Any(e => Type(e) == "heal.exhausted"), "heal.exhausted");
        var attempts = events.Where(e => Type(e) == "heal.attempt").ToList();
        var max = (int)attempts[0]["payload"]!["max"]!;
        Assert.Equal(max, attempts.Count);
        Assert.Equal(max, (int)events.Single(e => Type(e) == "heal.exhausted")["payload"]!["attempts"]!);
        var run = await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{runId}"));
        Assert.Equal(RunPhase.Handback, run.Phase);
        // It waits for the person: nothing more until they stop it.
        await Task.Delay(300);
        Assert.Equal(events.Count, (await Events(c, runId)).Count);

        await c.PostAsync($"/api/runs/{runId}/stop", null);
        await WaitFor(async () => Type((await Events(c, runId))[^1]) == "run.stopped", "the stop");
    }

    [Fact]
    public async Task TheCostCapStopsTheRun()
    {
        using var f = WithFakeWorker();
        var c = await Ready(f);
        var patch = await c.PatchAsync("/api/settings", TestApi.Body(new JsonObject { ["costCap"] = 0.05 }));
        Assert.True(patch.IsSuccessStatusCode, await patch.Content.ReadAsStringAsync());
        var (_, _, runId) = await TestApi.StartRun(f);

        // Wait for what the test checks: the stop event and the run summary that follows it.
        List<JsonObject> events = [];
        RunSummary? run = null;
        await Wait.Until(async () =>
        {
            events = await Events(c, runId);
            if (events.Count == 0 || Type(events[^1]) != "run.stopped") return false;
            run = await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{runId}"));
            return run.Phase == RunPhase.Failed;
        }, "the run to stop at the cost cap", f, RunState(c, runId));
        Assert.Equal(["budget.reached", "run.stopped"], events.TakeLast(2).Select(Type));
        Assert.Equal("cost_cap", (string)events[^1]["payload"]!["reason"]!);
        Assert.Equal("Stopped at your cost cap of $0.05.", (string)events[^1]["payload"]!["detail"]!);
        Assert.DoesNotContain(events, e => Type(e) == "run.failed");
        Assert.DoesNotContain(events, e => Type(e) == "gate.opened");
        // As in the mock, the step that crosses the cap is counted, then nothing more.
        Assert.True(run!.Cost is >= 0.05 and <= 0.10, $"cost {run.Cost}{Environment.NewLine}{Wait.WorkerOutput(f)}");
    }

    private static async Task<string> GateId(HttpClient c, string runId)
    {
        JsonObject? gate = null;
        await WaitFor(async () => (gate = (await Events(c, runId)).LastOrDefault(e => Type(e) == "gate.opened")) is not null, "the plan gate");
        return (string)gate!["payload"]!["gateId"]!;
    }
}
