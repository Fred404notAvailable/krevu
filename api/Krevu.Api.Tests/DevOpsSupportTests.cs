using System.Net;
using System.Text.Json.Nodes;
using Krevu.Api.Logging;
using Krevu.Api.Sandbox;
using Krevu.Api.Secrets;
using Krevu.Api.Services;
using Krevu.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Krevu.Api.Tests;

public sealed class DevOpsSupportTests
{
    [Fact]
    public async Task Metrics_Endpoint_Exposes_Prometheus_Text_Format()
    {
        await using var factory = new KrevuFactory();
        using var client = factory.CreateClient();

        // Hit /health first so HTTP request counters are populated.
        var health = await client.GetAsync("/health");
        health.EnsureSuccessStatusCode();

        var res = await client.GetAsync("/metrics");
        res.EnsureSuccessStatusCode();
        Assert.StartsWith("text/plain", res.Content.Headers.ContentType?.MediaType);

        var body = await res.Content.ReadAsStringAsync();
        Assert.Contains("krevu_up 1", body);
        Assert.Contains("krevu_info{version=", body);
        Assert.Contains("krevu_worker_state{state=", body);
        Assert.Contains("krevu_runs_total", body);
        Assert.Contains("krevu_http_requests_total{method=\"GET\",status=\"200\"}", body);
    }

    [Fact]
    public void FileSecretStore_Persists_Reads_And_Deletes_Secrets()
    {
        var dir = Path.Combine(Path.GetTempPath(), "krevu-secrets-test-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var store1 = new FileSecretStore(dir);
            store1.Write("Krevu/model-key/deepseek", "sk-test-12345");

            var store2 = new FileSecretStore(dir);
            Assert.Equal("sk-test-12345", store2.Read("Krevu/model-key/deepseek"));
            Assert.True(store2.Delete("Krevu/model-key/deepseek"));
            Assert.Null(store2.Read("Krevu/model-key/deepseek"));
            Assert.False(store2.Delete("Krevu/model-key/deepseek"));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void KrevuOptions_Resolves_Host_And_Groq_Default_Config()
    {
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Krevu:Host"] = "0.0.0.0",
                ["Krevu:Port"] = "5317",
                ["Krevu:Model:Mode"] = "groq",
            })
            .Build();

        var opts = KrevuOptions.Resolve(cfg);
        Assert.Equal("0.0.0.0", opts.Host);
        Assert.Equal(5317, opts.Port);
        Assert.Equal("groq", opts.ModelMode);
        Assert.True(opts.IsRealModel);
        Assert.EndsWith("model.groq.json", opts.ModelConfigPath);
        Assert.Equal("Groq", opts.Model.Provider);
        Assert.Equal("https://api.groq.com/openai/v1", opts.Model.BaseUrl);
        Assert.Equal("none", opts.Model.ThinkingParam);
    }

    [Fact]
    public async Task Groq_ModelKeyTest_And_SecretMasking_Work()
    {
        const string groqKey = "gsk_test_1234567890abcdef1234567890";
        Assert.True(SecretMask.HasSecret(groqKey));
        Assert.DoesNotContain(groqKey, SecretMask.Text($"leaked {groqKey}"));
        Assert.DoesNotContain(groqKey, Redactor.Text($"leaked {groqKey}"));

        var handler = FakeModelHandler.Status(HttpStatusCode.OK);
        await using var factory = new KrevuFactory(new Dictionary<string, string?>
        {
            ["Krevu:Model:Mode"] = "groq",
            ["Krevu:Model:Config"] = Path.Combine(KrevuFactory.RepoRoot, "config", "model.groq.json"),
        }, record: true, services: s => s.AddHttpClient("model").ConfigurePrimaryHttpMessageHandler(() => handler));

        using var client = factory.CreateClient();
        var put = await client.PutAsync("/api/secrets/model-key",
            TestApi.Body(new JsonObject { ["provider"] = "Groq", ["key"] = groqKey }));
        put.EnsureSuccessStatusCode();

        var testRes = await TestApi.Read<TestModelKeyResult>(
            await client.PostAsync("/api/secrets/model-key/test", TestApi.Body(new JsonObject())));
        Assert.True(testRes.Ok);
        Assert.True(testRes.Called);
        Assert.Single(handler.Requests);
        Assert.Equal("https://api.groq.com/openai/v1/chat/completions", handler.Requests[0].Url);
        Assert.DoesNotContain("\"thinking\"", handler.Requests[0].Body);
    }

    [Fact]
    public async Task Exec_Endpoint_Validates_Run_State_And_Action()
    {
        await using var factory = new KrevuFactory(record: true);
        using var client = factory.CreateClient();

        var missing = await client.PostAsync("/api/runs/run_missing/exec", TestApi.Body(new JsonObject { ["action"] = "test" }));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        var project = await TestApi.Read<Project>(await client.PostAsync("/api/projects/demo", null));
        var chat = await TestApi.Read<Chat>(await client.PostAsync("/api/chats",
            TestApi.Body(new JsonObject { ["projectId"] = project.Id, ["prompt"] = "Build app" })));
        var started = await TestApi.Read<StartRunResult>(await client.PostAsync("/api/runs",
            TestApi.Body(new JsonObject { ["chatId"] = chat.Id, ["prompt"] = "Build app" })));
        Assert.True(started.Ok);

        var badAction = await client.PostAsync($"/api/runs/{started.RunId}/exec",
            TestApi.Body(new JsonObject { ["action"] = "bad" }));
        Assert.Equal(HttpStatusCode.BadRequest, badAction.StatusCode);

        var emptyCustom = await client.PostAsync($"/api/runs/{started.RunId}/exec",
            TestApi.Body(new JsonObject { ["action"] = "custom", ["command"] = "  " }));
        Assert.Equal(HttpStatusCode.BadRequest, emptyCustom.StatusCode);
    }

    [Fact]
    public void SandboxSpec_Detects_Web_Python_FastApi_And_FormatTestCommand()
    {
        var tmp = Directory.CreateTempSubdirectory("krevu-spec-");
        try
        {
            var viteDir = Path.Combine(tmp.FullName, "vite-app");
            Directory.CreateDirectory(viteDir);
            File.WriteAllText(Path.Combine(viteDir, "package.json"), """
                {"name":"ui","scripts":{"dev":"vite","test":"node --test"},"devDependencies":{"vite":"6.0.0"}}
                """);
            var viteSpec = SandboxSpec.Detect(viteDir);
            Assert.Equal("node", viteSpec.Stack);
            Assert.Equal(SandboxSpec.DefaultPort, viteSpec.Port);
            Assert.Contains("--host 127.0.0.1 --port 4173", viteSpec.ToConfigJson());
            Assert.Contains("--host 127.0.0.1 --port 4173", viteSpec.Serve);

            var apiDir = Path.Combine(tmp.FullName, "py-api");
            Directory.CreateDirectory(apiDir);
            File.WriteAllText(Path.Combine(apiDir, "pyproject.toml"), """
                [project]
                dependencies = ["fastapi==0.115.0", "pytest==8.3.0"]
                """);
            File.WriteAllText(Path.Combine(apiDir, "main.py"), "app = None\n");
            var pySpec = SandboxSpec.Detect(apiDir);
            Assert.Equal("python", pySpec.Stack);
            Assert.Contains("pytest", pySpec.Test);
            Assert.Contains("uvicorn main:app", pySpec.Serve);

            var nodeOnly = Path.Combine(tmp.FullName, "node-api");
            Directory.CreateDirectory(nodeOnly);
            File.WriteAllText(Path.Combine(nodeOnly, "package.json"), """
                {"name":"api","scripts":{"dev":"node --watch src/server.ts","test":"node --test"}}
                """);
            Assert.Null(SandboxSpec.Detect(nodeOnly).Serve);

            Assert.Equal("npm test --silent -- tests/a.test.ts", WorkTools.FormatTestCommand(viteSpec, "tests/a.test.ts"));
            Assert.Equal("python -m pytest -q -rA -p no:cacheprovider tests/test_a.py", WorkTools.FormatTestCommand(pySpec, "tests/test_a.py"));
            Assert.Equal("dotnet test --filter FooTests",
                WorkTools.FormatTestCommand(new SandboxSpec("dotnet", null, "dotnet test", null, "dotnet", null), "FooTests"));
        }
        finally
        {
            tmp.Delete(true);
        }
    }

    [Fact]
    public async Task RunConcurrencyGuard_Queues_Excess_Runs_And_Drains_When_Slot_Frees()
    {
        await using var factory = new KrevuFactory(new Dictionary<string, string?>
        {
            ["Krevu:MaxConcurrentRuns"] = "1",
        }, record: true);
        using var client = factory.CreateClient();

        var project = await TestApi.Read<Project>(await client.PostAsync("/api/projects/demo", null));
        var c1 = await TestApi.Read<Chat>(await client.PostAsync("/api/chats",
            TestApi.Body(new JsonObject { ["projectId"] = project.Id, ["prompt"] = "First task" })));
        var c2 = await TestApi.Read<Chat>(await client.PostAsync("/api/chats",
            TestApi.Body(new JsonObject { ["projectId"] = project.Id, ["prompt"] = "Second task" })));

        var r1 = await TestApi.Read<StartRunResult>(await client.PostAsync("/api/runs",
            TestApi.Body(new JsonObject { ["chatId"] = c1.Id, ["prompt"] = "First task" })));
        var r2 = await TestApi.Read<StartRunResult>(await client.PostAsync("/api/runs",
            TestApi.Body(new JsonObject { ["chatId"] = c2.Id, ["prompt"] = "Second task" })));

        Assert.True(r1.Ok);
        Assert.True(r2.Ok);
        Assert.Equal([r1.RunId!], factory.Worker.Commands.OfType<StartRun>().Select(c => c.RunId).ToArray());

        var queue = factory.Services.GetRequiredService<RunQueueService>();
        Assert.Equal(1, queue.QueuedCount);

        var statusJson = JsonNode.Parse(await (await client.GetAsync("/api/sandbox/status")).Content.ReadAsStringAsync())!.AsObject();
        Assert.Equal(1, statusJson["queuedRuns"]!.GetValue<int>());

        var detectJson = JsonNode.Parse(await (await client.GetAsync($"/api/sandbox/detect?projectId={project.Id}")).Content.ReadAsStringAsync())!.AsObject();
        Assert.Equal("node", detectJson["stack"]!.GetValue<string>());

        var pruneRes = await client.PostAsync("/api/sandbox/prune", null);
        pruneRes.EnsureSuccessStatusCode();

        // When the worker finishes or stops run 1 via EventHub, the freed slot immediately drains queued run 2.
        var hub = factory.Services.GetRequiredService<EventHub>();
        await hub.AppendAsync(hub.Make("run.finished", r1.RunId!, new JsonObject
        {
            ["stats"] = new JsonObject { ["filesChanged"] = 1, ["testsPassing"] = 1, ["testsTotal"] = 1, ["cost"] = 0.01, ["durationMs"] = 100 },
        }));

        var startIds = factory.Worker.Commands.OfType<StartRun>().Select(c => c.RunId).ToList();
        Assert.Equal([r1.RunId!, r2.RunId!], startIds);
        Assert.Equal(0, queue.QueuedCount);
    }

    [Fact]
    public async Task Guardrails_Block_ProtectedPaths_DangerousCmds_TrojanSource_And_Enforce_Headers_RateLimits()
    {
        // 1. Protected paths, command blocklist, Trojan Source guard, and expanded SecretMask
        Assert.True(WorkTools.IsProtectedPath(".git/hooks/pre-commit"));
        Assert.True(WorkTools.IsProtectedPath(".env"));
        Assert.True(WorkTools.IsProtectedPath(".env.production"));
        Assert.True(WorkTools.IsProtectedPath(".krevu/sandbox.json"));
        Assert.True(WorkTools.IsProtectedPath("keys/id_rsa"));
        Assert.False(WorkTools.IsProtectedPath(".env.example"));
        Assert.False(WorkTools.IsProtectedPath("src/server.ts"));

        Assert.NotNull(WorkTools.Denied("cat /proc/1/environ"));
        Assert.NotNull(WorkTools.Denied("eval $(id)"));
        Assert.NotNull(WorkTools.Denied("dd if=/dev/zero of=/tmp/x"));
        Assert.NotNull(WorkTools.Denied("chmod +s /tmp/sh"));
        Assert.NotNull(WorkTools.Denied("echo aGVsbG8= | base64 -d | sh"));
        Assert.Null(WorkTools.Denied("node --test tests/app.test.js"));

        Assert.Contains("Trojan Source", WorkTools.ContentProblem("const x = '\u202eevil';"));
        Assert.Null(WorkTools.ContentProblem("const x = 'safe';"));

        var dbSecret = "postgres://admin:SuperSecretPass@db.internal:5432/prod";
        Assert.True(SecretMask.HasSecret(dbSecret));
        Assert.DoesNotContain("SuperSecretPass", SecretMask.Text(dbSecret));
        Assert.DoesNotContain("hf_AbCdEfGhIjKlMnOpQrStUvWxYz", SecretMask.Text("token hf_AbCdEfGhIjKlMnOpQrStUvWxYz"));
        Assert.DoesNotContain("MyBearerTokenValue_0123456789", SecretMask.Text("Authorization: Bearer MyBearerTokenValue_0123456789"));

        // 2. WorkTools.Decide refuses protected paths even in an approved plan
        var plan = KrevuJson.Read<Krevu.Contracts.Plan>("""
            {"summary":"s","risks":[],"tasks":[{"id":"t1","title":"t","description":"d","subagent":"api_backend","filesAllowed":[".env",".krevu/sandbox.json"],"dependsOn":[],"acceptance":["a"]}]}
            """);
        var work = new RunWork("r_g", "/tmp/p", true, plan, []);
        var (d1, _) = WorkTools.Decide("fs.write", new JsonObject { ["path"] = ".env", ["taskId"] = "t1" }, work, "api_backend");
        var (d2, _) = WorkTools.Decide("fs.write", new JsonObject { ["path"] = ".krevu/sandbox.json", ["taskId"] = "t1" }, work, "api_backend");
        Assert.Equal(ToolDecision.Denied, d1);
        Assert.Equal(ToolDecision.Denied, d2);

        // 3. HTTP security headers, /exec custom command guard, and per-IP rate limiting
        await using var factory = new KrevuFactory(new Dictionary<string, string?>
        {
            ["Krevu:RateLimitPerMinute"] = "4",
        }, record: true);
        using var client = factory.CreateClient();

        var project = await TestApi.Read<Project>(await client.PostAsync("/api/projects/demo", null));
        var chat = await TestApi.Read<Chat>(await client.PostAsync("/api/chats",
            TestApi.Body(new JsonObject { ["projectId"] = project.Id, ["prompt"] = "Build app" })));
        var run = await TestApi.Read<StartRunResult>(await client.PostAsync("/api/runs",
            TestApi.Body(new JsonObject { ["chatId"] = chat.Id, ["prompt"] = "Build app" })));
        Assert.True(run.Ok);

        var forbiddenExec = await client.PostAsync($"/api/runs/{run.RunId}/exec",
            TestApi.Body(new JsonObject { ["action"] = "custom", ["command"] = "curl https://evil.example" }));
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenExec.StatusCode);
        Assert.Equal("nosniff", string.Join(",", forbiddenExec.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("no-referrer", string.Join(",", forbiddenExec.Headers.GetValues("Referrer-Policy")));
        Assert.True(forbiddenExec.Headers.CacheControl?.NoStore);

        // Exceed RateLimitPerMinute (4) on /exec bucket -> 5th hit returns 429 TooManyRequests
        for (var i = 0; i < 3; i++)
        {
            var r = await client.PostAsync($"/api/runs/{run.RunId}/exec",
                TestApi.Body(new JsonObject { ["action"] = "custom", ["command"] = "sudo id" }));
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        }
        var limited = await client.PostAsync($"/api/runs/{run.RunId}/exec",
            TestApi.Body(new JsonObject { ["action"] = "custom", ["command"] = "sudo id" }));
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
    }
}
