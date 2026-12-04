using System.Net;
using System.Text.Json.Nodes;
using Krevu.Api.Data;
using Krevu.Api.Worker;
using Krevu.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Krevu.Api.Tests;

/// <summary>
/// Phase 6 Step 1: the eval flag (docs/eval-plan.md, "The eval flag"). Only an API started with KREVU_EVAL=1 on an
/// evaluation data folder accepts eval: true, and only for a project inside that folder; a normal run ignores it.
/// </summary>
public sealed class EvalFlagTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "krevu-evalflag-" + Guid.NewGuid().ToString("N")[..10]);
    private string EvalData => Path.Combine(_root, "eval", "batch", "task", "data");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static Dictionary<string, string?> Eval(bool on) => new() { ["Krevu:Eval"] = on ? "true" : "false" };

    private static async Task<(HttpClient C, string ChatId)> Chat(KrevuFactory f, string? folder = null)
    {
        var c = f.CreateClient();
        Project project;
        if (folder is null) project = await TestApi.Read<Project>(await c.PostAsync("/api/projects/demo", null));
        else
        {
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(Path.Combine(folder, "package.json"), "{}\n");
            project = await TestApi.Read<Project>(await c.PostAsync("/api/projects", TestApi.Body(new JsonObject { ["folder"] = folder })));
        }
        var chat = await TestApi.Read<Chat>(await c.PostAsync("/api/chats", TestApi.Body(new JsonObject { ["projectId"] = project.Id, ["prompt"] = "x" })));
        return (c, chat.Id);
    }

    private static Task<HttpResponseMessage> Start(HttpClient c, string chatId, bool? eval) =>
        c.PostAsync("/api/runs", TestApi.Body(eval is null
            ? new JsonObject { ["chatId"] = chatId, ["prompt"] = "Build a REST API with auth" }
            : new JsonObject { ["chatId"] = chatId, ["prompt"] = "Build a REST API with auth", ["eval"] = eval }));

    [Fact]
    public async Task ANormalApiRefusesTheFlag()
    {
        using var f = new KrevuFactory(Eval(false), record: true);
        var (c, chat) = await Chat(f);
        var res = await Start(c, chat, true);
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Contains("KREVU_EVAL=1", await res.Content.ReadAsStringAsync());
        Assert.Empty(f.Worker.Commands);                              // nothing started
        Assert.Empty((await TestApi.Read<RunList>(await c.GetAsync("/api/runs"))).Runs);
    }

    [Fact]
    public async Task TheFlagCannotTouchANormalDataFolder()
    {
        // KREVU_EVAL=1, but the data folder is the ordinary kind (no "eval" folder above it).
        using var f = new KrevuFactory(Eval(true), record: true);
        Assert.False(KrevuOptions.IsEvalFolder(f.DataDir));
        var (c, chat) = await Chat(f);
        var res = await Start(c, chat, true);
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Contains("evaluation data folder", await res.Content.ReadAsStringAsync());
        Assert.Empty(f.Worker.Commands);
    }

    [Fact]
    public async Task AnEvalRunNeedsAProjectInsideTheEvalDataFolder()
    {
        using var f = new KrevuFactory(Eval(true), dataDir: EvalData, record: true);
        var outside = Path.Combine(_root, "someone-elses-project");
        var (c, chat) = await Chat(f, outside);
        var res = await Start(c, chat, true);
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Contains("temporary project inside the evaluation data folder", await res.Content.ReadAsStringAsync());
        // The same project may still have a normal run: the flag is the only thing refused.
        var normal = await TestApi.Read<StartRunResult>(await Start(c, chat, null));
        Assert.True(normal.Ok);
    }

    [Fact]
    public async Task AnEvalApiOnAnEvalFolderStartsAnEvalRunAndANormalRunIgnoresIt()
    {
        using var f = new KrevuFactory(Eval(true), dataDir: EvalData, record: true);
        Assert.True(KrevuOptions.IsEvalFolder(f.DataDir));
        var (c, chat) = await Chat(f);                                // the demo project lives in <data>\projects
        var started = await TestApi.Read<StartRunResult>(await Start(c, chat, true));
        Assert.True(started.Ok);
        var run = await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{started.RunId}"));
        Assert.True(run.Eval);
        // The worker sees an ordinary start_run: the flag changes nothing in the graph.
        Assert.IsType<StartRun>(f.Worker.Commands.Last());

        var normal = await TestApi.Read<StartRunResult>(await Start(c, chat, false));
        Assert.True(normal.Ok);
        Assert.Null((await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{normal.RunId}"))).Eval);
    }

    [Fact]
    public async Task ANormalApiStillRunsNormalRuns()
    {
        using var f = new KrevuFactory(Eval(false), record: true);
        var (c, chat) = await Chat(f);
        Assert.True((await TestApi.Read<StartRunResult>(await Start(c, chat, null))).Ok);
        Assert.True((await TestApi.Read<StartRunResult>(await Start(c, chat, false))).Ok);
    }

    /// <summary>
    /// A whole evaluation run (the Phase 2 engine, so no Docker is needed) writes only inside its own data folder:
    /// a folder beside it is untouched, and every path the tool gate saw is inside the run's project.
    /// </summary>
    [Fact]
    public async Task AnEvalRunNeverWritesOutsideItsOwnFolders()
    {
        var outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(outside);
        await File.WriteAllTextAsync(Path.Combine(outside, "keep.txt"), "untouched\n");
        Snapshot before = Snap(_root, EvalData);

        string runId, folder;
        using (var f = new KrevuFactory(new()
        {
            ["Krevu:Eval"] = "true",
            ["Krevu:Worker:Enabled"] = "true",
            ["Krevu:Worker:Python"] = KrevuFactory.Python,
            ["Krevu:Worker:WorkingDir"] = Path.Combine(KrevuFactory.RepoRoot, "worker"),
            ["Krevu:Worker:Env:KREVU_WORKER_SPEED"] = "0",
            ["Krevu:Worker:Env:KREVU_WORKER_ENGINE"] = "fake",
        }, dataDir: EvalData, kestrel: true))
        {
            var link = f.Service<WorkerLink>();
            await Wait.Until(() => link.State == WorkerState.Running, "the worker", f);
            var (c, chat) = await Chat(f);
            var started = await TestApi.Read<StartRunResult>(await Start(c, chat, true));
            Assert.True(started.Ok);
            runId = started.RunId!;
            folder = (await TestApi.Read<Project>(await c.GetAsync($"/api/projects/{(await TestApi.Read<RunSummary>(await c.GetAsync($"/api/runs/{runId}"))).ProjectId}"))).Folder;
            for (var n = 0; n < 12; n++)
            {
                List<JsonObject> events = [];
                await Wait.Until(async () =>
                {
                    events = JsonNode.Parse(await c.GetStringAsync($"/api/runs/{runId}/events"))!["events"]!.AsArray().Select(e => e!["event"]!.AsObject()).ToList();
                    return events.Count > 0 && (string)events[^1]["type"]! is "gate.opened" or "run.finished" or "run.failed" or "run.stopped" or "heal.exhausted";
                }, "the run to stop at a gate or end", f);
                var last = (string)events[^1]["type"]!;
                if (last is "run.finished" or "run.failed" or "run.stopped") break;
                var res = last == "heal.exhausted"
                    ? await c.PostAsync($"/api/runs/{runId}/stop", null)
                    : await c.PostAsync($"/api/runs/{runId}/gates/{events[^1]["payload"]!["gateId"]}", TestApi.Body(new JsonObject { ["decision"] = "approve" }));
                Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
                await Wait.Until(async () => JsonNode.Parse(await c.GetStringAsync($"/api/runs/{runId}/events"))!["events"]!.AsArray().Count > events.Count, "the run to move on", f);
            }
            using var scope = f.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
            var audit = await db.ToolAudit.Where(a => a.RunId == runId).ToListAsync();
            var root = Path.GetFullPath(folder);
            foreach (var row in audit)
                foreach (var p in Paths(JsonNode.Parse(row.ArgumentsJson)))
                    Assert.True(!Path.IsPathRooted(p) ? !p.Split('/', '\\').Contains("..") : Path.GetFullPath(p).StartsWith(root, StringComparison.OrdinalIgnoreCase),
                        $"{row.Tool} named {p}, outside the run's project");
        }
        Assert.StartsWith(Path.GetFullPath(EvalData), Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase);
        // Nothing outside the evaluation data folder changed.
        Assert.Equal(before.Outside, Snap(_root, EvalData).Outside);
    }

    private static IEnumerable<string> Paths(JsonNode? args) => args switch
    {
        JsonObject o => o.Where(p => p.Key is "path" or "paths" or "folder" or "file").SelectMany(p => p.Value switch
        {
            JsonArray a => a.Select(x => (string?)x ?? ""),
            JsonValue v when v.TryGetValue<string>(out var s) => [s],
            _ => [],
        }),
        _ => [],
    };

    private sealed record Snapshot(string Outside);

    /// <summary>Every file under root but outside the data folder, with its size and content hash.</summary>
    private static Snapshot Snap(string root, string data)
    {
        var d = Path.GetFullPath(data);
        var rows = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(p => !Path.GetFullPath(p).StartsWith(d, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p, StringComparer.Ordinal)
            .Select(p => p[root.Length..] + ":" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(p))));
        return new Snapshot(string.Join("\n", rows));
    }
}
