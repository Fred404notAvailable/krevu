using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Krevu.Contracts;

namespace Krevu.Api.Tests;

/// <summary>Step 8: the guards, and that a stored key never comes back out.</summary>
public class SecurityTests
{
    private const string Key = "sk-ant-SECRET-krevu-test-7f3a9c2e";

    [Theory]
    [InlineData("/internal/events")]
    [InlineData("/internal/tools")]
    public async Task InternalEndpointsNeedTheWorkerToken(string path)
    {
        using var f = new KrevuFactory(record: true);
        var token = f.ActAsWorker();
        var (_, _, runId) = await TestApi.StartRun(f);
        var body = TestApi.Event("log.line", runId).ToJsonString();

        var c = f.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsync(path, TestApi.Body(body))).StatusCode);

        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token + "x");
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsync(path, TestApi.Body(body))).StatusCode);

        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsync(path, TestApi.Body(body))).StatusCode);

        // The right token from a browser page is still refused.
        var browser = TestApi.Worker(f, token);
        browser.DefaultRequestHeaders.Add("Origin", TestApi.WebOrigin);
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.PostAsync(path, TestApi.Body(body))).StatusCode);

        // Nothing was stored by the refused calls.
        var events = await TestApi.Read<EventList>(await c.GetAsync($"/api/runs/{runId}/events"));
        Assert.Single(events.Events);   // run.started, written by the API
    }

    [Theory]
    [InlineData("GET", "/api/settings")]
    [InlineData("PATCH", "/api/settings")]
    [InlineData("POST", "/api/projects/demo")]
    [InlineData("PUT", "/api/secrets/model-key")]
    public async Task AnotherOriginIsRefused(string method, string path)
    {
        using var f = new KrevuFactory(record: true);
        var c = f.CreateClient();
        foreach (var origin in new[] { "http://evil.example", "http://127.0.0.1:9999", "null", "http://localhost:5173.evil.example" })
        {
            var req = new HttpRequestMessage(new HttpMethod(method), path) { Content = method == "GET" ? null : TestApi.Body("{}") };
            req.Headers.Add("Origin", origin);
            var res = await c.SendAsync(req);
            Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
            Assert.False(res.Headers.Contains("Access-Control-Allow-Origin"));
        }
        // The web app's own origin is fine.
        var ok = new HttpRequestMessage(HttpMethod.Get, "/api/settings");
        ok.Headers.Add("Origin", TestApi.WebOrigin);
        Assert.Equal(HttpStatusCode.OK, (await c.SendAsync(ok)).StatusCode);
    }

    [Fact]
    public async Task AnotherHostNameIsRefused()
    {
        using var f = new KrevuFactory(record: true);
        var req = new HttpRequestMessage(HttpMethod.Get, "/api/settings");
        req.Headers.Host = "rebind.example";
        Assert.Equal(HttpStatusCode.BadRequest, (await f.CreateClient().SendAsync(req)).StatusCode);
    }

    [Fact]
    public async Task NoResponseOrLogContainsTheKey()
    {
        using var f = new KrevuFactory(record: true);
        var token = f.ActAsWorker();
        var c = f.CreateClient();
        var put = await c.PutAsync("/api/secrets/model-key", TestApi.Body(new JsonObject { ["provider"] = "Anthropic", ["key"] = Key }));
        var bodies = new List<string> { await put.Content.ReadAsStringAsync() };
        Assert.True(put.IsSuccessStatusCode, bodies[0]);
        var id = (await TestApi.Read<Settings>(await c.GetAsync("/api/settings"))).ModelKeys.Single().Id;
        Assert.Equal(1, f.Secrets.Count);
        Assert.Equal(Key, f.Secrets.Read($"Krevu/model-key/{id}"));

        // A whole run's worth of traffic, plus requests that fail.
        var (projectId, chatId, runId) = await TestApi.StartRun(f);
        var worker = TestApi.Worker(f, token);
        await worker.PostAsync("/internal/events", TestApi.Body(TestApi.Event("log.line", runId)));
        foreach (var path in new[] { "/health", "/api/settings", "/api/projects", $"/api/projects/{projectId}/files", "/api/chats",
                     $"/api/chats/{chatId}", "/api/runs", $"/api/runs/{runId}", $"/api/runs/{runId}/events", "/api/nope" })
            bodies.Add(await (await c.GetAsync(path)).Content.ReadAsStringAsync());
        // A bad body that carries the key: the error must not echo it.
        bodies.Add(await (await c.PutAsync("/api/secrets/model-key", TestApi.Body(new JsonObject { ["provider"] = "Nope", ["key"] = Key, ["extra"] = Key }))).Content.ReadAsStringAsync());
        bodies.Add(await (await c.PatchAsync("/api/settings", TestApi.Body(new JsonObject { ["apiKey"] = Key }))).Content.ReadAsStringAsync());

        foreach (var b in bodies) Assert.DoesNotContain(Key, b);
        Assert.Contains("Anthropic", bodies[2]);   // settings lists the key without its value
        foreach (var line in f.Logs.Lines) Assert.DoesNotContain(Key, line);
        foreach (var cmd in f.Worker.Commands) Assert.DoesNotContain(Key, KrevuJson.Write(cmd));
        foreach (var file in Directory.EnumerateFiles(f.DataDir, "*", SearchOption.AllDirectories))
        {
            string text;
            try
            {
                using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                text = await new StreamReader(s).ReadToEndAsync();
            }
            catch (FileNotFoundException) { continue; }   // SQLite removed its -wal/-shm file after it was listed
            Assert.DoesNotContain(Key, text);
        }

        // Removing it leaves nothing behind.
        Assert.True((await c.DeleteAsync($"/api/secrets/model-key/{id}")).IsSuccessStatusCode);
        Assert.Equal(0, f.Secrets.Count);
    }
}
