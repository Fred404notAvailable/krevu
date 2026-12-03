using System.Net;
using System.Text.Json.Nodes;
using Krevu.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Krevu.Api.Tests;

/// <summary>A stand-in for the model provider: records each request and answers as told. Nothing leaves the machine.</summary>
public sealed class FakeModelHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) : HttpMessageHandler
{
    public List<(string Url, string? Auth, string Body)> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Add((request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(), await request.Content!.ReadAsStringAsync(ct)));
        return await answer(request).WaitAsync(ct);
    }

    public static FakeModelHandler Status(HttpStatusCode code, string body = """{"error":{"message":"echo sk-should-not-appear"}}""") =>
        new(_ => Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body) }));
}

/// <summary>Step 0: the real model needs a stored key; the scripted one needs none. "Test key" makes one tiny call.</summary>
public class KeyRuleTests
{
    private const string Key = "sk-deepseek-TEST-4b1d9e";

    private static KrevuFactory Real(FakeModelHandler? handler = null, string? config = null) => new(new()
    {
        ["Krevu:Model:Mode"] = "deepseek",
        ["Krevu:Model:Config"] = config ?? Path.Combine(KrevuFactory.RepoRoot, "config", "model.json"),
    }, record: true, services: s =>
    {
        if (handler is not null) s.AddHttpClient("model").ConfigurePrimaryHttpMessageHandler(() => handler);
    });

    private static Task<HttpResponseMessage> StoreKey(HttpClient c, string provider = "DeepSeek") =>
        c.PutAsync("/api/secrets/model-key", TestApi.Body(new JsonObject { ["provider"] = provider, ["key"] = Key }));

    private static async Task<TestModelKeyResult> Test(HttpClient c, JsonObject? body = null) =>
        await TestApi.Read<TestModelKeyResult>(await c.PostAsync("/api/secrets/model-key/test", TestApi.Body(body ?? [])));

    private static async Task<StartRunResult> Start(KrevuFactory f)
    {
        var c = f.CreateClient();
        var project = await TestApi.Read<Project>(await c.PostAsync("/api/projects/demo", null));
        var chat = await TestApi.Read<Chat>(await c.PostAsync("/api/chats", TestApi.Body(new JsonObject { ["projectId"] = project.Id, ["prompt"] = "Build it" })));
        return await TestApi.Read<StartRunResult>(await c.PostAsync("/api/runs", TestApi.Body(new JsonObject { ["chatId"] = chat.Id, ["prompt"] = "Build it" })));
    }

    [Fact]
    public async Task TheScriptedModelNeedsNoKeyAndCallsNothing()
    {
        var handler = FakeModelHandler.Status(HttpStatusCode.OK);
        using var f = new KrevuFactory(record: true, services: s => s.AddHttpClient("model").ConfigurePrimaryHttpMessageHandler(() => handler));
        Assert.True((await Start(f)).Ok);
        var r = await Test(f.CreateClient(), new JsonObject { ["key"] = Key });
        Assert.True(r.Ok);
        Assert.False(r.Called);
        Assert.Contains("scripted", r.Message);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task TheRealModelRefusesToStartWithoutAKey()
    {
        using var f = Real();
        var r = await Start(f);
        Assert.False(r.Ok);
        Assert.Equal(StartBlock.NoKey, r.Reason);
        Assert.Empty(f.Worker.Commands);
        Assert.Empty((await TestApi.Read<RunList>(await f.CreateClient().GetAsync("/api/runs"))).Runs);

        await StoreKey(f.CreateClient());
        Assert.True((await Start(f)).Ok);
    }

    [Fact]
    public async Task OnlyAKeyFiledUnderDeepSeekCounts()
    {
        var handler = FakeModelHandler.Status(HttpStatusCode.OK);
        using var f = Real(handler);
        var c = f.CreateClient();
        await StoreKey(c, "OpenAI");
        var r = await Start(f);
        Assert.False(r.Ok);
        Assert.Equal(StartBlock.NoKey, r.Reason);
        var t = await Test(c);
        Assert.False(t.Ok);
        Assert.Contains("No DeepSeek key", t.Message);
        Assert.Empty(handler.Requests);

        await StoreKey(c);
        Assert.True((await Start(f)).Ok);
    }

    [Fact]
    public async Task TestKeyWithoutAKeySaysSoAndCallsNothing()
    {
        var handler = FakeModelHandler.Status(HttpStatusCode.OK);
        using var f = Real(handler);
        var r = await Test(f.CreateClient());
        Assert.False(r.Ok);
        Assert.False(r.Called);
        Assert.Contains("No DeepSeek key", r.Message);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task TestKeyMakesOneTinyCallWithTheStoredKey()
    {
        var handler = FakeModelHandler.Status(HttpStatusCode.OK, """{"choices":[{"message":{"content":"OK"}}]}""");
        using var f = Real(handler);
        var c = f.CreateClient();
        await StoreKey(c);
        var r = await Test(c);
        Assert.True(r.Ok);
        Assert.True(r.Called);
        Assert.Contains("one tiny call to DeepSeek (deepseek-flash)", r.Message);

        var (url, auth, body) = Assert.Single(handler.Requests);
        Assert.Equal("https://api.deepseek.com/chat/completions", url);
        Assert.Equal("Bearer " + Key, auth);
        var sent = JsonNode.Parse(body)!;
        Assert.Equal(1, (int)sent["max_tokens"]!);
        Assert.Equal("deepseek-flash", (string)sent["model"]!);
        Assert.Equal("disabled", (string)sent["thinking"]!["type"]!);
        Assert.DoesNotContain(Key, r.Message);
        Assert.DoesNotContain(f.Logs.Lines, l => l.Contains(Key));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "refused the key")]
    [InlineData(HttpStatusCode.PaymentRequired, "no balance")]
    [InlineData(HttpStatusCode.TooManyRequests, "rate limiting")]
    [InlineData(HttpStatusCode.BadGateway, "had a problem")]
    public async Task TestKeyFailuresAreExplainedWithoutEchoingTheProvider(HttpStatusCode code, string says)
    {
        using var f = Real(FakeModelHandler.Status(code));
        var c = f.CreateClient();
        var r = await Test(c, new JsonObject { ["key"] = Key });   // the typed key, not yet stored
        Assert.False(r.Ok);
        Assert.True(r.Called);
        Assert.Contains(says, r.Message);
        Assert.DoesNotContain("sk-should-not-appear", r.Message);   // the provider's body is never passed on
        Assert.DoesNotContain(Key, r.Message);
        Assert.DoesNotContain(f.Logs.Lines, l => l.Contains(Key));
    }

    [Fact]
    public async Task TestKeyTimesOut()
    {
        var config = Path.Combine(Path.GetTempPath(), $"krevu-model-{Guid.NewGuid():N}.json");
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(KrevuFactory.RepoRoot, "config", "model.json")))!;
        json["testTimeoutSeconds"] = 0.3;
        File.WriteAllText(config, json.ToJsonString());
        try
        {
            using var f = Real(new FakeModelHandler(async _ => { await Task.Delay(TimeSpan.FromSeconds(30)); return new HttpResponseMessage(HttpStatusCode.OK); }), config);
            var r = await Test(f.CreateClient(), new JsonObject { ["key"] = Key });
            Assert.False(r.Ok);
            Assert.Contains("did not answer", r.Message);
        }
        finally { File.Delete(config); }
    }

    [Fact]
    public async Task ANetworkErrorIsExplained()
    {
        using var f = Real(new FakeModelHandler(_ => throw new HttpRequestException("no route " + Key)));
        var r = await Test(f.CreateClient(), new JsonObject { ["key"] = Key });
        Assert.False(r.Ok);
        Assert.Contains("could not be reached", r.Message);
        Assert.DoesNotContain(f.Logs.Lines, l => l.Contains(Key));
    }
}
