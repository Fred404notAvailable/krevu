using Krevu.Api.Logging;
using Krevu.Api.Secrets;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Krevu.Api.Tests;

/// <summary>
/// The API in a test: its own data folder, secrets in memory, logs captured, and the
/// worker off unless a test turns it on.
/// </summary>
public sealed class KrevuFactory : WebApplicationFactory<Program>
{
    public string DataDir { get; }
    public MemoryLogSink Logs { get; } = new();
    public InMemorySecretStore Secrets { get; } = new();
    private readonly Dictionary<string, string?> _settings;
    private readonly bool _record;
    private readonly bool _ownsDataDir;

    /// <summary>With record: true, commands to the worker go to <see cref="Worker"/> instead of a process.</summary>
    public RecordingWorker Worker { get; } = new();

    private readonly Action<IServiceCollection>? _services;

    /// <param name="kestrel">Serve on a real 127.0.0.1 port (not the in-memory test server), so a worker process can call back.</param>
    /// <param name="services">Extra service changes (a fake model provider, for example).</param>
    public KrevuFactory(Dictionary<string, string?>? settings = null, string? dataDir = null, bool record = false, bool kestrel = false,
        Action<IServiceCollection>? services = null)
    {
        _services = services;
        if (kestrel) UseKestrel();
        _record = record;
        _ownsDataDir = dataDir is null;
        DataDir = dataDir ?? Path.Combine(Path.GetTempPath(), "krevu-test-" + Guid.NewGuid().ToString("N")[..12]);
        _settings = new Dictionary<string, string?>
        {
            ["Krevu:DataDir"] = DataDir,
            ["Krevu:Port"] = "0",
            ["Krevu:SecretStore"] = "memory",
            ["Krevu:Worker:Enabled"] = "false",
        };
        foreach (var (k, v) in settings ?? []) _settings[k] = v;
    }

    public static string RepoRoot => KrevuOptions.FindRepoRoot();
    public static string Python => Path.Combine(RepoRoot, "worker", ".venv", "Scripts", "python.exe");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        foreach (var (k, v) in _settings) builder.UseSetting(k, v);
        builder.UseEnvironment("Development");
        builder.ConfigureServices(s =>
        {
            s.RemoveAll<ISecretStore>();
            s.AddSingleton<ISecretStore>(Secrets);
            s.RemoveAll<ILogSink>();
            s.AddSingleton<ILogSink>(Logs);
            _services?.Invoke(s);
            if (_record)
            {
                s.RemoveAll<Krevu.Api.Services.IWorkerCommands>();
                s.AddSingleton<Krevu.Api.Services.IWorkerCommands>(Worker);
            }
        });
    }

    /// <summary>Lets the test call /internal as the worker would: returns the bearer token to send.</summary>
    public string ActAsWorker()
    {
        CreateClient();
        var token = "test-worker-token-" + Guid.NewGuid().ToString("N");
        Service<Krevu.Api.Worker.WorkerLink>().UseTokenForTest(token);
        return token;
    }

    public T Service<T>() where T : notnull => Services.GetRequiredService<T>();

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && _ownsDataDir) DeleteDataDir();
    }

    public void DeleteDataDir()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { if (Directory.Exists(DataDir)) Directory.Delete(DataDir, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
