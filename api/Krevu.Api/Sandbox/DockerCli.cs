using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Krevu.Api.Sandbox;

/// <summary>The outcome of one docker CLI call.</summary>
public sealed record DockerResult(int ExitCode, byte[] Stdout, string Stderr, bool TimedOut)
{
    public string Text => Encoding.UTF8.GetString(Stdout);
    public bool Ok => ExitCode == 0 && !TimedOut;
}

/// <summary>
/// Runs the docker CLI with an argument list (never through a shell, so nothing in an
/// argument is interpreted). Standard input can be streamed in; standard output is read as
/// bytes up to a cap. The sandbox never needs more than this.
/// </summary>
public class DockerCli(string exe = "docker")
{
    /// <summary>The docker client's executable (the MCP host starts a server through `docker exec -i` with it).</summary>
    public string Exe => exe;

    /// <summary>What a caller sees of stdout at most; the rest is read and dropped.</summary>
    public const int MaxStdout = 32 * 1024 * 1024;

    private bool? _available;
    private DateTime _checkedAt;

    /// <summary>How long a "not running" answer is kept before Docker is asked again (it may have been started since).</summary>
    public static readonly TimeSpan RecheckDown = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Docker answers (the engine is running). A yes is cached; a no is asked again after <see cref="RecheckDown"/>,
    /// so starting Docker Desktop after the API needs no restart of the API.
    /// </summary>
    public virtual async Task<bool> AvailableAsync(CancellationToken ct = default)
    {
        if (_available is true) return true;
        if (_available is false && DateTime.UtcNow - _checkedAt < RecheckDown) return false;
        bool up;
        try
        {
            var r = await RunAsync(["version", "--format", "{{.Server.Version}}"], timeout: TimeSpan.FromSeconds(20), ct: ct);
            up = r.Ok && r.Text.Trim().Length > 0;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            up = false;
        }
        _available = up;
        _checkedAt = DateTime.UtcNow;
        return up;
    }

    /// <summary>Forget the cached answer (Docker was started or stopped).</summary>
    public void Recheck() => _available = null;

    /// <summary>
    /// Runs docker. <paramref name="stdin"/> is copied to its standard input, then closed.
    /// <paramref name="onLine"/> sees each complete stdout line as it arrives (the runner's PID line).
    /// On timeout the docker process is killed and <see cref="DockerResult.TimedOut"/> is set; the
    /// caller kills whatever ran inside the container (Docker itself does not).
    /// </summary>
    public virtual async Task<DockerResult> RunAsync(IReadOnlyList<string> args, Stream? stdin = null, TimeSpan? timeout = null,
        Action<string>? onFirstLine = null, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = stdin is not null,
            UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        // The sandbox's docker calls never need the API's own environment: keep what docker needs.
        psi.Environment.Remove("KREVU_DEEPSEEK_API_KEY");
        psi.Environment.Remove("KREVU_GROQ_API_KEY");
        psi.Environment.Remove("GROQ_API_KEY");
        psi.Environment.Remove("KREVU_TOKEN");

        using var p = new Process { StartInfo = psi };
        p.Start();
        var err = p.StandardError.ReadToEndAsync(ct);
        var outTask = ReadCapped(p.StandardOutput.BaseStream, onFirstLine, ct);
        if (stdin is not null)
        {
            try
            {
                await stdin.CopyToAsync(p.StandardInput.BaseStream, ct);
                await p.StandardInput.BaseStream.FlushAsync(ct);
            }
            catch (IOException) { /* docker ended early; its exit code says why */ }
            finally
            {
                try { p.StandardInput.Close(); } catch (IOException) { }
            }
        }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (timeout is { } t) limit.CancelAfter(t);
        var timedOut = false;
        try
        {
            await p.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            timedOut = true;
            try { p.Kill(entireProcessTree: true); } catch (Exception e) when (e is InvalidOperationException or Win32Exception or AggregateException) { }
            await p.WaitForExitAsync(CancellationToken.None);
        }
        var stdout = await outTask;
        return new DockerResult(timedOut ? -1 : p.ExitCode, stdout, await err, timedOut);
    }

    private static async Task<byte[]> ReadCapped(Stream s, Action<string>? onFirstLine, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var buf = new byte[81920];
        var sawLine = onFirstLine is null;
        int n;
        while ((n = await s.ReadAsync(buf, ct)) > 0)
        {
            var room = MaxStdout - (int)ms.Length;
            if (room > 0) ms.Write(buf, 0, Math.Min(n, room));
            if (!sawLine)
            {
                var all = ms.GetBuffer();
                var nl = Array.IndexOf(all, (byte)'\n', 0, (int)ms.Length);
                if (nl >= 0)
                {
                    sawLine = true;
                    onFirstLine!(Encoding.UTF8.GetString(all, 0, nl));
                }
            }
        }
        return ms.ToArray();
    }
}
