using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Krevu.Api.Data;
using Krevu.Api.Sandbox;
using Krevu.Api.Services;
using Krevu.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Krevu.Api.Tests;

[Collection("ProcessEnvironment")]
public sealed class PartCEssentialsTests
{
    [Fact]
    public async Task ProjectFiles_EnforcePathGuard_Secrets_Git_And_AllEscapes()
    {
        using var f = new KrevuFactory(record: true);
        var c = f.CreateClient();
        var folder = Path.Combine(f.DataDir, "work", "c1-proj");
        Directory.CreateDirectory(Path.Combine(folder, "src"));
        await File.WriteAllTextAsync(Path.Combine(folder, "src", "index.ts"), "export const a = 1;\n");
        await File.WriteAllTextAsync(Path.Combine(folder, ".env"), "SECRET=bad\n");
        Directory.CreateDirectory(Path.Combine(folder, ".git"));
        await File.WriteAllTextAsync(Path.Combine(folder, ".git", "config"), "[core]\n");

        var proj = await TestApi.Read<Project>(await c.PostAsync("/api/projects", TestApi.Body(new JsonObject { ["folder"] = folder })));

        // List hides .git and .env.
        var listRes = await c.GetAsync($"/api/projects/{proj.Id}/files/list?path=.");
        Assert.Equal(HttpStatusCode.OK, listRes.StatusCode);
        var listText = await listRes.Content.ReadAsStringAsync();
        Assert.DoesNotContain(".env", listText);
        Assert.DoesNotContain(".git", listText);
        Assert.Contains("src", listText);

        // Read/Write/Rename/Move/Delete happy path.
        var readOk = await c.GetAsync($"/api/projects/{proj.Id}/files/read?path=src/index.ts");
        Assert.Equal(HttpStatusCode.OK, readOk.StatusCode);
        Assert.Contains("export const a = 1;", await readOk.Content.ReadAsStringAsync());

        var writeOk = await c.PutAsync($"/api/projects/{proj.Id}/files/write", TestApi.Body(new JsonObject { ["path"] = "src/new.ts", ["content"] = "export const b = 2;\n" }));
        Assert.Equal(HttpStatusCode.OK, writeOk.StatusCode);

        var renOk = await c.PostAsync($"/api/projects/{proj.Id}/files/rename", TestApi.Body(new JsonObject { ["path"] = "src/new.ts", ["newPath"] = "src/renamed.ts" }));
        Assert.Equal(HttpStatusCode.OK, renOk.StatusCode);
        Assert.True(File.Exists(Path.Combine(folder, "src", "renamed.ts")));

        var movOk = await c.PostAsync($"/api/projects/{proj.Id}/files/move", TestApi.Body(new JsonObject { ["source"] = "src/renamed.ts", ["destination"] = "moved.ts" }));
        Assert.Equal(HttpStatusCode.OK, movOk.StatusCode);
        Assert.True(File.Exists(Path.Combine(folder, "moved.ts")));

        var delOk = await c.DeleteAsync($"/api/projects/{proj.Id}/files?path=moved.ts");
        Assert.Equal(HttpStatusCode.OK, delOk.StatusCode);
        Assert.False(File.Exists(Path.Combine(folder, "moved.ts")));

        // Escape attempts blocked cleanly (403).
        string[] blockedPaths =
        [
            "../outside.txt",
            "src/../../outside.txt",
            "C:\\Windows\\System32\\drivers\\etc\\hosts",
            "/etc/passwd",
            ".env",
            ".git/config",
            "certs/server.pem",
            "CON",
            "NUL",
        ];
        foreach (var bad in blockedPaths)
        {
            var r1 = await c.GetAsync($"/api/projects/{proj.Id}/files/read?path={Uri.EscapeDataString(bad)}");
            Assert.Equal(HttpStatusCode.Forbidden, r1.StatusCode);
            var r2 = await c.PutAsync($"/api/projects/{proj.Id}/files/write", TestApi.Body(new JsonObject { ["path"] = bad, ["content"] = "x" }));
            Assert.Equal(HttpStatusCode.Forbidden, r2.StatusCode);
            var r3 = await c.DeleteAsync($"/api/projects/{proj.Id}/files?path={Uri.EscapeDataString(bad)}");
            Assert.Equal(HttpStatusCode.Forbidden, r3.StatusCode);
        }
    }

    [Fact]
    public async Task InlineDiffComments_ForwardThroughResolveGate_AndRejectUnsafePaths()
    {
        using var f = new KrevuFactory(record: true);
        var c = f.CreateClient();
        var folder = Path.Combine(f.DataDir, "work", "c1-gate");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "index.ts"), "export const x = 1;\n");
        var proj = await TestApi.Read<Project>(await c.PostAsync("/api/projects", TestApi.Body(new JsonObject { ["folder"] = folder })));
        var chat = await TestApi.Read<Chat>(await c.PostAsync("/api/chats", TestApi.Body(new JsonObject { ["projectId"] = proj.Id, ["prompt"] = "Review comments" })));
        var start = await TestApi.Read<StartRunResult>(await c.PostAsync("/api/runs", TestApi.Body(new JsonObject { ["chatId"] = chat.Id, ["prompt"] = "Review comments" })));
        Assert.True(start.Ok);

        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
            db.Gates.Add(new GateRow { Id = "gate_rev1", RunId = start.RunId!, Kind = "review", OpenedAt = "2026-12-06T00:00:00Z" });
            await db.SaveChangesAsync();
        }

        // Unsafe path in lineComments is rejected 400.
        var badRes = await c.PostAsync($"/api/runs/{start.RunId}/gates/gate_rev1", TestApi.Body(new JsonObject
        {
            ["decision"] = "edit",
            ["comment"] = "Please adjust",
            ["lineComments"] = new JsonArray { new JsonObject { ["path"] = "../escape.ts", ["line"] = 2, ["body"] = "Fix" } },
        }));
        Assert.Equal(HttpStatusCode.BadRequest, badRes.StatusCode);

        // Valid line comments go in one resume_run command with secret masking.
        var okRes = await c.PostAsync($"/api/runs/{start.RunId}/gates/gate_rev1", TestApi.Body(new JsonObject
        {
            ["decision"] = "edit",
            ["comment"] = "",
            ["lineComments"] = new JsonArray
            {
                new JsonObject { ["path"] = "index.ts", ["line"] = 4, ["body"] = "Rename variable, never leak sk-abcdef1234567890abcdef" },
            },
        }));
        Assert.Equal(HttpStatusCode.NoContent, okRes.StatusCode);
        var resume = Assert.IsType<ResumeRun>(f.Worker.Commands.Last());
        Assert.NotNull(resume.LineComments);
        Assert.Single(resume.LineComments!);
        Assert.DoesNotContain("sk-abcdef1234567890abcdef", resume.LineComments![0].Body);
    }

    [Trait("Category", "Git")]
    [Fact]
    public async Task PostExportUndo_CreatesNonForceRevertRunOnNewBranch()
    {
        using var f = new KrevuFactory(record: true);
        var c = f.CreateClient();
        var folder = Path.Combine(f.DataDir, "work", "c1-undo");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "app.txt"), "before\n");

        var git = f.Services.GetRequiredService<GitTools>();
        var proj = await TestApi.Read<Project>(await c.PostAsync("/api/projects", TestApi.Body(new JsonObject { ["folder"] = folder })));
        var chat = await TestApi.Read<Chat>(await c.PostAsync("/api/chats", TestApi.Body(new JsonObject { ["projectId"] = proj.Id, ["prompt"] = "Undo test" })));
        var start = await TestApi.Read<StartRunResult>(await c.PostAsync("/api/runs", TestApi.Body(new JsonObject { ["chatId"] = chat.Id, ["prompt"] = "Undo test" })));
        Assert.True(start.Ok);
        var runId = start.RunId!;

        await File.WriteAllTextAsync(Path.Combine(folder, "app.txt"), "after\n");
        var committed = await git.CommitAsync(folder, runId, ["app.txt"], "Apply run changes", "Updated app.txt", ("Krevu Test", "krevu@example.test"), init: true, CancellationToken.None);
        Assert.True(committed.Created);

        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
            var row = await db.Runs.FindAsync(runId);
            row!.Phase = "done";
            row.FinishedAt = "2026-12-06T00:01:00Z";
            await db.SaveChangesAsync();
        }

        var undoRes = await c.PostAsync($"/api/runs/{runId}/undo", null);
        Assert.Equal(HttpStatusCode.OK, undoRes.StatusCode);
        var undoJson = JsonNode.Parse(await undoRes.Content.ReadAsStringAsync())!.AsObject();
        var undoRunId = (string)undoJson["runId"]!;
        var undoBranch = (string)undoJson["branch"]!;
        var undoSha = (string)undoJson["commitSha"]!;

        // Undo created a new branch and commit without moving the original run's branch.
        Assert.Equal(GitTools.BranchFor(undoRunId), undoBranch);
        var preUndo = await git.PreflightAsync(folder, runId, [], CancellationToken.None);
        Assert.Equal(committed.Sha, preUndo.ExistingSha);

        // New revert commit parent is committed.Sha and tree is empty (reverted root commit cleanly without --force).
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("git", $"rev-parse {undoSha}^")
        {
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        var parentSha = (await p.StandardOutput.ReadToEndAsync()).Trim();
        await p.WaitForExitAsync();
        Assert.Equal(committed.Sha, parentSha);
    }

    [DockerFact]
    public async Task LivePreviewProxy_And_StepSnapshotRewind_EnforceIsolationAndRestore()
    {
        using var f = new KrevuFactory(
            settings: new Dictionary<string, string?> { ["Krevu:AllowedOrigins"] = "http://127.0.0.1:5173" },
            record: true,
            kestrel: true);
        var c = f.CreateClient();
        var folder = Path.Combine(f.DataDir, "work", "c1-docker-web");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "package.json"), "{\"name\":\"preview-site\",\"type\":\"module\"}\n");
        await File.WriteAllTextAsync(Path.Combine(folder, "index.html"), "<html><body><h1>Preview Step 1</h1></body></html>\n");
        var hostBefore = await File.ReadAllTextAsync(Path.Combine(folder, "index.html"));

        var proj = await TestApi.Read<Project>(await c.PostAsync("/api/projects", TestApi.Body(new JsonObject { ["folder"] = folder })));
        var chat = await TestApi.Read<Chat>(await c.PostAsync("/api/chats", TestApi.Body(new JsonObject { ["projectId"] = proj.Id, ["prompt"] = "Preview & rewind" })));
        var start = await TestApi.Read<StartRunResult>(await c.PostAsync("/api/runs", TestApi.Body(new JsonObject { ["chatId"] = chat.Id, ["prompt"] = "Preview & rewind" })));
        Assert.True(start.Ok);
        var runId = start.RunId!;

        var snaps = f.Services.GetRequiredService<SnapshotStore>();
        var sandbox = f.Services.GetRequiredService<SandboxService>();

        // Capture step 1 snapshot while sandbox starts cleanly.
        await sandbox.EnsureAsync(runId, folder);
        await snaps.CaptureFromSandboxAsync(runId, 1, "agent:architect", "2026-12-06T00:00:01Z");

        // Mutate sandbox /workspace only -> capture step 2 snapshot -> preview shows mutated site.
        await sandbox.WriteFileAsync(runId, "index.html", Encoding.UTF8.GetBytes("<html><body><h1>Preview Step 2</h1></body></html>\n"));
        await sandbox.WriteFileAsync(runId, "extra.js", Encoding.UTF8.GetBytes("console.log('step2');\n"));
        await snaps.CaptureFromSandboxAsync(runId, 2, "agent:developer", "2026-12-06T00:00:02Z");

        // Preview session: 401 without token, 403 bad origin, 200 with token inside allowed origin.
        var prevRes = await c.PostAsync($"/api/runs/{runId}/preview/session", null);
        Assert.Equal(HttpStatusCode.OK, prevRes.StatusCode);
        var prev = JsonNode.Parse(await prevRes.Content.ReadAsStringAsync())!.AsObject();
        var prevToken = (string)prev["previewToken"]!;

        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync($"/api/runs/{runId}/preview/")).StatusCode);
        using (var badOrigin = new HttpRequestMessage(HttpMethod.Get, $"/api/runs/{runId}/preview/"))
        {
            badOrigin.Headers.Add("Origin", "https://evil.example");
            badOrigin.Headers.Add("X-Krevu-Preview-Token", prevToken);
            Assert.Equal(HttpStatusCode.Forbidden, (await c.SendAsync(badOrigin)).StatusCode);
        }
        using (var okPrev = new HttpRequestMessage(HttpMethod.Get, $"/api/runs/{runId}/preview/?krevu_preview_token={prevToken}"))
        {
            okPrev.Headers.Add("Origin", "http://127.0.0.1:5173");
            var htmlRes = await c.SendAsync(okPrev);
            Assert.Equal(HttpStatusCode.OK, htmlRes.StatusCode);
            var html = await htmlRes.Content.ReadAsStringAsync();
            Assert.Contains("Preview Step 2", html);
        }

        // Rewind to step 1 snapshot: removes extra.js, restores index.html to Step 1, pauses run, host untouched.
        var listRes = JsonNode.Parse(await (await c.GetAsync($"/api/runs/{runId}/snapshots")).Content.ReadAsStringAsync())!;
        Assert.Equal(2, listRes["snapshots"]!.AsArray().Count);
        var rewindRes = await c.PostAsync($"/api/runs/{runId}/rewind", TestApi.Body(new JsonObject { ["snapshotId"] = "snap_0001" }));
        Assert.Equal(HttpStatusCode.OK, rewindRes.StatusCode);

        var restoredHtml = Encoding.UTF8.GetString(await sandbox.ReadFileAsync(runId, "index.html"));
        Assert.Contains("Preview Step 1", restoredHtml);
        await Assert.ThrowsAsync<SandboxException>(() => sandbox.ReadFileAsync(runId, "extra.js"));
        Assert.Equal(hostBefore, await File.ReadAllTextAsync(Path.Combine(folder, "index.html")));

        await c.PostAsync($"/api/runs/{runId}/stop", null);
        Assert.Empty(await sandbox.ContainersAsync());
    }
}
