using System.Net;
using System.Text.Json.Nodes;
using Krevu.Api.Data;
using Krevu.Api.Http;
using Krevu.Api.Sandbox;
using Krevu.Api.Services;
using Krevu.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Krevu.Api.Tests;

public sealed class ApprovalRuleTests
{
    [Fact]
    public async Task ExactAndLimitedWildcardMatchingAndSecurityInvariants()
    {
        using var f = new KrevuFactory(record: true);
        var c = f.CreateClient();
        var folder = Path.Combine(f.DataDir, "work", "rules-proj");
        Directory.CreateDirectory(folder);
        var proj = await TestApi.Read<Project>(await c.PostAsync("/api/projects", TestApi.Body(new JsonObject { ["folder"] = folder })));

        // Wildcards are limited and documented: bare '*', <3 char prefix, and mid-string wildcards are rejected.
        foreach (var badPattern in new[] { "*", "ab*", "dot*net", "../outside.txt", ".env", "curl https://example.com", "git push origin main", "sudo ls", "dotnet --network host" })
        {
            var tool = badPattern is "../outside.txt" or ".env" ? "fs.write" : "shell.run";
            var bad = await c.PostAsync("/api/approval-rules", TestApi.Body(new JsonObject
            {
                ["projectId"] = proj.Id,
                ["tool"] = tool,
                ["pattern"] = badPattern,
            }));
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        }

        // Host tools / outside-sandbox tools cannot have approval rules.
        var nonSandbox = await c.PostAsync("/api/approval-rules", TestApi.Body(new JsonObject
        {
            ["projectId"] = proj.Id,
            ["tool"] = "fs.list",
            ["pattern"] = "src",
        }));
        Assert.Equal(HttpStatusCode.BadRequest, nonSandbox.StatusCode);

        // Exact rule: matches exact command only (not extended commands).
        var exactRule = await TestApi.Read<ApprovalRule>(await c.PostAsync("/api/approval-rules", TestApi.Body(new JsonObject
        {
            ["projectId"] = proj.Id,
            ["tool"] = "shell.run",
            ["pattern"] = "dotnet test",
        })));
        var svc = f.Service<ApprovalRuleService>();
        Assert.NotNull(await svc.MatchAsync(proj.Id, "shell.run", new JsonObject { ["command"] = "dotnet test" }));
        Assert.Null(await svc.MatchAsync(proj.Id, "shell.run", new JsonObject { ["command"] = "dotnet test --filter Foo" }));

        // Updated to single trailing wildcard: matches prefixed invocation on word boundary, never "dotnet testing" or "curl".
        var wildcardRule = await TestApi.Read<ApprovalRule>(await c.PutAsync($"/api/approval-rules/{exactRule.Id}", TestApi.Body(new JsonObject
        {
            ["projectId"] = proj.Id,
            ["tool"] = "shell.run",
            ["pattern"] = "dotnet test*",
        })));
        Assert.NotNull(await svc.MatchAsync(proj.Id, "shell.run", new JsonObject { ["command"] = "dotnet test --no-build" }));
        Assert.Null(await svc.MatchAsync(proj.Id, "shell.run", new JsonObject { ["command"] = "dotnet testing" }));
        Assert.Null(await svc.MatchAsync(proj.Id, "shell.run", new JsonObject { ["command"] = "curl https://example.com" }));

        // Only Settings HTTP endpoints can create rules; no internal endpoint exists for worker/agents.
        var workerClient = TestApi.Worker(f, f.ActAsWorker());
        var internalCreate = await workerClient.PostAsync("/internal/approval-rules", TestApi.Body(new JsonObject
        {
            ["projectId"] = proj.Id,
            ["tool"] = "shell.run",
            ["pattern"] = "dotnet test",
        }));
        Assert.Equal(HttpStatusCode.NotFound, internalCreate.StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await c.DeleteAsync($"/api/approval-rules/{wildcardRule.Id}")).StatusCode);
    }

    [Trait("Category", "Docker")]
    [DockerFact]
    public async Task NeedsApprovalUsesMatchingRuleAuditedWithRuleIdInAuditAndTraceWhileDeniedStaysDenied()
    {
        using var f = new KrevuFactory(record: true);
        var c = f.CreateClient();

        // Enable GateBeforeWrite so allowed writes pause at needs_approval unless matched by a rule.
        Assert.True((await c.PatchAsync("/api/settings", TestApi.Body(new JsonObject
        {
            ["approvals"] = new JsonObject { ["gateBeforeWrite"] = true },
        }))).IsSuccessStatusCode);

        using var run = await WorkToolsTests.ApprovedOn(f, f.ActAsWorker());
        string projectId;
        using (var scope = f.Services.CreateScope())
            projectId = (await scope.ServiceProvider.GetRequiredService<KrevuDb>().Runs.FindAsync(run.RunId))!.ProjectId;

        // Emit agent.started with origin so TraceService has a span covering the tool call timestamps.
        var spanOrigin = new JsonObject { ["node"] = "develop", ["step"] = 1, ["attempt"] = 1 };
        var evStart = await run.Worker.PostAsync("/internal/events", TestApi.Body(new JsonObject
        {
            ["contractVersion"] = Contract.Version,
            ["type"] = "agent.started",
            ["runId"] = run.RunId,
            ["at"] = DateTimeOffset.UtcNow.AddSeconds(-1).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'"),
            ["origin"] = spanOrigin.DeepClone(),
            ["payload"] = new JsonObject { ["agent"] = "developer", ["subagent"] = "api_backend", ["step"] = "Writing src/todo.js" },
        }));
        evStart.EnsureSuccessStatusCode();

        // Without a rule: allowed plan file write stops with NeedsApproval.
        var needsGate = await run.Ask("fs.write", new()
        {
            ["taskId"] = "todo",
            ["path"] = "src/todo.js",
            ["content"] = "// pending\n",
        }, "developer", "api_backend");
        Assert.Equal("tool_needs_approval", (string?)needsGate["type"]);

        // Create approval rule for src/todo.js through Settings endpoint.
        var rule = await TestApi.Read<ApprovalRule>(await c.PostAsync("/api/approval-rules", TestApi.Body(new JsonObject
        {
            ["projectId"] = projectId,
            ["tool"] = "fs.write",
            ["pattern"] = "src/todo.js",
        })));

        // Denied write outside task filesAllowed STILL fails (rule cannot widen permissions or override deny).
        await TestApi.Read<ApprovalRule>(await c.PostAsync("/api/approval-rules", TestApi.Body(new JsonObject
        {
            ["projectId"] = projectId,
            ["tool"] = "fs.write",
            ["pattern"] = "src/other-unapproved.ts",
        })));
        var stillDenied = await run.Ask("fs.write", new()
        {
            ["taskId"] = "todo",
            ["path"] = "src/other-unapproved.ts",
            ["content"] = "// denied\n",
        }, "developer", "api_backend");
        Assert.Equal("tool_error", (string?)stillDenied["type"]);
        Assert.Equal("denied", (string?)stillDenied["code"]);

        // Now matching src/todo.js call is auto-allowed and audited with ruleId in DB, audit export, and trace!
        var allowed = await run.Ask("fs.write", new()
        {
            ["taskId"] = "todo",
            ["path"] = "src/todo.js",
            ["content"] = "export const add = (list, text) => [...list, text];\n",
        }, "developer", "api_backend");
        Assert.Equal("tool_result", (string?)allowed["type"]);

        var evDone = await run.Worker.PostAsync("/internal/events", TestApi.Body(new JsonObject
        {
            ["contractVersion"] = Contract.Version,
            ["type"] = "agent.finished",
            ["runId"] = run.RunId,
            ["at"] = DateTimeOffset.UtcNow.AddSeconds(1).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'"),
            ["origin"] = spanOrigin.DeepClone(),
            ["payload"] = new JsonObject { ["agent"] = "developer", ["subagent"] = "api_backend", ["summary"] = "Wrote src/todo.js" },
        }));
        evDone.EnsureSuccessStatusCode();

        using (var scope = f.Services.CreateScope())
        {
            var rows = await scope.ServiceProvider.GetRequiredService<KrevuDb>().ToolAudit
                .Where(a => a.RunId == run.RunId)
                .OrderBy(a => a.Id)
                .ToListAsync();
            Assert.Contains(rows, a => a.Decision == "allowed" && a.RuleId == rule.Id);
            Assert.Contains(rows, a => a.Decision == "denied" && a.RuleId == null);
        }

        var audit = await TestApi.Read<AuditExport>(await c.GetAsync($"/api/runs/{run.RunId}/audit"));
        Assert.Contains(audit.Entries, e => e.Decision == AuditEntryDecision.Allowed && e.RuleId == rule.Id);

        var trace = await TestApi.Read<RunTrace>(await c.GetAsync($"/api/runs/{run.RunId}/trace"));
        Assert.Contains(trace.Spans, sp => sp.Tools.Any(t => t.RuleIds != null && t.RuleIds.Contains(rule.Id)));
    }
}
