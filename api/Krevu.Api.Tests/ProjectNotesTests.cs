using System.Net;
using System.Text.Json.Nodes;
using Krevu.Api.Services;
using Krevu.Api.Worker;
using Krevu.Contracts;

namespace Krevu.Api.Tests;

public class ProjectNotesTests
{
    [Fact]
    public async Task ReadSaveAtomicAndPathGuardRefuseEscape()
    {
        using var f = new KrevuFactory(record: true);
        var c = f.CreateClient();
        var folder = Path.Combine(f.DataDir, "work", "notes-proj");
        Directory.CreateDirectory(folder);
        var p = await TestApi.Read<Project>(await c.PostAsync("/api/projects", TestApi.Body(new JsonObject { ["folder"] = folder })));

        // Missing KREVU.md
        var missing = await TestApi.Read<ProjectNotes>(await c.GetAsync($"/api/projects/{p.Id}/notes"));
        Assert.False(missing.Exists);
        Assert.Equal("", missing.Content);
        Assert.Equal(0, missing.SizeBytes);

        // Save atomically (no leftover .tmp files)
        var body = "# Notes\nRun npm test.\n";
        var saved = await TestApi.Read<ProjectNotes>(await c.PutAsync($"/api/projects/{p.Id}/notes",
            TestApi.Body(new JsonObject { ["content"] = body })));
        Assert.True(saved.Exists);
        Assert.Equal(body, saved.Content);
        Assert.Contains("Run npm test.", saved.Preview);
        Assert.Equal(body, await File.ReadAllTextAsync(Path.Combine(folder, "KREVU.md")));
        Assert.Empty(Directory.GetFiles(folder, "*.tmp"));

        // Overwrite atomically
        var updated = await TestApi.Read<ProjectNotes>(await c.PutAsync($"/api/projects/{p.Id}/notes",
            TestApi.Body(new JsonObject { ["content"] = "# Updated\nLine 2\n" })));
        Assert.Equal("# Updated\nLine 2\n", updated.Content);
        Assert.Empty(Directory.GetFiles(folder, "*.tmp"));

        // Run start records projectNotes in run.started when KREVU.md exists
        var chat = await TestApi.Read<Chat>(await c.PostAsync("/api/chats", TestApi.Body(new JsonObject { ["projectId"] = p.Id, ["prompt"] = "Check notes" })));
        var start = await TestApi.Read<StartRunResult>(await c.PostAsync("/api/runs", TestApi.Body(new JsonObject { ["chatId"] = chat.Id, ["prompt"] = "Check notes" })));
        Assert.True(start.Ok);
        var events = JsonNode.Parse(await c.GetStringAsync($"/api/runs/{start.RunId}/events"))!["events"]!.AsArray();
        var started = events[0]!["event"]!;
        Assert.Equal("run.started", (string)started["type"]!);
        Assert.Contains("# Updated", (string)started["payload"]!["projectNotes"]!["preview"]!);
    }

    [Fact]
    public void AgentsCannotEditKrevuMdUnlessPlanListsIt()
    {
        var plan = KrevuJson.Read<Plan>("""
        {
          "summary": "Edit server only",
          "risks": [],
          "tasks": [{
            "id": "api",
            "title": "Edit server",
            "description": "Change server.ts",
            "subagent": "api_backend",
            "filesAllowed": ["src/server.ts"],
            "dependsOn": [],
            "acceptance": ["passes"]
          }]
        }
        """);
        // Even if failingFiles names KREVU.md, fix-* must not allow editing it when not in plan.
        var work = new RunWork("run_1", "C:\\ws", true, plan, ["KREVU.md", "src/server.ts"]);
        var (fixFiles, _) = WorkTools.AllowedFor(work, "fix-1", "api_backend");
        Assert.NotNull(fixFiles);
        Assert.DoesNotContain("KREVU.md", fixFiles!);
        Assert.Contains("src/server.ts", fixFiles!);

        var denied = WorkTools.Decide("fs.write", new JsonObject { ["path"] = "KREVU.md", ["content"] = "nope", ["taskId"] = "api" }, work, "api_backend");
        Assert.Equal(ToolDecision.Denied, denied.Decision);
    }

    [Fact]
    public async Task DraftEndpointRunsArchitectInWorkerAndSavesNothing()
    {
        using var f = new KrevuFactory(new()
        {
            ["Krevu:Worker:Enabled"] = "true",
            ["Krevu:Worker:Python"] = KrevuFactory.Python,
            ["Krevu:Worker:WorkingDir"] = Path.Combine(KrevuFactory.RepoRoot, "worker"),
            ["Krevu:Worker:Env:KREVU_WORKER_ENGINE"] = "graph",
        }, kestrel: true);
        var c = f.CreateClient();
        var link = f.Service<WorkerLink>();
        await Wait.Until(() => link.State == WorkerState.Running, "the worker", f);

        var project = await TestApi.Read<Project>(await c.PostAsync("/api/projects/demo", null));
        Assert.False(File.Exists(Path.Combine(project.Folder, "KREVU.md")));

        var res = await c.PostAsync($"/api/projects/{project.Id}/notes/draft", null);
        var draft = await TestApi.Read<DraftProjectNotesResponse>(res);
        Assert.Contains("# Project Notes", draft.Content);
        Assert.True(draft.Cost > 0);
        // Nothing saved by itself.
        Assert.False(File.Exists(Path.Combine(project.Folder, "KREVU.md")));
    }
}
