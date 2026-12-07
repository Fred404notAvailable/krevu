using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Krevu.Api.Worker;

namespace Krevu.Api.Tests;

/// <summary>
/// No test may reach the real model. This machine's user environment can hold a real
/// KREVU_DEEPSEEK_API_KEY: it is removed from the test process the moment this assembly loads,
/// so neither the in-process API nor any worker it starts can see it. (SandboxSecretsTests sets a
/// fake key of its own on purpose, and puts back what it found.)
/// </summary>
internal static class NoRealKey
{
    [ModuleInitializer]
    internal static void Clear()
    {
        Environment.SetEnvironmentVariable("KREVU_DEEPSEEK_API_KEY", null);
        Environment.SetEnvironmentVariable("KREVU_GROQ_API_KEY", null);
        Environment.SetEnvironmentVariable("GROQ_API_KEY", null);
    }
}

/// <summary>A fact that runs only under scripts\test-all.ps1 (KREVU_TEST_ALL=1).</summary>
public sealed class TestAllFactAttribute : FactAttribute
{
    public TestAllFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("KREVU_TEST_ALL") != "1") Skip = "Runs only under scripts\\test-all.ps1.";
    }
}

[Collection("ProcessEnvironment")]
public class NoRealKeyTests
{
    /// <summary>Under test-all the key is absent from the API's process and from the worker the API starts.</summary>
    [TestAllFact]
    public async Task TheKeyIsAbsentInsideTheApiAndTheWorker()
    {
        Assert.Null(Environment.GetEnvironmentVariable("KREVU_DEEPSEEK_API_KEY"));
        using var f = new KrevuFactory(new()
        {
            ["Krevu:Worker:Enabled"] = "true",
            ["Krevu:Worker:Python"] = KrevuFactory.Python,
            ["Krevu:Worker:Args:0"] = Path.Combine(AppContext.BaseDirectory, "standin_worker.py"),
            ["Krevu:Worker:WorkingDir"] = AppContext.BaseDirectory,
            ["Krevu:Worker:MaxBackoffSeconds"] = "1",
        });
        f.CreateClient();
        var link = f.Service<WorkerLink>();
        await Wait.Until(() => link.State == WorkerState.Running, "the worker", f);
        using var http = new HttpClient();
        var req = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{link.Port}/health");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", link.Token);
        var body = JsonNode.Parse(await (await http.SendAsync(req)).Content.ReadAsStringAsync())!;
        Assert.Null((string?)body["keySha256"]);
    }

    /// <summary>scripts\live-test.ps1 refuses without -Confirm, and its preamble shows only the key's last 4 characters.</summary>
    [Fact]
    public async Task TheLiveTestRefusesWithoutConfirm()
    {
        const string fake = "sk-not-a-real-key-for-the-refusal-test-9xQz";
        async Task<(int Code, string Out)> Run(params string[] args)
        {
            var psi = new System.Diagnostics.ProcessStartInfo("powershell.exe")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            };
            foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(KrevuFactory.RepoRoot, "scripts", "live-test.ps1") }.Concat(args))
                psi.ArgumentList.Add(a);
            psi.Environment["KREVU_DEEPSEEK_API_KEY"] = fake;
            using var p = System.Diagnostics.Process.Start(psi)!;
            var output = await p.StandardOutput.ReadToEndAsync() + await p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync();
            return (p.ExitCode, output);
        }

        var (code, output) = await Run();
        Assert.Equal(2, code);
        Assert.Contains("-Confirm", output);
        Assert.Contains("Nothing was run", output);
        Assert.DoesNotContain("9xQz", output);

        var (dryCode, dry) = await Run("-DryRun");
        Assert.Equal(0, dryCode);
        Assert.Contains("Key: ...9xQz", dry);
        Assert.Contains("Worst case: $9.00", dry);
        Assert.DoesNotContain(fake, dry);
        Assert.DoesNotContain(fake[..^4], dry);
        Assert.Contains("Dry run: nothing was run.", dry);
    }
}
