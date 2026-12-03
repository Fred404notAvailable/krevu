using System.Text.Json.Nodes;
using Krevu.Api.Data;
using Krevu.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Krevu.Api.Tests;

/// <summary>
/// Step 8, test 10: the model key never reaches the sandbox. A key is stored through the API and is
/// also in the API process's own environment; a whole graph run then goes through the Docker sandbox.
/// The key appears in no container's environment, no tool result, no event, no log line and no file.
/// </summary>
[Trait("Category", "Docker")]
[Collection("ProcessEnvironment")]
public sealed class SandboxSecretsTests : IDisposable
{
    private const string Key = "sk-deepseek-SANDBOX-LEAK-CHECK-7c2e";
    private readonly VaultFixture _vault = new();
    private readonly string? _before = Environment.GetEnvironmentVariable("KREVU_DEEPSEEK_API_KEY");

    public SandboxSecretsTests() => Environment.SetEnvironmentVariable("KREVU_DEEPSEEK_API_KEY", Key);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("KREVU_DEEPSEEK_API_KEY", _before);
        _vault.Dispose();
    }

    [DockerFact]
    public async Task TheKeyIsInNoContainerToolResultEventLogOrFile()
    {
        using var f = new KrevuFactory(new()
        {
            ["Krevu:Worker:Enabled"] = "true",
            ["Krevu:Worker:Python"] = KrevuFactory.Python,
            ["Krevu:Worker:WorkingDir"] = Path.Combine(KrevuFactory.RepoRoot, "worker"),
            ["Krevu:Worker:Env:KREVU_WORKER_SPEED"] = "2",
            ["Krevu:Worker:Env:KREVU_WORKER_ENGINE"] = "graph",
            ["Krevu:Worker:MaxBackoffSeconds"] = "1",
            ["Krevu:Vault:DataDir"] = _vault.DataDir,
        }, kestrel: true);
        var c = f.CreateClient();
        Assert.True((await c.PutAsync("/api/secrets/model-key", TestApi.Body(new JsonObject { ["provider"] = "DeepSeek", ["key"] = Key }))).IsSuccessStatusCode);
        var link = f.Service<Krevu.Api.Worker.WorkerLink>();
        await Wait.Until(() => link.State == Krevu.Api.Worker.WorkerState.Running, "the worker", f);
        var (_, _, runId) = await TestApi.StartRun(f);
        await GraphWait.Answer(c, runId, await GraphWait.For(f, c, runId, "gate.opened"));

        // While the Developer works, look inside the container: its environment and its processes' environments.
        var sandbox = f.Service<Krevu.Api.Sandbox.SandboxService>();
        await Wait.Until(() => Task.FromResult(sandbox.Exists(runId)), "the sandbox", f);
        var inspect = await sandbox.InspectAsync(runId);
        Assert.DoesNotContain(Key, inspect);
        Assert.DoesNotContain("KREVU_DEEPSEEK_API_KEY", inspect);
        var env = await sandbox.ExecAsync(runId, "env; cat /proc/*/environ 2>/dev/null | tr '\\0' '\\n'");
        Assert.DoesNotContain(Key, env.Stdout);
        Assert.DoesNotContain("KREVU_DEEPSEEK_API_KEY", env.Stdout);
        Assert.DoesNotContain("KREVU_TOKEN", env.Stdout);

        var review = await GraphWait.For(f, c, runId, "gate.opened", 2, TimeSpan.FromMinutes(4));
        await GraphWait.Answer(c, runId, review);
        await GraphWait.For(f, c, runId, "run.finished");

        // Events, tool calls and their results (the audit), logs, and every file in the data folder and the project.
        Assert.DoesNotContain(Key, await c.GetStringAsync($"/api/runs/{runId}/events"));
        using (var scope = f.Services.CreateScope())
        {
            var audit = await scope.ServiceProvider.GetRequiredService<KrevuDb>().ToolAudit.ToListAsync();
            Assert.NotEmpty(audit);
            Assert.All(audit, a => Assert.DoesNotContain(Key, a.ArgumentsJson + a.Reason));
        }
        Assert.DoesNotContain(f.Logs.Lines, l => l.Contains(Key));
        foreach (var file in Directory.EnumerateFiles(f.DataDir, "*", SearchOption.AllDirectories))
        {
            string text;
            try { text = File.ReadAllText(file); }
            catch (IOException) { continue; }
            Assert.False(text.Contains(Key), $"the key is in {file}");
        }
        await Wait.Until(async () => (await sandbox.ContainersAsync()).Count == 0, "no container left", f);
    }
}
