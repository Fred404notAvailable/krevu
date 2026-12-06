using Krevu.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Krevu.Api.Tests;

/// <summary>Phase 7 Step A: Settings carries the gateway the real model's prompts pass through, from the active model config.</summary>
public class ProviderNoteTests
{
    private static string Config(string name) => Path.Combine(KrevuFactory.RepoRoot, "config", name);

    private static async Task<Settings> SettingsWith(string mode, string config)
    {
        using var f = new KrevuFactory(new() { ["Krevu:Model:Mode"] = mode, ["Krevu:Model:Config"] = Config(config) }, record: true);
        var c = f.CreateClient();
        var patched = await TestApi.Read<Settings>(await c.PatchAsync("/api/settings", TestApi.Body("""{"costCap": 1.5}""")));
        var got = await TestApi.Read<Settings>(await c.GetAsync("/api/settings"));
        Assert.Equal(got.ModelGateway, patched.ModelGateway);
        // Computed on every read, never stored: the saved settings row has no gateway.
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Krevu.Api.Data.KrevuDb>();
        Assert.All(db.Settings.ToList(), row => Assert.DoesNotContain("modelGateway", row.Json));
        return got;
    }

    [Fact]
    public async Task TheGatewayIsNamedForTheRealModelThroughAICredits() =>
        Assert.Equal("AICredits", (await SettingsWith("deepseek", "model.aicredits.json")).ModelGateway);

    [Fact]
    public async Task NothingForDeepSeeksOwnApi() =>
        Assert.Null((await SettingsWith("deepseek", "model.json")).ModelGateway);

    [Fact]
    public async Task NothingForTheScriptedModel() =>
        Assert.Null((await SettingsWith("scripted", "model.aicredits.json")).ModelGateway);
}
