namespace Krevu.Api.Tests;

/// <summary>Runs one of the repo's PowerShell scripts with a controlled environment (the tests never pass a real key).</summary>
public static class ScriptRunner
{
    public static async Task<(int Code, string Out)> RunAsync(string script, IEnumerable<string> args, IDictionary<string, string?>? env = null, TimeSpan? timeout = null)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("powershell.exe")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(KrevuFactory.RepoRoot, "scripts", script) }.Concat(args))
            psi.ArgumentList.Add(a);
        psi.Environment.Remove("KREVU_DEEPSEEK_API_KEY");
        foreach (var (k, v) in env ?? new Dictionary<string, string?>())
        {
            if (v is null) psi.Environment.Remove(k); else psi.Environment[k] = v;
        }
        using var p = System.Diagnostics.Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromMinutes(2));
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { p.Kill(true); throw new TimeoutException($"{script} did not finish in time."); }
        return (p.ExitCode, await stdout + await stderr);
    }
}
