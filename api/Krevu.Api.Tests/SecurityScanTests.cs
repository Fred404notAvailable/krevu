using System.Text.Json.Nodes;
using Krevu.Api.Data;
using Krevu.Api.Sandbox;
using Krevu.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Krevu.Api.Tests;

/// <summary>Phase 5, Step 1 without Docker: the severity table and the secret mask.</summary>
public class SecurityScanUnitTests
{
    private static JsonObject Raw() => JsonNode.Parse("""
        {
          "semgrep": { "results": [
            { "check_id": "opt.krevu.rules.krevu.js.command-injection", "path": "src/run.js", "start": { "line": 3 },
              "extra": { "severity": "ERROR", "message": "A shell command is built from input.", "metadata": { "krevu-severity": "critical", "fix": "Use execFile." } } },
            { "check_id": "opt.krevu.rules.krevu.js.eval", "path": "src/a.js", "start": { "line": 1 },
              "extra": { "severity": "ERROR", "message": "eval runs text as code.", "metadata": {} } },
            { "check_id": "opt.krevu.rules.krevu.js.weak-hash", "path": "src/run.js", "start": { "line": 5 },
              "extra": { "severity": "WARNING", "message": "MD5 is broken.", "metadata": {} } },
            { "check_id": "opt.krevu.rules.krevu.js.inner-html", "path": "src/b.js", "start": { "line": 2 },
              "extra": { "severity": "INFO", "message": "innerHTML.", "metadata": {} } } ] },
          "gitleaks": [ { "RuleID": "aws-access-token", "File": "/scan/src/config.ts", "StartLine": 2, "Description": "AWS key" } ],
          "osv": { "results": [ { "source": { "path": "/scan/package-lock.json" }, "packages": [ {
            "package": { "name": "lodash", "version": "4.17.20" },
            "vulnerabilities": [ { "id": "GHSA-35jh-r3h4-6jhm", "summary": "Command Injection in lodash" } ],
            "groups": [ { "ids": ["GHSA-35jh-r3h4-6jhm"], "max_severity": "7.2" }, { "ids": ["GHSA-x"], "max_severity": "9.8" },
                        { "ids": ["GHSA-y"], "max_severity": "5.3" }, { "ids": ["GHSA-z"], "max_severity": "" } ] } ] } ] },
          "notRun": {},
          "osvDbDate": "2026-12-03T22:04:54Z"
        }
        """)!.AsObject();

    [Fact]
    public void TheScannerDecidesTheSeverityThroughTheTable()
    {
        var r = SecurityScan.Normalise(Raw(), ["src/run.js"]);
        var by = r.Findings.ToDictionary(f => f.Rule);
        Assert.Equal("critical", by["krevu.js.command-injection"].Severity);    // krevu-severity
        Assert.Equal("high", by["krevu.js.eval"].Severity);                     // ERROR
        Assert.Equal("medium", by["krevu.js.weak-hash"].Severity);              // WARNING
        Assert.Equal("low", by["krevu.js.inner-html"].Severity);                // INFO
        Assert.Equal("critical", by["aws-access-token"].Severity);              // a secret, always
        Assert.Equal("high", by["GHSA-35jh-r3h4-6jhm"].Severity);               // CVSS 7.2
        Assert.Equal("critical", by["GHSA-x"].Severity);                         // 9.8
        Assert.Equal("medium", by["GHSA-y"].Severity);                           // 5.3
        Assert.Equal("medium", by["GHSA-z"].Severity);                           // no score
        Assert.Equal("src/config.ts", by["aws-access-token"].File);
        Assert.Equal("package-lock.json", by["GHSA-35jh-r3h4-6jhm"].File);
        Assert.Equal("lodash 4.17.20: Command Injection in lodash", by["GHSA-35jh-r3h4-6jhm"].Message);
        Assert.Equal("2026-12-03T22:04:54Z", r.OsvDbDate);
        // Most severe first; the same rule at the same place has the same ID in every scan.
        Assert.Equal("critical", r.Findings[0].Severity);
        Assert.Equal(r.Findings.Select(f => f.Id), SecurityScan.Normalise(Raw(), ["src/run.js"]).Findings.Select(f => f.Id));
    }

    [Fact]
    public void AScannerThatDidNotRunIsReportedNotSkipped()
    {
        var raw = Raw();
        raw["notRun"] = new JsonObject { ["osv-scanner"] = "its databases are missing from the image" };
        raw["osv"] = null;
        var r = SecurityScan.Normalise(raw, []);
        Assert.Equal("its databases are missing from the image", r.NotRun["osv-scanner"]);
        Assert.DoesNotContain(r.Findings, f => f.Scanner == "osv-scanner");
    }

    [Theory]
    [InlineData("key = \"AKIAZ7Q4XKCDN3PLMTVB\"", "AWS key")]
    [InlineData("stripe: sk_live_4eC39HqLyjWDarjtT1zdp7dc", "Stripe key")]
    [InlineData("token ghp_abcdefghijklmnopqrstuvwxyz0123456789", "GitHub token")]
    [InlineData("-----BEGIN RSA PRIVATE KEY-----\nMIIEow\n-----END RSA PRIVATE KEY-----", "private key")]
    [InlineData("x = 'xoxb-1234567890-abcdefghij'", "Slack token")]
    public void SecretsAreHiddenByKindNeverByValue(string text, string kind)
    {
        var masked = SecretMask.Text(text);
        Assert.Contains($"[secret hidden: {kind}]", masked);
        Assert.True(SecretMask.HasSecret(text));
        Assert.False(SecretMask.HasSecret(masked));
    }

    [Theory]
    [InlineData("export function add(list, text) { return [...list, text]; }")]
    [InlineData("const SECRET = process.env.JWT_SECRET ?? 'dev-secret-change-me';")]
    [InlineData("createHmac('sha256', SECRET).update(payload).digest('base64url')")]
    public void OrdinaryCodeIsLeftAlone(string code) => Assert.Equal(code, SecretMask.Text(code));
}

/// <summary>Phase 5, Step 1 with Docker: security.scan through the tool gate, offline, in a scan container of its own.</summary>
[Trait("Category", "Docker")]
public sealed class SecurityScanTests
{
    [DockerFact]
    public async Task TheScannersRunOfflineOnTheChangedFilesAndNoSecretComesBack()
    {
        const string plan = """
            {"summary":"A to-do list.","risks":[],"tasks":[
              {"id":"todo","title":"The list","description":"add","subagent":"api_backend","filesAllowed":["src/todo.js","src/config.js","package-lock.json"],"dependsOn":[],"acceptance":["add works"]}]}
            """;
        const string key = "AKIAZ7Q4XKCDN3PLMTVB";
        using var r = await WorkToolsTests.Approved(plan);
        await r.Ok("fs.write", new() { ["path"] = "src/todo.js", ["taskId"] = "todo", ["content"] =
            "import { exec } from 'node:child_process';\nexport function run(name) {\n  exec(`ls ${name}`);\n}\nconst h = require('crypto').createHash('md5');\n" }, "api_backend");
        await r.Ok("fs.write", new() { ["path"] = "src/config.js", ["taskId"] = "todo", ["content"] = $"export const awsKey = \"{key}\";\n" }, "api_backend");
        await r.Ok("fs.write", new() { ["path"] = "package-lock.json", ["taskId"] = "todo",
            ["content"] = File.ReadAllText(Path.Combine(KrevuFactory.RepoRoot, "sandbox", "scan", "osv-seed", "package-lock.json")) }, "api_backend");

        var scan = await r.Ok("security.scan", [], null);
        var findings = scan["findings"]!.AsArray().Select(f => f!.AsObject()).ToList();
        Assert.Empty(scan["notRun"]!.AsObject());
        Assert.False(string.IsNullOrEmpty((string?)scan["osvDbDate"]));
        Assert.Contains(findings, f => (string)f["rule"]! == "krevu.js.command-injection" && (string)f["severity"]! == "critical" && (string)f["file"]! == "src/todo.js" && (int)f["line"]! == 3);
        Assert.Contains(findings, f => (string)f["rule"]! == "krevu.js.weak-hash" && (string)f["severity"]! == "medium");
        Assert.Contains(findings, f => (string)f["scanner"]! == "gitleaks" && (string)f["severity"]! == "critical" && (string)f["file"]! == "src/config.js" && (int)f["line"]! == 1);
        Assert.Contains(findings, f => (string)f["scanner"]! == "osv-scanner" && ((string)f["message"]!).StartsWith("lodash 4.17.20", StringComparison.Ordinal));
        Assert.Contains("src/todo.js", scan["scanned"]!.AsArray().Select(x => (string)x!));

        // The secret's value is nowhere: not in the scan, not when the file is read back, not in the audit.
        Assert.DoesNotContain(key, scan.ToJsonString());
        var read = await r.Ok("fs.read", new() { ["path"] = "src/config.js" });
        Assert.Contains("[secret hidden: AWS key]", (string)read["text"]!);
        Assert.DoesNotContain(key, read.ToJsonString());
        using (var scope = r.F.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
            Assert.DoesNotContain(await db.ToolAudit.Where(a => a.RunId == r.RunId).ToListAsync(), a => (a.ArgumentsJson + a.Reason).Contains(key));
        }
        // No scan container is left; the run's sandbox is the only one.
        Assert.Equal([$"krevu-sbx-{r.RunId}"], await r.F.Service<SandboxService>().ContainersAsync());
    }

    [DockerFact]
    public async Task AnEventCarryingASecretIsStoredMasked()
    {
        using var r = await WorkToolsTests.Approved();
        var e = TestApi.Event("log.line", r.RunId, p => { p["stream"] = "stdout"; p["text"] = "token=sk_live_4eC39HqLyjWDarjtT1zdp7dc"; });
        Assert.True((await r.Worker.PostAsync("/internal/events", TestApi.Body(e))).IsSuccessStatusCode);
        var stored = await r.F.CreateClient().GetStringAsync($"/api/runs/{r.RunId}/events");
        Assert.DoesNotContain("sk_live_4eC39HqLyjWDarjtT1zdp7dc", stored);
        Assert.Contains("[secret hidden: Stripe key]", stored);
    }
}
