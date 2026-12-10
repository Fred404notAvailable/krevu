using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Krevu.Contracts;

namespace Krevu.Api.Services;

/// <summary>The parts of config/model.json the API needs (docs/model.md).</summary>
/// <param name="Gateway">The gateway prompts pass through ("AICredits"), or null for the provider's own API.</param>
/// <param name="Images">The model takes image parts (Phase 7's optional look at screenshots). False unless the config says so.</param>
public sealed record ModelConfig(string Provider, string BaseUrl, string Model, string ThinkingParam, double TestTimeoutSeconds,
    string? Gateway = null, bool Images = false, double? InrPerUsd = null)
{
    public static ModelConfig Load(string path)
    {
        var j = JsonNode.Parse(File.ReadAllText(path))!;
        var rate = (double?)j["prices"]?["inrPerUsd"] ?? (double?)j["inrPerUsd"];
        return new ModelConfig(
            (string)j["provider"]!, ((string)j["baseUrl"]!).TrimEnd('/'), (string)j["model"]!,
            (string?)j["thinkingParam"] ?? "deepseek", (double?)j["testTimeoutSeconds"] ?? 20,
            (string?)j["gateway"] is { Length: > 0 } gw ? gw : null, (bool?)j["images"] ?? false,
            rate is > 0 ? rate : null);
    }
}

/// <summary>
/// "Test key": with the real model, one tiny call (max_tokens 1) to the provider.
/// With the scripted model nothing is called. The answer never holds the key or the
/// provider's response body, only what happened.
/// </summary>
public sealed class ModelKeyTest(KrevuOptions options, SettingsStore settings, IHttpClientFactory http, ILogger<ModelKeyTest> log)
{
    public async Task<TestModelKeyResult> RunAsync(TestModelKeyRequest req, CancellationToken ct)
    {
        if (!options.IsRealModel)
            return new TestModelKeyResult { Ok = true, Called = false, Message = "Krevu uses the scripted model, so keys are not needed and nothing was called." };

        var baseConfig = options.Model;
        var key = string.IsNullOrWhiteSpace(req.Key) ? await settings.ModelKeyForAsync(baseConfig.Provider, ct) : req.Key.Trim();
        var config = options.EffectiveModel(key);
        if (key is null)
            return new TestModelKeyResult { Ok = false, Called = false, Message = $"No {config.Provider} key is stored. Add one first." };

        var body = new JsonObject
        {
            ["model"] = config.Model,
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "Reply with OK." }),
            ["max_tokens"] = 1,
            ["stream"] = false,
        };
        if (config.ThinkingParam == "deepseek") body["thinking"] = new JsonObject { ["type"] = "disabled" };

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{config.BaseUrl}/chat/completions")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Headers.UserAgent.ParseAdd("Krevu-api/1");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(config.TestTimeoutSeconds));
        var said = $"one tiny call to {config.Provider} ({config.Model})";
        try
        {
            using var res = await http.CreateClient("model").SendAsync(request, timeout.Token);
            log.LogInformation("Key test: {Provider} answered {Status}", config.Provider, (int)res.StatusCode);
            return (int)res.StatusCode switch
            {
                >= 200 and < 300 => Result(true, $"Key works: {said} was answered."),
                401 or 403 => Result(false, $"{config.Provider} refused the key ({(int)res.StatusCode}). Check it and save it again."),
                402 => Result(false, $"The key is accepted but the {config.Provider} account has no balance (402)."),
                429 => Result(false, $"{config.Provider} is rate limiting this key (429). Try again in a minute."),
                >= 500 => Result(false, $"{config.Provider} had a problem ({(int)res.StatusCode}). Try again later."),
                _ => Result(false, $"{config.Provider} answered {(int)res.StatusCode} to {said}."),
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Result(false, $"{config.Provider} did not answer within {config.TestTimeoutSeconds:0} s.");
        }
        catch (HttpRequestException e)
        {
            log.LogWarning("Key test: {Provider} could not be reached ({Error})", config.Provider, e.HttpRequestError);
            return Result(false, $"{config.Provider} could not be reached. Check the network.");
        }
    }

    private static TestModelKeyResult Result(bool ok, string message) => new() { Ok = ok, Called = true, Message = message };
}
