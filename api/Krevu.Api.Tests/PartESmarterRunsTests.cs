using System.Net;
using System.Text.Json.Nodes;
using Krevu.Api.Data;
using Krevu.Api.Sandbox;
using Krevu.Api.Services;
using Krevu.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Krevu.Api.Tests;

[Collection("ProcessEnvironment")]
public sealed class PartESmarterRunsTests
{
    [Fact]
    public async Task ExistingProjectMap_ReadOnlySearch_And_SaveToNotesWorkThroughApi()
    {
        using var f = new KrevuFactory(record: true);
        var c = f.CreateClient();
        var folder = Path.Combine(f.DataDir, "work", "e1-map-proj");
        Directory.CreateDirectory(Path.Combine(folder, "src"));
        await File.WriteAllTextAsync(Path.Combine(folder, "src", "server.ts"), "export const greeting = 'hello krevu';\n");
        await File.WriteAllTextAsync(Path.Combine(folder, ".env"), "TOP_SECRET=do-not-search-sk-secretvalue1234567890abcd\n");

        var proj = await TestApi.Read<Project>(await c.PostAsync("/api/projects", TestApi.Body(new JsonObject { ["folder"] = folder })));
        var chat = await TestApi.Read<Chat>(await c.PostAsync("/api/chats", TestApi.Body(new JsonObject { ["projectId"] = proj.Id, ["prompt"] = "Map project" })));
        var start = await TestApi.Read<StartRunResult>(await c.PostAsync("/api/runs", TestApi.Body(new JsonObject { ["chatId"] = chat.Id, ["prompt"] = "Map project", ["testFirst"] = true })));
        Assert.True(start.Ok);
        var runId = start.RunId!;

        // 1. StartRun command forwards testFirst option cleanly.
        var startCmd = Assert.IsType<StartRun>(f.Worker.Commands.Last());
        Assert.True(startCmd.Settings.TestFirst);

        // 2. ReadOnlyTools.SearchText finds code and ignores .env secrets.
        var searchRes = ReadOnlyTools.SearchText(folder, "hello krevu");
        Assert.NotNull(searchRes.Result);
        Assert.Contains("src/server.ts", searchRes.Result!.ToJsonString());
        var secretSearch = ReadOnlyTools.SearchText(folder, "TOP_SECRET");
        Assert.Empty(secretSearch.Result!["matches"]!.AsArray());

        // 3. Internal project-map saves capped markdown, exposed read-only, and saved to KREVU.md on explicit user post.
        f.Service<Krevu.Api.Worker.WorkerLink>().UseTokenForTest("tok_e1");
        using var reqMap = new HttpRequestMessage(HttpMethod.Post, $"/internal/runs/{runId}/project-map");
        reqMap.Headers.Add("Authorization", "Bearer tok_e1");
        reqMap.Content = TestApi.Body(new JsonObject { ["markdown"] = "# Mapped\nUses `sk-secretvalue1234567890abcdef`" });
        Assert.Equal(HttpStatusCode.OK, (await c.SendAsync(reqMap)).StatusCode);

        var gotMap = JsonNode.Parse(await (await c.GetAsync($"/api/runs/{runId}/project-map")).Content.ReadAsStringAsync())!;
        Assert.True((bool)gotMap["exists"]!);
        Assert.DoesNotContain("sk-secretvalue1234567890abcdef", (string)gotMap["content"]!);

        var saveRes = await c.PostAsync($"/api/runs/{runId}/project-map/save-notes", null);
        Assert.Equal(HttpStatusCode.OK, saveRes.StatusCode);
        Assert.True(File.Exists(Path.Combine(folder, "KREVU.md")));
    }

    [Fact]
    public void LicencePolicy_FlagsCopyleftAndUnknownOnly_AllowsPermissive()
    {
        using var f = new KrevuFactory();
        var policy = f.Services.GetRequiredService<LicencePolicy>();
        Assert.Equal(LicencePolicy.Verdict.Allowed, policy.Classify("MIT"));
        Assert.Equal(LicencePolicy.Verdict.Allowed, policy.Classify("(MIT OR Apache-2.0)"));
        Assert.Equal(LicencePolicy.Verdict.Copyleft, policy.Classify("GPL-3.0-only"));
        Assert.Equal(LicencePolicy.Verdict.Copyleft, policy.Classify("AGPL-3.0"));
        Assert.Equal(LicencePolicy.Verdict.Unknown, policy.Classify("CUSTOM-PROPRIETARY"));
        Assert.Equal(LicencePolicy.Verdict.Unknown, policy.Classify(null));

        var raw = new JsonObject
        {
            ["semgrep"] = null,
            ["gitleaks"] = new JsonArray(),
            ["osv"] = null,
            ["licences"] = new JsonArray
            {
                new JsonObject { ["package"] = "express", ["version"] = "4.21.0", ["license"] = "MIT", ["file"] = "node_modules/express/package.json" },
                new JsonObject { ["package"] = "gpl-pkg", ["version"] = "1.0.0", ["license"] = "GPL-3.0", ["file"] = "node_modules/gpl-pkg/package.json" },
                new JsonObject { ["package"] = "mystery", ["version"] = "0.1.0", ["license"] = "UNKNOWN", ["file"] = "package.json" },
            },
            ["notRun"] = new JsonObject(),
        };
        var normalized = SecurityScan.Normalise(raw, ["package.json"], policy);
        Assert.Equal(2, normalized.Findings.Count);
        Assert.Contains(normalized.Findings, f => f.Rule == "licence/copyleft" && f.Message.Contains("gpl-pkg"));
        Assert.Contains(normalized.Findings, f => f.Rule == "licence/unknown" && f.Message.Contains("mystery"));
    }
}
