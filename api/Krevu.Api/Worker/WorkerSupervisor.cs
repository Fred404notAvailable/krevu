using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Krevu.Api.Logging;
using Krevu.Contracts;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace Krevu.Api.Worker;

public enum WorkerState { Stopped, Starting, Running, Restarting, Error }

/// <summary>
/// The current worker: its port, its token and its state. The token is new on every
/// launch and is only ever compared, never logged or returned.
/// </summary>
public sealed class WorkerLink
{
    private volatile string? _token;
    public WorkerState State { get; internal set; } = WorkerState.Stopped;
    public int Port { get; internal set; }
    public int Launches { get; internal set; }
    public int? ProcessId { get; internal set; }

    internal void SetToken(string? token)
    {
        Redactor.ForgetSecret(_token);
        _token = token;
        Redactor.AddSecret(token);
    }

    /// <summary>For tests that act as the worker without a process.</summary>
    internal void UseTokenForTest(string token) => SetToken(token);

    /// <summary>For tests that act as the worker: the current token.</summary>
    internal string? Token => _token;

    /// <summary>Constant-time check of an Authorization header against the current token.</summary>
    public bool Accepts(string? authorization)
    {
        var token = _token;
        if (token is null || authorization is null || !authorization.StartsWith("Bearer ", StringComparison.Ordinal)) return false;
        var given = Encoding.UTF8.GetBytes(authorization["Bearer ".Length..]);
        var expected = Encoding.UTF8.GetBytes(token);
        return CryptographicOperations.FixedTimeEquals(given, expected);
    }

    /// <summary>Raised when the worker must start again at once (the model key changed).</summary>
    public event Action? RestartRequested;
    public void RequestRestart() => RestartRequested?.Invoke();

    /// <summary>Raised when a worker launch is ready for commands, with its launch number.</summary>
    public event Action<int>? Ready;
    internal void RaiseReady(int launch) => Ready?.Invoke(launch);

    /// <summary>Raised when the worker process ends (crash or stop), with the launch number that ended.</summary>
    public event Action<int>? Exited;
    internal void RaiseExited(int launch) => Exited?.Invoke(launch);
}

/// <summary>Sends commands to the worker.</summary>
public sealed class WorkerClient(WorkerLink link, IHttpClientFactory http, ILogger<WorkerClient> log) : Krevu.Api.Services.IWorkerCommands
{
    public async Task<bool> SendAsync(WorkerCommand command, CancellationToken ct = default)
    {
        if (link.State != WorkerState.Running || link.Token is not { } token)
        {
            log.LogWarning("Worker is {State}; command not sent", link.State);
            return false;
        }
        using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{link.Port}/commands")
        {
            Content = new StringContent(KrevuJson.Write(command), Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            using var res = await http.CreateClient("worker").SendAsync(req, ct);
            if (res.IsSuccessStatusCode) return true;
            log.LogWarning("Worker refused a command: {Status}", (int)res.StatusCode);
        }
        catch (HttpRequestException e)
        {
            log.LogWarning("Could not reach the worker: {Error}", e.Message);
        }
        return false;
    }

    public async Task<(DraftProjectNotesResponse? Draft, string? Problem)> DraftNotesAsync(string projectId, double costCap, CancellationToken ct = default)
    {
        if (link.State != WorkerState.Running || link.Token is not { } token)
            return (null, "The worker is not running.");
        var payload = new System.Text.Json.Nodes.JsonObject { ["projectId"] = projectId, ["costCap"] = costCap }.ToJsonString();
        using var req = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{link.Port}/notes/draft")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(60));
            using var res = await http.CreateClient("worker").SendAsync(req, cts.Token);
            var text = await res.Content.ReadAsStringAsync(cts.Token);
            if (!res.IsSuccessStatusCode)
            {
                var err = System.Text.Json.Nodes.JsonNode.Parse(text)?["message"]?.GetValue<string>();
                return (null, err ?? $"Draft failed (HTTP {(int)res.StatusCode}).");
            }
            return (KrevuJson.Read<DraftProjectNotesResponse>(text), null);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return (null, "Could not reach the worker while drafting project notes.");
        }
    }
}

/// <summary>
/// Starts the worker as a child process once the API is listening, keeps it in a job
/// object, and starts it again when it exits (1 s, 2 s, 4 s ... up to the maximum apart).
/// </summary>
public sealed class WorkerSupervisor(
    KrevuOptions options, WorkerLink link, IServer server, IHostApplicationLifetime lifetime,
    IHttpClientFactory http, IServiceProvider services, ILogger<WorkerSupervisor> log) : BackgroundService
{
    private readonly object? _job = OperatingSystem.IsWindows() ? new JobObject() : null;
    private Process? _process;
    private volatile bool _restartWanted;

    /// <summary>The key changed: end this launch; the loop starts the next one at once, with the new key.</summary>
    private void OnRestartRequested()
    {
        _restartWanted = true;
        if (_process is { } p) Kill(p);
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!options.Worker.Enabled)
        {
            log.LogInformation("Worker disabled by configuration");
            return;
        }
        // The worker needs the API's address, which exists only once the server listens.
        var started = new TaskCompletionSource();
        using (lifetime.ApplicationStarted.Register(() => started.TrySetResult()))
        using (stop.Register(() => started.TrySetCanceled()))
        {
            try { await started.Task; } catch (TaskCanceledException) { return; }
        }

        link.RestartRequested += OnRestartRequested;
        var backoff = TimeSpan.FromSeconds(1);
        while (!stop.IsCancellationRequested)
        {
            var since = DateTime.UtcNow;
            try
            {
                await RunOnceAsync(stop);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogError("Worker could not start: {Error}", e.Message);
                link.State = WorkerState.Error;
            }
            if (stop.IsCancellationRequested) break;
            if (_restartWanted)
            {
                _restartWanted = false;
                backoff = TimeSpan.FromSeconds(1);
                link.State = WorkerState.Restarting;
                log.LogInformation("Starting the worker again with the new model key");
                continue;
            }
            // A worker that ran a good while gets a fresh, short backoff.
            if (DateTime.UtcNow - since > TimeSpan.FromSeconds(60)) backoff = TimeSpan.FromSeconds(1);
            link.State = WorkerState.Restarting;
            log.LogWarning("Worker exited; starting it again in {Seconds} s", backoff.TotalSeconds);
            try { await Task.Delay(backoff, stop); } catch (OperationCanceledException) { break; }
            backoff = TimeSpan.FromTicks(Math.Min(backoff.Ticks * 2, options.Worker.MaxBackoff.Ticks));
        }
        link.State = WorkerState.Stopped;
    }

    private async Task RunOnceAsync(CancellationToken stop)
    {
        var port = FreePort();
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        link.SetToken(token);
        link.Port = port;
        link.State = WorkerState.Starting;
        var launch = ++link.Launches;

        var psi = new ProcessStartInfo(options.Worker.Python)
        {
            WorkingDirectory = options.Worker.WorkingDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var a in options.Worker.Args) psi.ArgumentList.Add(a);
        foreach (var (k, v) in options.Worker.Env) psi.Environment[k] = v;
        psi.Environment["KREVU_API_URL"] = ApiUrl();
        // Where the worker keeps its checkpoints, which model it uses and where that model's settings are.
        psi.Environment["KREVU_DATA_DIR"] = options.DataDir;
        psi.Environment["KREVU_MODEL"] = options.ModelMode;
        // The model key: only in the worker's environment, only for the real model. Never in a
        // command, an event, a log line or a file; never inherited from the API's own environment.
        psi.Environment.Remove("KREVU_DEEPSEEK_API_KEY");
        psi.Environment.Remove("KREVU_GROQ_API_KEY");
        psi.Environment.Remove("GROQ_API_KEY");
        string? activeKey = options.IsRealModel ? await ModelKeyAsync(stop) : null;
        psi.Environment["KREVU_MODEL_CONFIG"] = options.EffectiveModelConfigPath(activeKey);
        if (activeKey is { Length: > 0 })
        {
            Redactor.AddSecret(activeKey);
            var keyEnv = options.ModelMode == "groq" ? "KREVU_GROQ_API_KEY" : "KREVU_DEEPSEEK_API_KEY";
            psi.Environment[keyEnv] = activeKey;
        }
        psi.Environment["KREVU_WORKER_PORT"] = port.ToString();
        psi.Environment["KREVU_TOKEN"] = token;
        psi.Environment["PYTHONUNBUFFERED"] = "1";
        psi.Environment["PYTHONIOENCODING"] = "utf-8";

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => { if (e.Data is { } line) log.LogInformation("worker: {Line}", Redactor.Text(line)); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is { } line) log.LogInformation("worker: {Line}", Redactor.Text(line)); };
        process.Start();
        if (OperatingSystem.IsWindows()) ((JobObject)_job!).Add(process);
        _process = process;
        // A key changed while this worker was being launched (after its key was read, before it could be
        // killed): it may hold the old key, so it goes again at once.
        if (_restartWanted) Kill(process);
        link.ProcessId = process.Id;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        log.LogInformation("Worker started (pid {Pid}, port {Port}, launch {Launch})", process.Id, port, launch);

        var ready = WaitReadyAsync(port, token, process, stop);
        var exited = process.WaitForExitAsync(stop);
        if (await Task.WhenAny(ready, exited) == ready && await ready)
        {
            link.State = WorkerState.Running;
            log.LogInformation("Worker is ready");
            link.RaiseReady(launch);
        }
        try
        {
            await exited;
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            throw;
        }
        finally
        {
            _process = null;
            link.ProcessId = null;
            link.SetToken(null);
        }
        log.LogWarning("Worker exited with code {Code}", process.ExitCode);
        link.RaiseExited(launch);
    }

    private async Task<string?> ModelKeyAsync(CancellationToken ct)
    {
        using var scope = services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<Services.SettingsStore>().ModelKeyForAsync(options.Model.Provider, ct);
    }

    private async Task<bool> WaitReadyAsync(int port, string token, Process process, CancellationToken stop)
    {
        var client = http.CreateClient("worker");
        var until = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < until && !stop.IsCancellationRequested && !process.HasExited)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}/health");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var res = await client.SendAsync(req, stop);
                if (res.IsSuccessStatusCode) return true;
            }
            catch (HttpRequestException) { }
            catch (TaskCanceledException) when (!stop.IsCancellationRequested) { }
            try { await Task.Delay(100, stop); } catch (OperationCanceledException) { return false; }
        }
        return false;
    }

    private string ApiUrl()
    {
        var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses ?? [];
        var address = addresses.FirstOrDefault(a => a.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            ?? $"http://127.0.0.1:{options.Port}";
        // Kestrel may report the address as "http://[::]" or "localhost"; the worker always uses 127.0.0.1.
        var uri = new Uri(address);
        return $"http://127.0.0.1:{uri.Port}";
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    /// <summary>For tests: end the worker as a crash would.</summary>
    public void KillWorkerForTest()
    {
        if (_process is { } p) Kill(p);
    }

    /// <summary>
    /// End the worker and its children. Killing a tree races with processes in it that exit on their
    /// own (Windows answers "the handle is invalid"); that must not stop the API from shutting down.
    /// Whatever is left is ended by the job object when the API exits.
    /// </summary>
    private static void Kill(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }   // already gone
        catch (Exception e) when (e is AggregateException or System.ComponentModel.Win32Exception)
        {
            try { if (!p.HasExited) p.Kill(); } catch (Exception) { }
        }
    }

    public override async Task StopAsync(CancellationToken ct)
    {
        if (_process is { } p) Kill(p);
        await base.StopAsync(ct);
    }

    public override void Dispose()
    {
        (_job as IDisposable)?.Dispose();
        base.Dispose();
    }
}
