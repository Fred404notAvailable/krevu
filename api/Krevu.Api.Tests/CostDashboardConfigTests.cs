using System.Text.Json.Nodes;
using Krevu.Api.Services;
using Krevu.Contracts;

namespace Krevu.Api.Tests;

public sealed class CostDashboardConfigTests
{
    [Fact]
    public async Task OptionalInrRateAppearsInSettingsViewOnlyWhenConfiguredAndTraceMatchesCostRecords()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), "krevu-cost-cfg-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tmpDir);
        try
        {
            var cfgNoInr = Path.Combine(tmpDir, "no-inr.json");
            await File.WriteAllTextAsync(cfgNoInr, """{"provider":"DeepSeek","baseUrl":"https://api.deepseek.com","model":"deepseek-flash","prices":{"currency":"USD"}}""");
            Assert.Null(ModelConfig.Load(cfgNoInr).InrPerUsd);

            var cfgWithInr = Path.Combine(tmpDir, "with-inr.json");
            await File.WriteAllTextAsync(cfgWithInr, """{"provider":"DeepSeek","baseUrl":"https://api.deepseek.com","model":"deepseek-flash","prices":{"currency":"USD","inrPerUsd":86.5}}""");
            Assert.Equal(86.5, ModelConfig.Load(cfgWithInr).InrPerUsd);

            using var f = new KrevuFactory(new Dictionary<string, string?> { ["Krevu:Model:Config"] = cfgWithInr }, record: true);
            var c = f.CreateClient();
            var settings = await TestApi.Read<Settings>(await c.GetAsync("/api/settings"));
            Assert.Equal(86.5, settings.InrRate);

            // Create a legacy run (cost.updated without per-call split) and verify trace keeps total only.
            var (_, _, runId) = await TestApi.StartRun(f, "Legacy run cost test");
            var w = TestApi.Worker(f, f.ActAsWorker());
            await w.PostAsync("/internal/events", TestApi.Body(new JsonObject
            {
                ["contractVersion"] = Contract.Version,
                ["type"] = "cost.updated",
                ["runId"] = runId,
                ["at"] = "2026-12-06T00:00:01.000Z",
                ["origin"] = new JsonObject { ["node"] = "architect", ["step"] = 0, ["attempt"] = 1 },
                ["payload"] = new JsonObject { ["cost"] = 0.015, ["tokens"] = 4200, ["cap"] = 2.0, ["remaining"] = 1.985 },
            }));
            var trace = await TestApi.Read<RunTrace>(await c.GetAsync($"/api/runs/{runId}/trace"));
            Assert.Equal(0.015, trace.Totals.Cost);
            Assert.Equal(4200, trace.Totals.Tokens);
            Assert.Null(trace.Totals.InputTokens);
            Assert.Null(trace.Totals.CachedTokens);
            Assert.Null(trace.Totals.OutputTokens);
        }
        finally
        {
            Directory.Delete(tmpDir, recursive: true);
        }
    }
}
