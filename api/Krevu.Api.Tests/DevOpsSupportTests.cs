using System.Net;
using System.Text.Json.Nodes;
using Krevu.Api.Logging;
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
}
