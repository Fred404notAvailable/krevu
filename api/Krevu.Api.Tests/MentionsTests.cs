using System.Net;
using System.Text.Json.Nodes;
using Krevu.Api.Data;
using Krevu.Api.Services;
using Krevu.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Krevu.Api.Tests;

public class MentionsTests
{
    [Fact]
    public async Task SearchSkipsSecretsBinariesBuildDirsAndSymlinkEscapesAndCapsResults()
    {
        using var f = new KrevuFactory(record: true);
        var c = f.CreateClient();
        var folder = Path.Combine(f.DataDir, "work", "mention-proj");
        var outside = Path.Combine(f.DataDir, "outside-secret");
        Directory.CreateDirectory(Path.Combine(folder, "src"));
        Directory.CreateDirectory(Path.Combine(folder, "node_modules", "pkg"));
        Directory.CreateDirectory(Path.Combine(folder, ".git"));
        Directory.CreateDirectory(outside);

        await File.WriteAllTextAsync(Path.Combine(folder, "src", "app.ts"), "export const app = 1;\n");
        await File.WriteAllTextAsync(Path.Combine(folder, "src", "utils.ts"), "export const u = 2;\n");
        await File.WriteAllTextAsync(Path.Combine(folder, ".env"), "SECRET=supersecretvalue\n");
        await File.WriteAllTextAsync(Path.Combine(folder, ".env.local"), "TOKEN=abc\n");
        await File.WriteAllTextAsync(Path.Combine(folder, "private.key"), "KEYDATA\n");
        await File.WriteAllTextAsync(Path.Combine(folder, "cert.pem"), "PEMDATA\n");
        await File.WriteAllTextAsync(Path.Combine(folder, "credentials.json"), "{\"pw\":\"123\"}\n");
        await File.WriteAllTextAsync(Path.Combine(folder, "node_modules", "pkg", "index.js"), "module.exports={};\n");
        await File.WriteAllTextAsync(Path.Combine(folder, ".git", "HEAD"), "ref: refs/heads/main\n");
        await File.WriteAllBytesAsync(Path.Combine(folder, "logo.png"), [0x89, 0x50, 0x4E, 0x47, 0x00]);
        await File.WriteAllTextAsync(Path.Combine(outside, "leak.txt"), "topsecret");
        try
        {
            File.CreateSymbolicLink(Path.Combine(folder, "escape-link.txt"), Path.Combine(outside, "leak.txt"));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        var proj = await TestApi.Read<Project>(await c.PostAsync("/api/projects", TestApi.Body(new JsonObject { ["folder"] = folder })));

        var search = await TestApi.Read<ProjectMentionList>(await c.GetAsync($"/api/projects/{proj.Id}/files?query="));
        var paths = search.Entries.Select(e => e.Path).ToList();
        Assert.Contains("src", paths);
        Assert.Contains("src/app.ts", paths);
        Assert.DoesNotContain(".env", paths);
        Assert.DoesNotContain(".env.local", paths);
        Assert.DoesNotContain("private.key", paths);
        Assert.DoesNotContain("cert.pem", paths);
        Assert.DoesNotContain("credentials.json", paths);
        Assert.DoesNotContain("logo.png", paths);
        Assert.DoesNotContain("escape-link.txt", paths);
        Assert.DoesNotContain(paths, p => p.Contains("node_modules") || p.Contains(".git"));

        // Never returns file content.
        var rawJson = await c.GetStringAsync($"/api/projects/{proj.Id}/files?query=app");
        Assert.DoesNotContain("export const app", rawJson);

        // Cap limit works.
        var capped = await TestApi.Read<ProjectMentionList>(await c.GetAsync($"/api/projects/{proj.Id}/files?query=&limit=1"));
        Assert.Single(capped.Entries);
        Assert.True(capped.Truncated);

        // Calling without ?query still returns ProjectFileList for IDE.
        var full = await TestApi.Read<ProjectFileList>(await c.GetAsync($"/api/projects/{proj.Id}/files"));
        Assert.Contains(full.Files, x => x.Path == "src/app.ts");
    }

    [Fact]
    public async Task RunStartStoresHashReferenceOnlyAndRefusesEscapesAndSecrets()
    {
        using var f = new KrevuFactory(record: true);
        var c = f.CreateClient();
        var folder = Path.Combine(f.DataDir, "work", "mention-run");
        var outside = Path.Combine(f.DataDir, "outside-secret2");
        Directory.CreateDirectory(Path.Combine(folder, "src"));
        Directory.CreateDirectory(outside);
        const string secretMarker = "UNIQUE_FILE_CONTENT_SHOULD_NOT_BE_STORED";
        await File.WriteAllTextAsync(Path.Combine(folder, "src", "server.ts"), $"// {secretMarker}\nexport const port = 3000;\n");
        await File.WriteAllTextAsync(Path.Combine(folder, ".env"), "API_KEY=secret\n");
        await File.WriteAllTextAsync(Path.Combine(outside, "secret.txt"), "outside");
        var linkCreated = false;
        try
        {
            File.CreateSymbolicLink(Path.Combine(folder, "bad-link.txt"), Path.Combine(outside, "secret.txt"));
            linkCreated = true;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        var proj = await TestApi.Read<Project>(await c.PostAsync("/api/projects", TestApi.Body(new JsonObject { ["folder"] = folder })));
        var chat = await TestApi.Read<Chat>(await c.PostAsync("/api/chats", TestApi.Body(new JsonObject { ["projectId"] = proj.Id, ["prompt"] = "Check @src/server.ts" })));

        // Escapes and secrets are refused with 403.
        foreach (var bad in linkCreated ? new[] { "../outside.txt", ".env", "bad-link.txt" } : new[] { "../outside.txt", ".env" })
        {
            var refused = await c.PostAsync("/api/runs", TestApi.Body(new JsonObject
            {
                ["chatId"] = chat.Id, ["prompt"] = $"Read @{bad}", ["mentions"] = new JsonArray(bad),
            }));
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }

        // Valid file + folder mention stores only path + kind + sha256 (no file content).
        var start = await TestApi.Read<StartRunResult>(await c.PostAsync("/api/runs", TestApi.Body(new JsonObject
        {
            ["chatId"] = chat.Id,
            ["prompt"] = "Update @src/server.ts and @src",
            ["mentions"] = new JsonArray("src/server.ts", "src"),
        })));
        Assert.True(start.Ok);

        using var scope = f.Services.CreateScope();
        var row = await scope.ServiceProvider.GetRequiredService<KrevuDb>().Runs.FindAsync(start.RunId);
        Assert.NotNull(row?.MentionsJson);
        Assert.DoesNotContain(secretMarker, row!.MentionsJson);
        Assert.Contains("sha256", row.MentionsJson);

        var eventsJson = await c.GetStringAsync($"/api/runs/{start.RunId}/events");
        Assert.DoesNotContain(secretMarker, eventsJson);

        // ToolPolicy also refuses fs.read on secret files or '..'.
        var policy = f.Service<ToolPolicy>();
        Assert.Equal(ToolDecision.Denied, policy.Decide("fs.read", new JsonObject { ["path"] = ".env" }, folder).Decision);
        Assert.Equal(ToolDecision.Denied, policy.Decide("fs.read", new JsonObject { ["path"] = "../outside.txt" }, folder).Decision);
    }
}
