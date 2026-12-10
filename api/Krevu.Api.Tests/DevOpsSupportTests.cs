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

    [Fact]
    public async Task MultiUser_Auth_Enforces_RBAC_Persists_Sessions_And_Protects_Last_Admin()
    {
        var dir = Path.Combine(Path.GetTempPath(), "krevu-rbac-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            string adminToken;
            string devId;
            string devToken;

            await using (var factory = new KrevuFactory(dataDir: dir))
            {
                using var anon = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
                {
                    HandleCookies = false,
                });

                // First signup becomes admin automatically
                var reg1 = await anon.PostAsync("/api/users/register", TestApi.Body(new JsonObject
                {
                    ["name"] = "Alice Admin",
                    ["email"] = "alice@krevu.local",
                    ["password"] = "StrongAdminPass1!",
                    ["remember"] = true,
                }));
                Assert.Equal(HttpStatusCode.Created, reg1.StatusCode);
                var j1 = JsonNode.Parse(await reg1.Content.ReadAsStringAsync())!.AsObject();
                Assert.Equal("admin", j1["user"]?["role"]?.GetValue<string>());
                adminToken = j1["token"]!.GetValue<string>();

                // Once any user exists, unauthenticated API calls return 401
                var unauthProjects = await anon.GetAsync("/api/projects");
                Assert.Equal(HttpStatusCode.Unauthorized, unauthProjects.StatusCode);

                // Second signup becomes developer
                var reg2 = await anon.PostAsync("/api/users/register", TestApi.Body(new JsonObject
                {
                    ["name"] = "Bob Dev",
                    ["email"] = "bob@krevu.local",
                    ["password"] = "StrongDevPass1!",
                    ["remember"] = true,
                }));
                Assert.Equal(HttpStatusCode.Created, reg2.StatusCode);
                var j2 = JsonNode.Parse(await reg2.Content.ReadAsStringAsync())!.AsObject();
                Assert.Equal("developer", j2["user"]?["role"]?.GetValue<string>());
                devId = j2["user"]!["userId"]!.GetValue<string>();
                devToken = j2["token"]!.GetValue<string>();

                using var devClient = factory.CreateClient();
                devClient.DefaultRequestHeaders.Authorization =
                    new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", devToken);

                // Developer can read sandbox status and create projects/chats/templates
                var sandboxStatus = await devClient.GetAsync("/api/sandbox/status");
                Assert.Equal(HttpStatusCode.OK, sandboxStatus.StatusCode);
                var devProject = await devClient.PostAsync("/api/projects/demo", null);
                Assert.Equal(HttpStatusCode.OK, devProject.StatusCode);

                // Developer is blocked (403 Forbidden) from admin-only endpoints
                Assert.Equal(HttpStatusCode.Forbidden, (await devClient.GetAsync("/api/users")).StatusCode);
                Assert.Equal(HttpStatusCode.Forbidden, (await devClient.GetAsync("/api/secrets/status")).StatusCode);
                Assert.Equal(HttpStatusCode.Forbidden, (await devClient.PostAsync("/api/sandbox/prune", null)).StatusCode);
                Assert.Equal(HttpStatusCode.Forbidden,
                    (await devClient.PutAsync("/api/settings", TestApi.Body(new JsonObject { ["costCapUsd"] = 5 }))).StatusCode);

                using var adminClient = factory.CreateClient();
                adminClient.DefaultRequestHeaders.Authorization =
                    new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", adminToken);

                // Last active admin cannot be demoted or disabled
                var adminId = j1["user"]!["userId"]!.GetValue<string>();
                var selfDemote = await adminClient.PatchAsync($"/api/users/{adminId}",
                    TestApi.Body(new JsonObject { ["role"] = "developer" }));
                Assert.Equal(HttpStatusCode.Conflict, selfDemote.StatusCode);

                // Admin changes developer -> viewer, which also invalidates existing dev sessions
                var demoteDev = await adminClient.PatchAsync($"/api/users/{devId}",
                    TestApi.Body(new JsonObject { ["role"] = "viewer" }));
                Assert.Equal(HttpStatusCode.OK, demoteDev.StatusCode);

                var staleDevSession = await devClient.GetAsync("/api/projects");
                Assert.Equal(HttpStatusCode.Unauthorized, staleDevSession.StatusCode);

                // Re-login as viewer: GET succeeds, mutations return 403 Forbidden
                var relogin = await anon.PostAsync("/api/users/login", TestApi.Body(new JsonObject
                {
                    ["email"] = "bob@krevu.local",
                    ["password"] = "StrongDevPass1!",
                    ["remember"] = true,
                }));
                Assert.Equal(HttpStatusCode.OK, relogin.StatusCode);
                var viewerToken = JsonNode.Parse(await relogin.Content.ReadAsStringAsync())!["token"]!.GetValue<string>();

                using var viewerClient = factory.CreateClient();
                viewerClient.DefaultRequestHeaders.Authorization =
                    new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", viewerToken);
                Assert.Equal(HttpStatusCode.OK, (await viewerClient.GetAsync("/api/projects")).StatusCode);
                Assert.Equal(HttpStatusCode.Forbidden, (await viewerClient.PostAsync("/api/projects/demo", null)).StatusCode);
            }

            // Persistent SQLite session survives server restart with same DataDir
            await using (var restarted = new KrevuFactory(dataDir: dir))
            {
                using var adminAfterRestart = restarted.CreateClient();
                adminAfterRestart.DefaultRequestHeaders.Authorization =
                    new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", adminToken);

                var me = await adminAfterRestart.GetAsync("/api/users/me");
                Assert.Equal(HttpStatusCode.OK, me.StatusCode);
                var meJson = JsonNode.Parse(await me.Content.ReadAsStringAsync())!.AsObject();
                Assert.Equal("alice@krevu.local", meJson["user"]?["email"]?.GetValue<string>());
                Assert.Equal("admin", meJson["user"]?["role"]?.GetValue<string>());
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void VaultSettings_Unpacks_Gzipped_Registry_And_Loads_Bundled_Runtime_Vault()
    {
        var dir = Path.Combine(Path.GetTempPath(), "krevu-vault-gz-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var srcRegistry = Path.Combine(KrevuFactory.RepoRoot, "krevu-vault-runtime", "registry.db");
            Assert.True(File.Exists(srcRegistry), "Expected krevu-vault-runtime/registry.db in repo root");

            var bundledSettings = VaultSettings.Load(
                Path.Combine(KrevuFactory.RepoRoot, "vault-tools", "devcrew.config.yaml"),
                Path.Combine(KrevuFactory.RepoRoot, "krevu-vault-runtime"));
            var bundledSkills = new ReadOnlyTools(bundledSettings).ListSelectedSkills(10);
            Assert.NotNull(bundledSkills.Result);
            Assert.True(bundledSkills.Result!["skills"]!.AsArray().Count > 0);

            // Verify .gz automatic unpack when registry.db is absent (fresh clone / container path)
            var gzTarget = Path.Combine(dir, "registry.db.gz");
            using (var input = File.OpenRead(Path.Combine(KrevuFactory.RepoRoot, "krevu-vault-runtime", "registry.db.gz")))
            using (var output = File.Create(gzTarget))
                input.CopyTo(output);

            var unpacked = VaultSettings.Load(
                Path.Combine(KrevuFactory.RepoRoot, "vault-tools", "devcrew.config.yaml"),
                dir);
            Assert.True(File.Exists(unpacked.RegistryPath));
            var skills = new ReadOnlyTools(unpacked).ListSelectedSkills(5);
            Assert.NotNull(skills.Result);
            Assert.True(skills.Result!["skills"]!.AsArray().Count > 0);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task SkLive_DeepSeek_Key_AutoRoutes_To_AICredits_Gateway()
    {
        var handler = FakeModelHandler.Status(HttpStatusCode.OK, """{"choices":[{"message":{"content":"OK"}}]}""");
        await using var factory = new KrevuFactory(new Dictionary<string, string?>
        {
            ["Krevu:Model:Mode"] = "deepseek",
        }, record: true, services: s => s.AddHttpClient("model").ConfigurePrimaryHttpMessageHandler(() => handler));

        var opts = factory.Service<KrevuOptions>();
        Assert.EndsWith("model.json", opts.ModelConfigPath);
        Assert.EndsWith("model.aicredits.json", opts.EffectiveModelConfigPath("sk-live-0000000000000000"));
        Assert.EndsWith("model.json", opts.EffectiveModelConfigPath("sk-direct-0000000000000000"));

        using var client = factory.CreateClient();
        var put = await client.PutAsync("/api/secrets/model-key",
            TestApi.Body(new JsonObject { ["provider"] = "DeepSeek", ["key"] = "sk-live-test-key-0123456789abcdef" }));
        put.EnsureSuccessStatusCode();

        var view = await TestApi.Read<Settings>(await client.GetAsync("/api/settings"));
        Assert.Equal("AICredits", view.ModelGateway);

        var testRes = await TestApi.Read<TestModelKeyResult>(await client.PostAsync("/api/secrets/model-key/test",
            TestApi.Body(new JsonObject { ["key"] = "sk-live-test-key-0123456789abcdef" })));
        Assert.True(testRes.Ok);
        Assert.Single(handler.Requests);
        Assert.Equal("https://aicredits.in/v1/chat/completions", handler.Requests[0].Url);
    }
}
