using System.Text.Json.Nodes;
using Krevu.Api.Data;
using Krevu.Api.Mcp;
using Krevu.Api.Worker;
using Krevu.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Krevu.Api.Tests;

/// <summary>
/// Phase 7 Step 3 and Step 5 tests 6, 7 and 8 against Docker, with the real Playwright server in the browser sidecar:
/// the dev server, the facts a real browser measures, a whole graph run whose visual round fixes a console error, and
/// nothing left behind.
/// </summary>
[Trait("Category", "Docker")]
public sealed class VisualDockerTests : IDisposable
{
    private readonly VaultFixture _vault = new();
    public void Dispose() => _vault.Dispose();

    /// <summary>A page with a console error and an element wider than a phone: both are failures at 390 px.</summary>
    private const string Broken = "<!doctype html><html><head><title>The Weekly Note</title></head><body style=\"margin:0\">" +
        "<h1>The Weekly Note</h1><div style=\"width:600px\">wide</div><img src=\"logo.png\">" +
        "<script>console.error('signup form missing');</script></body></html>\n";
    private const string Fixed = "<!doctype html><html><head><title>The Weekly Note</title><meta name=\"viewport\" content=\"width=device-width\"></head>" +
        "<body style=\"margin:0\"><h1>The Weekly Note</h1><div style=\"max-width:100%\">fits</div></body></html>\n";

    private static JsonObject Mcp(string tool, JsonObject? args = null) =>
        new() { ["server"] = "playwright", ["tool"] = tool, ["arguments"] = args ?? [] };

    [DockerFact]
    public async Task TheDevServerAndTheRealBrowserMeasureTheSeededPage()
    {
        using var f = new KrevuFactory(record: true, services: s =>
        {
            s.RemoveAll<IMcpRegistry>();
            s.AddSingleton<IMcpRegistry>(new FakeMcpRegistry());
        });
        using var r = await WorkToolsTests.ApprovedOn(f, f.ActAsWorker());
        Directory.CreateDirectory(Path.Combine(r.Workspace, "public"));
        await File.WriteAllTextAsync(Path.Combine(r.Workspace, "public", "index.html"), Broken);
        await r.Ok("check.run", [], "api_backend");

        // No frontend task and no serve command: nothing starts, and the reason says why.
        var none = await r.Ask("serve.start", new() { ["frontend"] = false }, "qa");
        Assert.False((bool)none["result"]!["started"]!);
        Assert.StartsWith("The project has no web front end", (string)none["result"]!["reason"]!);

        var start = await r.Ask("serve.start", new() { ["frontend"] = true }, "qa");
        Assert.True((bool)start["result"]!["started"]!, start.ToJsonString());
        Assert.True((bool)start["result"]!["ready"]!);
        Assert.Equal(("static", 4173), ((string)start["result"]!["kind"]!, (int)start["result"]!["port"]!));

        var nav = await r.Ask("mcp.call", Mcp("browser_navigate", new() { ["url"] = "http://localhost:4173/" }), "qa");
        Assert.Equal("tool_result", (string)nav["type"]!);
        Assert.Contains("The Weekly Note", (string)nav["result"]!["text"]!);
        await r.Ask("mcp.call", Mcp("browser_resize", new() { ["width"] = 390, ["height"] = 900 }), "qa");
        var facts = (string)(await r.Ask("mcp.call", Mcp("browser_evaluate", new() { ["function"] = "page-facts" }), "qa"))["result"]!["text"]!;
        Assert.Contains("\\\"status\\\":200", facts);
        Assert.Contains("\\\"horizontalScroll\\\":true", facts);
        Assert.Contains("\\\"missingAlt\\\":[\\\"logo.png\\\"]", facts);
        var shot = await r.Ask("mcp.call", Mcp("browser_take_screenshot", new() { ["type"] = "png", ["fullPage"] = true }), "qa");
        var id = (string)Assert.Single(shot["result"]!["images"]!.AsArray())!["fileId"]!;
        Assert.NotNull(f.Service<RunFiles>().PathOf(r.RunId, id));
        var console = (string)(await r.Ask("mcp.call", Mcp("browser_console_messages", new() { ["level"] = "error" }), "qa"))["result"]!["text"]!;
        Assert.Contains("signup form missing", console);
        Assert.Equal("tool_result", (string)(await r.Ask("serve.stop", [], "qa"))["type"]!);

        // The run ends: the sandbox, the browser sidecar and its server go; nothing is left.
        await f.Service<Krevu.Api.Sandbox.SandboxService>().DestroyAsync(r.RunId);
        Assert.False(f.Service<McpHost>().Running(r.RunId, "playwright"));
        Assert.DoesNotContain(await f.Service<Krevu.Api.Sandbox.SandboxService>().ContainersAsync(), n => n.Contains(r.RunId));
    }

    private KrevuFactory Graph(string script) => new(new()
    {
        ["Krevu:Worker:Enabled"] = "true",
        ["Krevu:Worker:Python"] = KrevuFactory.Python,
        ["Krevu:Worker:WorkingDir"] = Path.Combine(KrevuFactory.RepoRoot, "worker"),
        ["Krevu:Worker:Env:KREVU_WORKER_SPEED"] = "0",
        ["Krevu:Worker:Env:KREVU_WORKER_ENGINE"] = "graph",
        ["Krevu:Worker:Env:KREVU_MODEL_SCRIPT"] = script,
        ["Krevu:Worker:MaxBackoffSeconds"] = "1",
        ["Krevu:Vault:DataDir"] = _vault.DataDir,
    }, kestrel: true);

    private static JsonObject Writes(string path, string content) =>
        new() { ["tool_calls"] = new JsonArray(new JsonObject { ["name"] = "fs_write", ["arguments"] = new JsonObject { ["path"] = path, ["content"] = content } }) };
    private static JsonObject Finish(string summary) =>
        new() { ["tool_calls"] = new JsonArray(new JsonObject { ["name"] = "finish", ["arguments"] = new JsonObject { ["summary"] = summary } }) };

    [DockerFact]
    public async Task AWholeRunOnAWebProjectFixesAConsoleErrorInOneVisualRound()
    {
        var plan = JsonNode.Parse("""
            {"summary":"A landing page.","risks":[],"tasks":[
              {"id":"page","title":"The landing page","description":"public/index.html","subagent":"frontend","filesAllowed":["public/index.html"],"dependsOn":[],"acceptance":["The page shows the title"]},
              {"id":"tests","title":"A test","description":"test/page.test.js","subagent":"test_engineer","filesAllowed":["test/page.test.js"],"dependsOn":["page"],"acceptance":["The test passes"]}]}
            """);
        var script = new JsonObject
        {
            ["architect/plan"] = new JsonArray(new JsonObject { ["json"] = plan }),
            ["developer/task:page"] = new JsonArray(Writes("public/index.html", Broken), Finish("page written")),
            ["developer/task:tests"] = new JsonArray(Writes("test/page.test.js",
                "import test from 'node:test';\nimport assert from 'node:assert/strict';\nimport { readFileSync } from 'node:fs';\n" +
                "test('the page has its title', () => { assert.match(readFileSync('public/index.html', 'utf8'), /The Weekly Note/); });\n"), Finish("test written")),
            ["developer/visfix"] = new JsonArray(Writes("public/index.html", Fixed), Finish("fixed what the browser found")),
            ["developer/fix"] = new JsonArray(Finish("nothing to change")),
        };
        var scriptPath = Path.Combine(Path.GetTempPath(), $"krevu-visual-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(scriptPath, script.ToJsonString());
        try
        {
            using var f = Graph(scriptPath);
            var c = f.CreateClient();
            var link = f.Service<WorkerLink>();
            await Wait.Until(() => link.State == WorkerState.Running, "the worker", f);
            var folder = Path.Combine(f.DataDir, "work", "landing");
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(Path.Combine(folder, "package.json"), """{ "name": "landing", "private": true, "type": "module", "scripts": { "test": "node --test --test-reporter=tap" } }""" + "\n");
            var project = await TestApi.Read<Project>(await c.PostAsync("/api/projects", TestApi.Body(new JsonObject { ["folder"] = folder })));
            var chat = await TestApi.Read<Chat>(await c.PostAsync("/api/chats", TestApi.Body(new JsonObject { ["projectId"] = project.Id, ["prompt"] = "landing page" })));
            var run = await TestApi.Read<StartRunResult>(await c.PostAsync("/api/runs", TestApi.Body(new JsonObject { ["chatId"] = chat.Id, ["prompt"] = "landing page" })));
            var runId = run.RunId!;

            async Task<List<JsonObject>> Events() =>
                JsonNode.Parse(await c.GetStringAsync($"/api/runs/{runId}/events"))!["events"]!.AsArray().Select(e => e!["event"]!.AsObject()).ToList();
            async Task<JsonObject> Gate(int n)
            {
                List<JsonObject> ev = [];
                await Wait.Until(async () => (ev = await Events()).Count(e => (string)e["type"]! == "gate.opened") >= n
                    || ev.Count > 0 && (string)ev[^1]["type"]! is "run.failed" or "run.stopped", $"gate #{n}", f,
                    async () => string.Join(", ", (await Events()).Select(e => (string)e["type"]!)), seconds: 600);
                return ev.Where(e => (string)e["type"]! == "gate.opened").Skip(n - 1).First();
            }
            var g1 = await Gate(1);
            await c.PostAsync($"/api/runs/{runId}/gates/{g1["payload"]!["gateId"]}", TestApi.Body(new JsonObject { ["decision"] = "approve" }));
            var g2 = await Gate(2);
            Assert.Equal("review", (string)g2["payload"]!["kind"]!);

            var events = await Events();
            var visual = events.Where(e => (string)e["type"]! == "visual.finished").Select(e => e["payload"]!.AsObject()).ToList();
            Assert.Equal(2, visual.Count);
            var (first, second) = (visual[0], visual[1]);
            Assert.Equal([390, 768, 1280], first["shots"]!.AsArray().Select(s => (int)s!["width"]!));
            Assert.Equal(200, (int)first["facts"]!["status"]!);
            Assert.Equal("The Weekly Note", (string)first["facts"]!["title"]!);
            Assert.True((bool)first["facts"]!["horizontalScroll390"]!);
            Assert.Contains(first["facts"]!["consoleErrors"]!.AsArray(), e => ((string)e!).Contains("signup form missing"));
            Assert.Contains(first["failures"]!.AsArray(), x => ((string)x!).StartsWith("A console error"));
            Assert.Contains(first["failures"]!.AsArray(), x => ((string)x!).Contains("scrolls sideways at 390 px"));
            Assert.Empty(second["failures"]!.AsArray());
            Assert.Empty(second["open"]!.AsArray());
            Assert.Equal(3, second["shots"]!.AsArray().Count);
            var opened = events.Last(e => (string)e["type"]! == "review.opened")["payload"]!;
            Assert.Equal(1, (int)opened["counters"]!["visual"]!);

            // Every screenshot is a run file served by its ID; the events carry IDs, never bytes.
            var files = f.Service<RunFiles>();
            foreach (var s in first["shots"]!.AsArray().Concat(second["shots"]!.AsArray()))
                Assert.NotNull(files.PathOf(runId, (string)s!["fileId"]!));
            Assert.DoesNotContain(events, e => e.ToJsonString().Contains("iVBOR"));
            using (var scope = f.Services.CreateScope())
            {
                var audit = await scope.ServiceProvider.GetRequiredService<KrevuDb>().ToolAudit.Where(a => a.RunId == runId && a.Tool == "mcp.call").ToListAsync();
                Assert.NotEmpty(audit);
                Assert.All(audit, a => Assert.Equal(("qa", "allowed"), (a.Agent, a.Decision)));
            }

            // Stop: the run ends, and its sandbox, browser sidecar and server go with it.
            await c.PostAsync($"/api/runs/{runId}/stop", null);
            await Wait.Until(async () => (await Events()).Any(e => (string)e["type"]! == "run.stopped"), "run.stopped", f);
            await Wait.Until(async () => !(await f.Service<Krevu.Api.Sandbox.SandboxService>().ContainersAsync()).Any(n => n.Contains(runId)), "no container left", f);
        }
        finally { File.Delete(scriptPath); }
    }
}
