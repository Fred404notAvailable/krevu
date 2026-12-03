using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Krevu.Api.Data;
using Krevu.Api.Services;
using Krevu.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Krevu.Api.Tests;

/// <summary>Step 4 (and test 11, 12): the read-only tools behind POST /internal/tool.</summary>
public sealed class ToolGateTests : IDisposable
{
    private readonly VaultFixture _vault = new();
    public void Dispose() => _vault.Dispose();

    private sealed record Gate(KrevuFactory F, HttpClient Worker, string RunId, string Workspace);

    private async Task<Gate> Start()
    {
        var f = new KrevuFactory(new() { ["Krevu:Vault:DataDir"] = _vault.DataDir }, record: true);
        var token = f.ActAsWorker();
        var c = f.CreateClient();
        var workspace = Path.Combine(f.DataDir, "work", "shop");
        Directory.CreateDirectory(Path.Combine(workspace, "src"));
        File.WriteAllText(Path.Combine(workspace, "package.json"), "{\n  \"name\": \"shop\"\n}\n");
        File.WriteAllText(Path.Combine(workspace, "src", "a.ts"), string.Join("\n", Enumerable.Range(1, 10).Select(i => $"line {i}")) + "\n");
        var project = await TestApi.Read<Project>(await c.PostAsync("/api/projects", TestApi.Body(new JsonObject { ["folder"] = workspace })));
        var chat = await TestApi.Read<Chat>(await c.PostAsync("/api/chats", TestApi.Body(new JsonObject { ["projectId"] = project.Id, ["prompt"] = "x" })));
        var run = await TestApi.Read<StartRunResult>(await c.PostAsync("/api/runs", TestApi.Body(new JsonObject { ["chatId"] = chat.Id, ["prompt"] = "x" })));
        return new Gate(f, TestApi.Worker(f, token), run.RunId!, workspace);
    }

    private static async Task<JsonObject> Ask(Gate g, string tool, JsonObject args, string agent = "architect")
    {
        var req = new JsonObject
        {
            ["contractVersion"] = 1, ["type"] = "tool_request", ["requestId"] = "req_" + Guid.NewGuid().ToString("N")[..8],
            ["runId"] = g.RunId, ["agent"] = agent, ["tool"] = tool, ["arguments"] = args,
        };
        var res = await g.Worker.PostAsync("/internal/tool", TestApi.Body(req));
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, text);
        KrevuJson.Read<ToolMessage>(text);    // every answer follows the contract
        return JsonNode.Parse(text)!.AsObject();
    }

    private static void Denied(JsonObject a, string? says = null)
    {
        Assert.Equal("tool_error", (string)a["type"]!);
        Assert.Equal("denied", (string)a["code"]!);
        if (says is not null) Assert.Contains(says, (string)a["message"]!);
    }

    // ---------------- fs.list and fs.read ----------------

    [Fact]
    public async Task ListAndReadInsideTheWorkspace()
    {
        var g = await Start();
        using var _ = g.F;
        var list = await Ask(g, "fs.list", new JsonObject { ["path"] = "." });
        Assert.Equal("tool_result", (string)list["type"]!);
        var entries = list["result"]!["entries"]!.AsArray().Select(e => ((string)e!["name"]!, (string)e["type"]!)).ToList();
        Assert.Equal([("package.json", "file"), ("src", "dir")], entries);

        var read = (await Ask(g, "fs.read", new JsonObject { ["path"] = "src/a.ts", ["startLine"] = 3, ["endLine"] = 4 }))["result"]!;
        Assert.Equal("line 3\nline 4", (string)read["text"]!);
        Assert.Equal(10, (int)read["totalLines"]!);
        Assert.False((bool)read["truncated"]!);

        var missing = await Ask(g, "fs.read", new JsonObject { ["path"] = "nope.ts" });
        Assert.Equal("not_found", (string)missing["code"]!);
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("..\\..\\Windows\\win.ini")]
    [InlineData("C:\\Windows\\win.ini")]
    [InlineData("\\\\server\\share\\a")]
    [InlineData("src/a.ts:stream")]
    public async Task ReadingOutsideTheWorkspaceIsDenied(string path)
    {
        var g = await Start();
        using var _ = g.F;
        Denied(await Ask(g, "fs.read", new JsonObject { ["path"] = path }));
        Denied(await Ask(g, "fs.list", new JsonObject { ["path"] = path }));
    }

    [Fact]
    public async Task AForbiddenRootIsDeniedEvenThroughALinkInTheWorkspace()
    {
        var g = await Start();
        using var _ = g.F;
        // The repository is always a forbidden root. A junction to it inside the workspace must not reach it.
        var link = Path.Combine(g.Workspace, "repo-link");
        PathGuardTests.Link(link, KrevuFactory.RepoRoot);
        try
        {
            Denied(await Ask(g, "fs.read", new JsonObject { ["path"] = "repo-link/config/model.json" }));
            Denied(await Ask(g, "fs.list", new JsonObject { ["path"] = "repo-link" }));
        }
        finally
        {
            Directory.Delete(link);   // the link only, never what it points to
        }
        Denied(await Ask(g, "fs.read", new JsonObject { ["path"] = Path.Combine(KrevuFactory.RepoRoot, "config", "model.json") }));
    }

    [Fact]
    public async Task SizeCapsApplyAndBinaryFilesAreRefused()
    {
        var g = await Start();
        using var _ = g.F;
        File.WriteAllText(Path.Combine(g.Workspace, "big.txt"), new string('a', ReadOnlyTools.MaxReadChars + 5000));
        var big = (await Ask(g, "fs.read", new JsonObject { ["path"] = "big.txt" }))["result"]!;
        Assert.True((bool)big["truncated"]!);
        Assert.Equal(ReadOnlyTools.MaxReadChars, ((string)big["text"]!).Length);

        using (var fs = File.Create(Path.Combine(g.Workspace, "huge.log"))) fs.SetLength(ReadOnlyTools.MaxFileBytes + 1);
        var huge = await Ask(g, "fs.read", new JsonObject { ["path"] = "huge.log" });
        Assert.Equal("failed", (string)huge["code"]!);

        File.WriteAllBytes(Path.Combine(g.Workspace, "logo.png"), [0x89, 0x50, 0x4E, 0x47, 0x00, 0x00, 0x1A]);
        var bin = await Ask(g, "fs.read", new JsonObject { ["path"] = "logo.png" });
        Assert.Equal("failed", (string)bin["code"]!);
        Assert.Contains("binary file", (string)bin["message"]!);

        for (var i = 0; i < ReadOnlyTools.MaxEntries + 20; i++) File.WriteAllText(Path.Combine(g.Workspace, "src", $"f{i:000}.ts"), "");
        var many = (await Ask(g, "fs.list", new JsonObject { ["path"] = "src" }))["result"]!;
        Assert.Equal(ReadOnlyTools.MaxEntries, many["entries"]!.AsArray().Count);
        Assert.True((bool)many["truncated"]!);
    }

    // ---------------- the vault ----------------

    [Fact]
    public async Task SearchReturnsOnlySelectedApprovedSkills()
    {
        var g = await Start();
        using var _ = g.F;
        var found = (await Ask(g, "vault.search_skills", new JsonObject { ["query"] = "Build a REST API with auth" }, "prompt_optimizer"))["result"]!["skills"]!.AsArray();
        var names = found.Select(s => (string)s!["name"]!).ToList();
        Assert.Contains("api-design-principles", names);
        Assert.Contains("owasp-audit", names);
        // Every REST skill below matches the query, and none of them may come back.
        Assert.Equal(2, names.Count);
    }

    [Theory]
    [InlineData("rest-quarantined")]
    [InlineData("rest-unlicensed")]
    [InlineData("rest-no-license")]
    [InlineData("rest-invalid")]
    [InlineData("rest-candidate")]
    [InlineData("does-not-exist")]
    [InlineData("../../etc/passwd")]
    public async Task ASkillOutsideTheApprovedSetIsNeverRead(string name)
    {
        var g = await Start();
        using var _ = g.F;
        var a = await Ask(g, "vault.read_skill", new JsonObject { ["name"] = name });
        Assert.Equal("not_found", (string)a["code"]!);
        Assert.DoesNotContain("REST API skill", a.ToJsonString());
    }

    [Fact]
    public async Task ReadingASkillIsCapped()
    {
        var g = await Start();
        using var _ = g.F;
        var r = (await Ask(g, "vault.read_skill", new JsonObject { ["name"] = "owasp-audit" }))["result"]!;
        Assert.True((bool)r["truncated"]!);
        Assert.Equal(ReadOnlyTools.MaxSkillChars, ((string)r["text"]!).Length);
        var small = (await Ask(g, "vault.read_skill", new JsonObject { ["name"] = "api-design-principles" }))["result"]!;
        Assert.StartsWith("# API design", (string)small["text"]!);
    }

    [Fact]
    public async Task TheVaultIsOpenedReadOnly()
    {
        var g = await Start();
        using var _ = g.F;
        var registry = Path.Combine(_vault.DataDir, "registry.db");
        var before = File.GetLastWriteTimeUtc(registry);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(registry)));
        await Ask(g, "vault.search_skills", new JsonObject { ["query"] = "api" });
        await Ask(g, "vault.read_skill", new JsonObject { ["name"] = "api-design-principles" });
        Assert.Equal(before, File.GetLastWriteTimeUtc(registry));
        Assert.Equal(hash, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(registry))));
        Assert.False(File.Exists(registry + "-wal"));
    }

    // ---------------- no writes, ever; everything audited ----------------

    [Theory]
    [InlineData("fs.write", """{"path":"evil.txt","content":"x","taskId":"db"}""", "before you approve the plan")]
    [InlineData("write_file", """{"path":"evil.txt","content":"x"}""", "not a Krevu tool")]
    [InlineData("run_command", """{"command":"rm -rf /"}""", "not a Krevu tool")]
    [InlineData("fs.delete", """{"path":"package.json","taskId":"db"}""", "before you approve the plan")]
    [InlineData("shell.run", """{"command":"echo hi"}""", "before you approve the plan")]
    public async Task NoWriteToolIsAcceptedBeforeGate1(string tool, string args, string why)
    {
        var g = await Start();
        using var _ = g.F;
        Denied(await Ask(g, tool, JsonNode.Parse(args)!.AsObject()), why);
        Assert.False(File.Exists(Path.Combine(g.Workspace, "evil.txt")));
        Assert.True(File.Exists(Path.Combine(g.Workspace, "package.json")));
        // No gate was opened for it either: nobody can approve a write in Phase 3.
        using var scope = g.F.Services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<KrevuDb>().Gates.Where(x => x.Kind == "tool").ToListAsync());
    }

    [Fact]
    public async Task EveryCallIsAudited()
    {
        var g = await Start();
        using var _ = g.F;
        await Ask(g, "fs.list", new JsonObject { ["path"] = "." });
        await Ask(g, "fs.read", new JsonObject { ["path"] = "../x" });
        await Ask(g, "vault.read_skill", new JsonObject { ["name"] = "api-design-principles" });
        await Ask(g, "fs.write", new JsonObject { ["path"] = "a" });
        using var scope = g.F.Services.CreateScope();
        var audit = await scope.ServiceProvider.GetRequiredService<KrevuDb>().ToolAudit.Where(a => a.RunId == g.RunId).OrderBy(a => a.Id).ToListAsync();
        Assert.Equal(["fs.list:allowed", "fs.read:denied", "vault.read_skill:allowed", "fs.write:denied"], audit.Select(a => $"{a.Tool}:{a.Decision}"));
    }
}
