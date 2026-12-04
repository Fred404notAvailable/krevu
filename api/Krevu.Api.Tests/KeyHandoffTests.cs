using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Krevu.Api.Worker;
using Krevu.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Krevu.Api.Tests;

/// <summary>
/// Step 7: the API hands the model key to the worker in its environment, starts the worker again
/// when the key changes, and the key never shows up anywhere else: not in a response, a log line,
/// an event, a command or a file in the data folder, error paths included.
/// </summary>
public class KeyHandoffTests
{
    private const string KeyA = "sk-handoff-AAAA-3f9e1c7b";
    private const string KeyB = "sk-handoff-BBBB-8d2a6e40";

    private static KrevuFactory WithStandIn(string mode) => new(new()
    {
        ["Krevu:Model:Mode"] = mode,
        ["Krevu:Model:Config"] = Path.Combine(KrevuFactory.RepoRoot, "config", "model.json"),
        ["Krevu:Worker:Enabled"] = "true",
        ["Krevu:Worker:Python"] = KrevuFactory.Python,
        ["Krevu:Worker:Args:0"] = Path.Combine(AppContext.BaseDirectory, "standin_worker.py"),
        ["Krevu:Worker:WorkingDir"] = AppContext.BaseDirectory,
        ["Krevu:Worker:MaxBackoffSeconds"] = "1",
    });

    private static string Sha(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)));

    /// <summary>What the running worker says it received (a hash, never the key).</summary>
    private static async Task<string?> WorkerKeyHash(WorkerLink link)
    {
        using var http = new HttpClient();
        var req = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{link.Port}/health");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", link.Token);
        var body = JsonNode.Parse(await (await http.SendAsync(req)).Content.ReadAsStringAsync())!;
        return (string?)body["keySha256"];
    }

    /// <summary>The worker's key hash ("" for none), or null while it cannot be reached: a restart replaces the process,
    /// and the old one can stop answering before the link notices (seen on CI's slower runners).</summary>
    private static async Task<string?> TryKeyHash(WorkerLink link)
    {
        try { return await WorkerKeyHash(link) ?? ""; }
        catch (HttpRequestException) { return null; }
        catch (TaskCanceledException) { return null; }
    }

    private static Task Ready(KrevuFactory f, WorkerLink link, int launches) =>
        Wait.Until(() => link.State == WorkerState.Running && link.Launches >= launches, $"worker launch {launches}", f);

    private static Task<HttpResponseMessage> Store(HttpClient c, string key) =>
        c.PutAsync("/api/secrets/model-key", TestApi.Body(new JsonObject { ["provider"] = "DeepSeek", ["key"] = key }));

    [Fact]
    public async Task TheKeyReachesTheWorkerAndANewKeyStartsItAgain()
    {
        using var f = WithStandIn("deepseek");
        var c = f.CreateClient();
        var link = f.Service<WorkerLink>();
        await Ready(f, link, 1);
        Assert.Null(await WorkerKeyHash(link));                 // no key stored yet

        Assert.True((await Store(c, KeyA)).IsSuccessStatusCode);
        await Ready(f, link, 2);
        await Wait.Until(async () => await TryKeyHash(link) == Sha(KeyA), "the worker with key A", f);

        Assert.True((await Store(c, KeyB)).IsSuccessStatusCode);   // the newest key wins
        await Ready(f, link, 3);
        await Wait.Until(async () => await TryKeyHash(link) == Sha(KeyB), "the worker with key B", f);

        var settings = await TestApi.Read<Settings>(await c.GetAsync("/api/settings"));
        foreach (var k in settings.ModelKeys) Assert.True((await c.DeleteAsync($"/api/secrets/model-key/{k.Id}")).IsSuccessStatusCode);
        await Wait.Until(async () => link.State == WorkerState.Running && await TryKeyHash(link) == "", "a worker without a key", f);

        AssertNoKeyAnywhere(f, KeyA, KeyB);
    }

    [Fact]
    public async Task TheScriptedModelGetsNoKeyEvenWhenOneIsStored()
    {
        using var f = WithStandIn("scripted");
        var c = f.CreateClient();
        var link = f.Service<WorkerLink>();
        await Ready(f, link, 1);
        Assert.True((await Store(c, KeyA)).IsSuccessStatusCode);
        await Task.Delay(300);
        Assert.Equal(1, link.Launches);                         // no restart for the scripted model
        Assert.Null(await WorkerKeyHash(link));
        AssertNoKeyAnywhere(f, KeyA);
    }

    [Fact]
    public async Task NoCommandEventOrErrorCarriesTheKey()
    {
        using var f = new KrevuFactory(new()
        {
            ["Krevu:Model:Mode"] = "deepseek",
            ["Krevu:Model:Config"] = Path.Combine(KrevuFactory.RepoRoot, "config", "model.json"),
        }, record: true, services: s => s.AddHttpClient("model").ConfigurePrimaryHttpMessageHandler(() => FakeModelHandler.Status(System.Net.HttpStatusCode.Unauthorized)));
        var token = f.ActAsWorker();
        var c = f.CreateClient();
        var bodies = new List<string>();

        // Error paths first: refused without a key, a failing key test, bad bodies that carry it.
        var project = await TestApi.Read<Project>(await c.PostAsync("/api/projects/demo", null));
        var chat = await TestApi.Read<Chat>(await c.PostAsync("/api/chats", TestApi.Body(new JsonObject { ["projectId"] = project.Id, ["prompt"] = "x" })));
        bodies.Add(await (await c.PostAsync("/api/runs", TestApi.Body(new JsonObject { ["chatId"] = chat.Id, ["prompt"] = "x" }))).Content.ReadAsStringAsync());
        bodies.Add(await (await c.PutAsync("/api/secrets/model-key", TestApi.Body(new JsonObject { ["provider"] = "DeepSeek", ["key"] = KeyA, ["x"] = KeyA }))).Content.ReadAsStringAsync());
        Assert.True((await Store(c, KeyA)).IsSuccessStatusCode);
        bodies.Add(await (await c.PostAsync("/api/secrets/model-key/test", TestApi.Body("{}"))).Content.ReadAsStringAsync());
        bodies.Add(await (await c.PostAsync("/api/secrets/model-key/test", TestApi.Body(new JsonObject { ["key"] = KeyA }))).Content.ReadAsStringAsync());

        // A whole run's traffic.
        var start = await TestApi.Read<StartRunResult>(await c.PostAsync("/api/runs", TestApi.Body(new JsonObject { ["chatId"] = chat.Id, ["prompt"] = "x" })));
        Assert.True(start.Ok);
        var w = TestApi.Worker(f, token);
        await w.PostAsync("/internal/events", TestApi.Body(TestApi.Event("agent.started", start.RunId!)));
        await w.PostAsync("/internal/events", TestApi.Body(TestApi.Event("run.failed", start.RunId!, p => { p["reason"] = "agent-failed"; p["message"] = "The model did not answer: rate limited (429)."; })));
        foreach (var path in new[] { "/api/settings", "/api/runs", $"/api/runs/{start.RunId}/events", $"/api/chats/{chat.Id}", "/health" })
            bodies.Add(await (await c.GetAsync(path)).Content.ReadAsStringAsync());

        foreach (var b in bodies) Assert.DoesNotContain(KeyA, b);
        foreach (var cmd in f.Worker.Commands) Assert.DoesNotContain(KeyA, KrevuJson.Write(cmd));
        AssertNoKeyAnywhere(f, KeyA);
    }

    private static void AssertNoKeyAnywhere(KrevuFactory f, params string[] keys)
    {
        foreach (var key in keys)
        {
            foreach (var line in f.Logs.Lines) Assert.DoesNotContain(key, line);
            foreach (var file in Directory.EnumerateFiles(f.DataDir, "*", SearchOption.AllDirectories))
            {
                string? text = null;
                // SQLite may be deleting its -wal file right now (Windows reports access denied while a delete is
                // pending): try again for a moment; a file that is then gone holds nothing.
                for (var attempt = 0; text is null && File.Exists(file); attempt++)
                {
                    try
                    {
                        using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        text = new StreamReader(s).ReadToEnd();
                    }
                    catch (FileNotFoundException) { break; }
                    catch (UnauthorizedAccessException) when (attempt < 20) { Thread.Sleep(50); }
                }
                if (text is not null) Assert.DoesNotContain(key, text);
            }
        }
    }
}
