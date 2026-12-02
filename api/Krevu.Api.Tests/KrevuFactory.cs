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

    public KrevuFactory(Dictionary<string, string?>? settings = null, string? dataDir = null)
    {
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
        });
    }

    public T Service<T>() where T : notnull => Services.GetRequiredService<T>();

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) DeleteDataDir();
    }

    public void DeleteDataDir()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { if (Directory.Exists(DataDir)) Directory.Delete(DataDir, recursive: true); } catch (IOException) { }
    }
}
