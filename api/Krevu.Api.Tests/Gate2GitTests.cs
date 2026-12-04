using System.Net;
using System.Text.Json.Nodes;
using Krevu.Api.Services;
using Krevu.Contracts;

namespace Krevu.Api.Tests;

/// <summary>Phase 5 Step 5: Gate 2's git rules, enforced by the API before anything is exported.</summary>
[Trait("Category", "Git")]
public class Gate2GitTests
{
    private static async Task<(KrevuFactory F, HttpClient C, string RunId, string Folder)> AtGate2(params string[] files)
    {
        var f = new KrevuFactory(record: true);
        var token = f.ActAsWorker();
        var (projectId, _, runId) = await TestApi.StartRun(f);
        var c = f.CreateClient();
        var project = await TestApi.Read<Project>(await c.GetAsync($"/api/projects/{projectId}"));
        var w = TestApi.Worker(f, token);
        await w.PostAsync("/internal/events", TestApi.Body(TestApi.Event("review.opened", runId, p =>
        {
            p["files"] = new JsonArray([.. files.Select(x => (JsonNode)x)]);
            // The gate showed git's state (the API asks git again when the answer comes).
            p["git"] = new JsonObject { ["repository"] = false, ["dirty"] = new JsonArray(), ["runBranch"] = "krevu/run-x", ["authorSet"] = false };
        })));
        await w.PostAsync("/internal/events", TestApi.Body(TestApi.Event("gate.opened", runId, p => { p["gateId"] = "gate_r"; p["kind"] = "review"; })));
        return (f, c, runId, project.Folder);
    }

    private static Task<HttpResponseMessage> Answer(HttpClient c, string runId, JsonObject body) =>
        c.PostAsync($"/api/runs/{runId}/gates/gate_r", TestApi.Body(body));

    private static async Task Git(KrevuFactory f, string folder, params string[] args)
    {
        var (code, _, err) = await f.Service<GitTools>().RunAsync(folder, args, CancellationToken.None);
        Assert.True(code == 0, err);
    }

    [GitFact]
    public async Task NotARepositoryNeedsTheChoiceFirst()
    {
        var (f, c, runId, _) = await AtGate2("src/users.ts");
        using var _ = f;
        var res = await Answer(c, runId, new JsonObject { ["decision"] = "approve" });
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Contains("not a git repository", await res.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await Answer(c, runId, new JsonObject { ["decision"] = "approve", ["commit"] = "skip" })).StatusCode);
        var resume = Assert.IsType<ResumeRun>(f.Worker.Commands.Last());
        Assert.Equal(ResumeRunCommit.Skip, resume.Commit);
    }

    [GitFact]
    public async Task DirtyFilesAreRefusedThenTheAuthorIsAskedAndSaved()
    {
        var (f, c, runId, folder) = await AtGate2("src/users.ts", "src/server.ts");
        using var _ = f;
        await Git(f, folder, "init", "-q", "-b", "main");
        await Git(f, folder, "add", "-A");
        await Git(f, folder, "-c", "user.name=P", "-c", "user.email=p@example.test", "commit", "-q", "-m", "first");
        await File.AppendAllTextAsync(Path.Combine(folder, "src", "users.ts"), "// mine, not committed\n");

        var dirty = await Answer(c, runId, new JsonObject { ["decision"] = "approve" });
        Assert.Equal(HttpStatusCode.Conflict, dirty.StatusCode);
        Assert.Contains("src/users.ts", await dirty.Content.ReadAsStringAsync());

        // Leaving the file out: the next rule is the author.
        var keep = new JsonArray("src/server.ts");
        var noAuthor = await Answer(c, runId, new JsonObject { ["decision"] = "approve", ["approvedPaths"] = keep.DeepClone() });
        Assert.Equal(HttpStatusCode.Conflict, noAuthor.StatusCode);
        Assert.Contains("who the commit is by", await noAuthor.Content.ReadAsStringAsync());

        var ok = await Answer(c, runId, new JsonObject
        {
            ["decision"] = "approve", ["approvedPaths"] = keep.DeepClone(),
            ["gitAuthor"] = new JsonObject { ["name"] = "Ada Person", ["email"] = "ada@example.test" },
        });
        Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);
        var settings = await TestApi.Read<Settings>(await c.GetAsync("/api/settings"));
        Assert.Equal("ada@example.test", settings.GitAuthor!.Email);
    }

    [Fact]
    public async Task OnlyDevOpsCommitsAndOnlyAfterGate2()
    {
        var run = new RunWork("run_x", ".", PlanApproved: true, Plan: null, FailingFiles: []);
        Assert.Equal(ToolDecision.Allowed, ToolPolicy.DecideGit("git.preflight", run, "review").Decision);
        Assert.Equal(ToolDecision.Denied, ToolPolicy.DecideGit("git.commit", run, "devops").Decision);
        Assert.Equal(ToolDecision.Denied, ToolPolicy.DecideGit("git.commit", run with { ReviewApproved = true }, "developer").Decision);
        Assert.Equal(ToolDecision.Allowed, ToolPolicy.DecideGit("git.commit", run with { ReviewApproved = true }, "devops").Decision);
        Assert.Equal(ToolDecision.Denied, ToolPolicy.DecideGit("git.preflight", run with { PlanApproved = false }, "devops").Decision);
    }

    [Fact]
    public async Task ACommitThatFailedAfterExportEndsTheRunCompletedWithErrors()
    {
        using var f = new KrevuFactory(record: true);
        var token = f.ActAsWorker();
        var (_, _, runId) = await TestApi.StartRun(f);
        await TestApi.Worker(f, token).PostAsync("/internal/events", TestApi.Body(TestApi.Event("run.finished.with-errors", runId)));
        var run = await TestApi.Read<RunSummary>(await f.CreateClient().GetAsync($"/api/runs/{runId}"));
        Assert.Equal(RunPhase.CompletedWithErrors, run.Phase);
        Assert.NotNull(run.FinishedAt);
    }
}
