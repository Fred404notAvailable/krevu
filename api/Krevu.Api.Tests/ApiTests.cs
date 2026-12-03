using System.Net;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using Krevu.Api.Data;
using Krevu.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Krevu.Api.Tests;

/// <summary>Helpers shared by the endpoint tests.</summary>
public static class TestApi
{
    public const string WebOrigin = "http://localhost:5173";

    public static StringContent Body(string json) => new(json, Encoding.UTF8, "application/json");
    public static StringContent Body(JsonNode json) => Body(json.ToJsonString());

    public static async Task<T> Read<T>(HttpResponseMessage res) where T : class
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {text}");
        return KrevuJson.Read<T>(text);
    }

    public static string FixturesDir => Path.Combine(KrevuFactory.RepoRoot, "contracts", "fixtures", "valid");

    /// <summary>A valid event fixture, moved to <paramref name="runId"/>, with payload fields changed.</summary>
    public static JsonObject Event(string fixture, string runId, Action<JsonObject>? payload = null)
    {
        var e = JsonNode.Parse(File.ReadAllText(Path.Combine(FixturesDir, "run-event", fixture + ".json")))!.AsObject();
        e["runId"] = runId;
        payload?.Invoke(e["payload"]!.AsObject());
        return e;
    }

    public static HttpClient Worker(KrevuFactory f, string token)
    {
        var c = f.CreateClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return c;
    }

    /// <summary>A project on a real temp folder, a chat in it, and a started run.</summary>
    public static async Task<(string ProjectId, string ChatId, string RunId)> StartRun(KrevuFactory f, string prompt = "Build a REST API with auth")
    {
        var c = f.CreateClient();
        var project = await Read<Project>(await c.PostAsync("/api/projects/demo", null));
        var chat = await Read<Chat>(await c.PostAsync("/api/chats", Body(new JsonObject { ["projectId"] = project.Id, ["prompt"] = prompt })));
        var start = await Read<StartRunResult>(await c.PostAsync("/api/runs", Body(new JsonObject { ["chatId"] = chat.Id, ["prompt"] = prompt })));
        Assert.True(start.Ok);
        return (project.Id, chat.Id, start.RunId!);
    }
}

/// <summary>Step 3: the REST endpoints, the internal endpoints, the tool policy and the stream.</summary>
public class ApiTests
{
    [Fact]
    public async Task ProjectsOpenListAndShowFiles()
    {
        using var f = new KrevuFactory(record: true);
        var c = f.CreateClient();
        var folder = Path.Combine(f.DataDir, "work", "Shop-Api");
        Directory.CreateDirectory(Path.Combine(folder, "src"));
        await File.WriteAllTextAsync(Path.Combine(folder, "src", "a.ts"), "export const a = 1;\n");

        var p = await TestApi.Read<Project>(await c.PostAsync("/api/projects", TestApi.Body(new JsonObject { ["folder"] = folder + "\\" })));
        Assert.Equal("Shop-Api", p.Name);
        Assert.True(p.FolderExists);
        // The same folder in another case is the same project.
        var again = await TestApi.Read<Project>(await c.PostAsync("/api/projects", TestApi.Body(new JsonObject { ["folder"] = folder.ToUpperInvariant() })));
        Assert.Equal(p.Id, again.Id);

        var files = await TestApi.Read<ProjectFileList>(await c.GetAsync($"/api/projects/{p.Id}/files"));
        Assert.Equal("src/a.ts", Assert.Single(files.Files).Path);

        var demo = await TestApi.Read<Project>(await c.PostAsync("/api/projects/demo", null));
        Assert.Equal("krevu-demo", demo.Name);
        var demoFiles = await TestApi.Read<ProjectFileList>(await c.GetAsync($"/api/projects/{demo.Id}/files"));
        // contracts/demo-project.json: a Node 24 service with no dependencies (Phase 4).
        Assert.Equal(["README.md", "package.json", "scripts/check.mjs", "src/server.ts"], demoFiles.Files.Select(x => x.Path).Order(StringComparer.Ordinal));

        var list = await TestApi.Read<ProjectList>(await c.GetAsync("/api/projects"));
        Assert.Equal(2, list.Projects.Count);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync("/api/projects/prj_nope")).StatusCode);
    }

    [Theory]
    [InlineData("/api/projects", "{}")]
    [InlineData("/api/projects", "not json")]
    [InlineData("/api/chats", """{"projectId":"p","prompt":""}""")]
    [InlineData("/api/chats", """{"projectId":"p","prompt":"x","admin":true}""")]
    [InlineData("/api/runs", """{"chatId":"c"}""")]
    [InlineData("/api/runs/run_x/gates/gate_x", """{"decision":"approved"}""")]
    public async Task InvalidBodiesGet400(string path, string body)
    {
        using var f = new KrevuFactory(record: true);
        var res = await f.CreateClient().PostAsync(path, TestApi.Body(body));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var error = KrevuJson.Read<ApiError>(await res.Content.ReadAsStringAsync());
        Assert.Equal(ApiErrorError.InvalidBody, error.Error);
        Assert.NotEmpty(error.Details!);
    }

    [Fact]
    public async Task SettingsGetAndPatch()
    {
        using var f = new KrevuFactory(record: true);
        var c = f.CreateClient();
        var s = await TestApi.Read<Settings>(await c.GetAsync("/api/settings"));
        Assert.False(s.SetupComplete);
        Assert.Null(s.ProjectId);
        Assert.Equal(2, s.CostCap);

        var patched = await TestApi.Read<Settings>(await c.PatchAsync("/api/settings",
            TestApi.Body("""{"setupComplete":true,"projectId":"prj_1","models":{"qa":"claude-sonnet-5-5"}}""")));
        Assert.True(patched.SetupComplete);
        Assert.Equal("prj_1", patched.ProjectId);
        Assert.Equal("claude-sonnet-5-5", patched.Models.Qa);
        Assert.Equal("claude-opus-5-5", patched.Models.Architect);

        // Absent leaves a value alone; null clears it.
        var same = await TestApi.Read<Settings>(await c.PatchAsync("/api/settings", TestApi.Body("""{"costCap":5}""")));
        Assert.Equal("prj_1", same.ProjectId);
        Assert.Equal(5, same.CostCap);
        var cleared = await TestApi.Read<Settings>(await c.PatchAsync("/api/settings", TestApi.Body("""{"projectId":null}""")));
        Assert.Null(cleared.ProjectId);
        Assert.True(cleared.SetupComplete);
    }

    [Fact]
    public async Task ChatsCreateListAndAppend()
    {
        using var f = new KrevuFactory(record: true);
        var c = f.CreateClient();
        var project = await TestApi.Read<Project>(await c.PostAsync("/api/projects/demo", null));
        var chat = await TestApi.Read<Chat>(await c.PostAsync("/api/chats", TestApi.Body(new JsonObject { ["projectId"] = project.Id, ["prompt"] = "  build a REST API with auth.  " })));
        Assert.Equal("Build a REST API with auth", chat.Title);
        Assert.Equal("build a REST API with auth.", Assert.Single(chat.Messages).Text);

        var after = await TestApi.Read<Chat>(await c.PostAsync($"/api/chats/{chat.Id}/messages", TestApi.Body("""{"role":"user","text":"Keep it small."}""")));
        Assert.Equal(2, after.Messages.Count);

        var list = await TestApi.Read<ChatList>(await c.GetAsync("/api/chats"));
        var row = Assert.Single(list.Chats);
        Assert.Equal(ChatStatus.Idle, row.Status);
        Assert.Equal("Keep it small.", row.LastMessage);
        Assert.Equal("krevu-demo", row.ProjectName);

        Assert.Equal(HttpStatusCode.NotFound,
            (await c.PostAsync("/api/chats", TestApi.Body("""{"projectId":"prj_none","prompt":"x"}"""))).StatusCode);
    }

    [Fact]
    public async Task ARunStartsWithSeqOneAndTheWorkerGetsStartRun()
    {
        using var f = new KrevuFactory(record: true);
        var (projectId, chatId, runId) = await TestApi.StartRun(f);
        var start = Assert.IsType<StartRun>(Assert.Single(f.Worker.Commands));
        Assert.Equal(runId, start.RunId);
        Assert.Equal(projectId, start.Project.ProjectId);
        Assert.Equal(2, start.Settings.CostCap);

        var c = f.CreateClient();
        var events = await TestApi.Read<EventList>(await c.GetAsync($"/api/runs/{runId}/events"));
        var first = Assert.Single(events.Events);
        Assert.Equal(1, first.Seq);
        var started = Assert.IsType<RunStartedEvent>(first.Event);
        Assert.Equal(chatId, started.Payload.ChatId);

        var run = await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{runId}"));
        Assert.Equal(RunPhase.Planning, run.Phase);
        var chat = await TestApi.Read<Chat>(await c.GetAsync($"/api/chats/{chatId}"));
        Assert.Equal([runId], chat.RunIds);
    }

    [Fact]
    public async Task RunStartIsBlockedWhenTheFolderIsMissingOrTheWorkerIsDown()
    {
        using var f = new KrevuFactory();   // no worker at all
        var c = f.CreateClient();
        var project = await TestApi.Read<Project>(await c.PostAsync("/api/projects/demo", null));
        var chat = await TestApi.Read<Chat>(await c.PostAsync("/api/chats", TestApi.Body(new JsonObject { ["projectId"] = project.Id, ["prompt"] = "p" })));
        var offline = await TestApi.Read<StartRunResult>(await c.PostAsync("/api/runs", TestApi.Body(new JsonObject { ["chatId"] = chat.Id, ["prompt"] = "p" })));
        Assert.False(offline.Ok);
        Assert.Equal(StartBlock.Offline, offline.Reason);

        var gone = await TestApi.Read<Project>(await c.PostAsync("/api/projects", TestApi.Body(new JsonObject { ["folder"] = Path.Combine(f.DataDir, "not-there") })));
        var chat2 = await TestApi.Read<Chat>(await c.PostAsync("/api/chats", TestApi.Body(new JsonObject { ["projectId"] = gone.Id, ["prompt"] = "p" })));
        var missing = await TestApi.Read<StartRunResult>(await c.PostAsync("/api/runs", TestApi.Body(new JsonObject { ["chatId"] = chat2.Id, ["prompt"] = "p" })));
        Assert.Equal(StartBlock.FolderMissing, missing.Reason);
    }

    [Fact]
    public async Task WorkerEventsGetIncreasingSeqAndMoveTheRun()
    {
        using var f = new KrevuFactory(record: true);
        var token = f.ActAsWorker();
        var (_, chatId, runId) = await TestApi.StartRun(f);
        var w = TestApi.Worker(f, token);

        var seqs = new List<int>();
        foreach (var (fixture, edit) in new (string, Action<JsonObject>?)[]
        {
            ("agent.started", p => p["agent"] = "architect"),
            ("plan.proposed", null),
            ("gate.opened", p => p["gateId"] = "gate_plan"),
        })
        {
            var ack = await TestApi.Read<EventAck>(await w.PostAsync("/internal/events", TestApi.Body(TestApi.Event(fixture, runId, edit))));
            seqs.Add(ack.Seq);
        }
        Assert.Equal([2, 3, 4], seqs);

        var c = f.CreateClient();
        var run = await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{runId}"));
        Assert.Equal(RunPhase.PlanGate, run.Phase);
        var events = await TestApi.Read<EventList>(await c.GetAsync($"/api/runs/{runId}/events?afterSeq=2"));
        Assert.Equal([3, 4], events.Events.Select(e => e.Seq));

        // The chat says what the mock says.
        var chat = await TestApi.Read<Chat>(await c.GetAsync($"/api/chats/{chatId}"));
        Assert.Contains(chat.Messages, m => m.Role == ChatRole.Crew && m.Text == "Plan ready for your review.");
        var list = await TestApi.Read<ChatList>(await c.GetAsync("/api/chats"));
        Assert.Equal(ChatStatus.NeedsYou, Assert.Single(list.Chats).Status);
    }

    [Fact]
    public async Task ConcurrentEventsGetDistinctGaplessSeq()
    {
        using var f = new KrevuFactory(record: true);
        var token = f.ActAsWorker();
        var (_, _, runId) = await TestApi.StartRun(f);
        var w = TestApi.Worker(f, token);
        var acks = await Task.WhenAll(Enumerable.Range(0, 30).Select(async _ =>
            (await TestApi.Read<EventAck>(await w.PostAsync("/internal/events", TestApi.Body(TestApi.Event("log.line", runId))))).Seq));
        Assert.Equal(Enumerable.Range(2, 30), acks.Order());
    }

    [Fact]
    public async Task InternalEventsAreValidated()
    {
        using var f = new KrevuFactory(record: true);
        var token = f.ActAsWorker();
        var (_, _, runId) = await TestApi.StartRun(f);
        var w = TestApi.Worker(f, token);
        var unknown = TestApi.Event("log.line", runId);
        unknown["type"] = "log.nope";
        Assert.Equal(HttpStatusCode.BadRequest, (await w.PostAsync("/internal/events", TestApi.Body(unknown))).StatusCode);
        var extra = TestApi.Event("log.line", runId);
        extra["seq"] = 99;   // the worker never sets seq
        Assert.Equal(HttpStatusCode.BadRequest, (await w.PostAsync("/internal/events", TestApi.Body(extra))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await w.PostAsync("/internal/events", TestApi.Body(TestApi.Event("log.line", "run_none")))).StatusCode);
    }

    [Fact]
    public async Task GatesAreResolvedOnceAndTheWorkerIsTold()
    {
        using var f = new KrevuFactory(record: true);
        var token = f.ActAsWorker();
        var (_, _, runId) = await TestApi.StartRun(f);
        var w = TestApi.Worker(f, token);
        await w.PostAsync("/internal/events", TestApi.Body(TestApi.Event("gate.opened", runId, p => p["gateId"] = "gate_a")));
        var c = f.CreateClient();

        var res = await c.PostAsync($"/api/runs/{runId}/gates/gate_a", TestApi.Body("""{"decision":"reject","comment":"Use sessions."}"""));
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        var resume = Assert.IsType<ResumeRun>(f.Worker.Commands.Last());
        Assert.Equal(("gate_a", GateDecision.Reject, "Use sessions."), (resume.GateId, resume.Decision, resume.Comment));

        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsync($"/api/runs/{runId}/gates/gate_a", TestApi.Body("""{"decision":"approve"}"""))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsync($"/api/runs/{runId}/gates/gate_none", TestApi.Body("""{"decision":"approve"}"""))).StatusCode);
    }

    [Fact]
    public async Task StopSendsStopRunAndEndsTheRunIfTheWorkerIsGone()
    {
        using var f = new KrevuFactory(record: true);
        var (_, _, runId) = await TestApi.StartRun(f);
        var c = f.CreateClient();
        Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsync($"/api/runs/{runId}/stop", null)).StatusCode);
        Assert.IsType<StopRun>(f.Worker.Commands.Last());

        f.Worker.Reachable = false;
        Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsync($"/api/runs/{runId}/stop", null)).StatusCode);
        var run = await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{runId}"));
        Assert.Equal(RunPhase.Failed, run.Phase);
        var events = await TestApi.Read<EventList>(await c.GetAsync($"/api/runs/{runId}/events"));
        Assert.Equal(["run.started", "run.stopped"], events.Events.Select(e => TypeOf(e.Event)));
        Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsync($"/api/runs/{runId}/stop", null)).StatusCode);
    }

    [Fact]
    public async Task ToolPolicyAllowsReadsInsideAndDeniesOutsideAndEveryWrite()
    {
        using var f = new KrevuFactory(record: true);
        var token = f.ActAsWorker();
        var (_, _, runId) = await TestApi.StartRun(f);
        var w = TestApi.Worker(f, token);
        JsonObject Req(string id, string tool, string path) => new()
        {
            ["contractVersion"] = 1, ["type"] = "tool_request", ["requestId"] = id, ["runId"] = runId, ["agent"] = "architect",
            ["tool"] = tool, ["arguments"] = new JsonObject { ["path"] = path },
        };
        async Task<ToolResponse> Ask(JsonObject r) => await TestApi.Read<ToolResponse>(await w.PostAsync("/internal/tool", TestApi.Body(r)));

        Assert.IsType<ToolResult>(await Ask(Req("r1", "read_file", "src/server.ts")));
        var denied = Assert.IsType<ToolError>(await Ask(Req("r2", "read_file", "../../secrets.txt")));
        Assert.Equal(ToolErrorCode.Denied, denied.Code);
        Assert.IsType<ToolError>(await Ask(Req("r3", "write_file", "C:\\Windows\\win.ini")));
        // Phase 3: a write inside the workspace is denied too; there is no write tool to approve.
        Assert.Equal(ToolErrorCode.Denied, Assert.IsType<ToolError>(await Ask(Req("r4", "write_file", "src/db.ts"))).Code);

        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
        var audit = await db.ToolAudit.OrderBy(a => a.Id).ToListAsync();
        Assert.Equal(["allowed", "denied", "denied", "denied"], audit.Select(a => a.Decision));
        Assert.Empty(await db.Gates.Where(g => g.Kind == "tool").ToListAsync());
    }

    [Fact]
    public async Task RestartMarksRunsInterruptedAndKeepsTheirEvents()
    {
        var dataDir = Path.Combine(Path.GetTempPath(), "krevu-restart-" + Guid.NewGuid().ToString("N")[..8]);
        string runId;
        using (var first = new KrevuFactory(dataDir: dataDir, record: true))
        {
            var token = first.ActAsWorker();
            (_, _, runId) = await TestApi.StartRun(first);
            await TestApi.Worker(first, token).PostAsync("/internal/events", TestApi.Body(TestApi.Event("agent.started", runId)));
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        }
        using var second = new KrevuFactory(dataDir: dataDir, record: true);
        try
        {
        var c = second.CreateClient();
        var run = await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{runId}"));
        Assert.Equal(RunPhase.Interrupted, run.Phase);
        var events = await TestApi.Read<EventList>(await c.GetAsync($"/api/runs/{runId}/events"));
        Assert.Equal(["run.started", "agent.started", "run.failed"], events.Events.Select(e => TypeOf(e.Event)));
        Assert.Equal(RunFailReason.Interrupted, Assert.IsType<RunFailedEvent>(events.Events[^1].Event).Payload.Reason);
        Assert.Equal([1, 2, 3], events.Events.Select(e => e.Seq));
        }
        finally
        {
            second.DeleteDataDir();
        }
    }

    [Fact]
    public async Task StreamReplaysThenGoesLiveAndReconnectsWithoutGapsOrRepeats()
    {
        using var f = new KrevuFactory(record: true);
        var token = f.ActAsWorker();
        var (_, _, runId) = await TestApi.StartRun(f);
        var w = TestApi.Worker(f, token);
        for (var i = 0; i < 3; i++) await w.PostAsync("/internal/events", TestApi.Body(TestApi.Event("log.line", runId)));

        var seen = new List<int>();
        using (var ws = await Connect(f, runId, 0))
        {
            seen.AddRange(await Receive(ws, 4));   // 1..4 replayed
            var posting = Task.Run(async () =>
            {
                for (var i = 0; i < 3; i++) await w.PostAsync("/internal/events", TestApi.Body(TestApi.Event("log.line", runId)));
            });
            seen.AddRange(await Receive(ws, 3));   // 5..7 live
            await posting;
            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        }
        // Missed while disconnected.
        for (var i = 0; i < 2; i++) await w.PostAsync("/internal/events", TestApi.Body(TestApi.Event("log.line", runId)));
        using (var ws = await Connect(f, runId, seen[^1]))
        {
            var during = Task.Run(async () => await w.PostAsync("/internal/events", TestApi.Body(TestApi.Event("log.line", runId))));
            seen.AddRange(await Receive(ws, 3));
            await during;
        }
        Assert.Equal(Enumerable.Range(1, 10), seen);
    }

    [Fact]
    public async Task StreamRefusesAWrongOrMissingOrigin()
    {
        using var f = new KrevuFactory(record: true);
        var (_, _, runId) = await TestApi.StartRun(f);
        foreach (var origin in new[] { "http://evil.example", null })
        {
            var client = f.Server.CreateWebSocketClient();
            client.ConfigureRequest = r => { if (origin is not null) r.Headers.Origin = origin; };
            var e = await Assert.ThrowsAnyAsync<Exception>(() => client.ConnectAsync(new Uri($"ws://localhost/api/runs/{runId}/stream"), CancellationToken.None));
            Assert.Contains("403", e.Message);
        }
    }

    internal static async Task<WebSocket> Connect(KrevuFactory f, string runId, int afterSeq)
    {
        var client = f.Server.CreateWebSocketClient();
        client.ConfigureRequest = r => r.Headers.Origin = TestApi.WebOrigin;
        return await client.ConnectAsync(new Uri($"ws://localhost/api/runs/{runId}/stream?afterSeq={afterSeq}"), CancellationToken.None);
    }

    internal static async Task<List<int>> Receive(WebSocket ws, int count)
    {
        var got = new List<int>();
        var buf = new byte[1 << 20];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (got.Count < count)
        {
            var sb = new StringBuilder();
            WebSocketReceiveResult r;
            do
            {
                r = await ws.ReceiveAsync(buf, timeout.Token);
                sb.Append(Encoding.UTF8.GetString(buf, 0, r.Count));
            } while (!r.EndOfMessage);
            got.Add(KrevuJson.Read<SequencedEvent>(sb.ToString()).Seq);
        }
        return got;
    }

    internal static string TypeOf(RunEvent e) => (string)JsonNode.Parse(KrevuJson.Write(e))!["type"]!;
}
