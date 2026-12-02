using System.Net;
using System.Reflection;
using Krevu.Api;
using Krevu.Api.Data;
using Krevu.Api.Http;
using Krevu.Api.Logging;
using Krevu.Api.Secrets;
using Krevu.Api.Services;
using Krevu.Api.Worker;
using Krevu.Contracts;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Options are read when first needed, so tests can set them through configuration.
builder.Services.AddSingleton(sp => KrevuOptions.Resolve(sp.GetRequiredService<IConfiguration>()));
builder.WebHost.ConfigureKestrel((ctx, k) =>
{
    // 127.0.0.1 only: nothing else on the network can reach the API.
    var port = KrevuOptions.Resolve(ctx.Configuration).Port;
    k.Listen(IPAddress.Loopback, port);
});

// Logs: JSON lines, redacted, to the console and to <data>/logs.
builder.Logging.ClearProviders();
builder.Services.AddSingleton<ILoggerProvider, JsonLoggerProvider>();
builder.Services.AddSingleton<ILogSink, ConsoleLogSink>();
builder.Services.AddSingleton<ILogSink, FileLogSink>();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddDbContext<KrevuDb>((sp, o) =>
{
    var opts = sp.GetRequiredService<KrevuOptions>();
    Directory.CreateDirectory(opts.DataDir);
    o.UseSqlite($"Data Source={opts.DatabasePath}");
});
builder.Services.AddSingleton<ISecretStore>(sp =>
    sp.GetRequiredService<KrevuOptions>().SecretStore == "windows" && OperatingSystem.IsWindows()
        ? new WindowsCredentialStore()
        : new InMemorySecretStore());
builder.Services.AddScoped<SettingsStore>();

builder.Services.AddHttpClient("worker", c => c.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddSingleton<WorkerLink>();
builder.Services.AddSingleton<WorkerClient>();
builder.Services.AddHostedService<StartupTasks>();
builder.Services.AddSingleton<WorkerSupervisor>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<WorkerSupervisor>());

var app = builder.Build();

var version = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

app.MapGet("/health", async (KrevuDb db, WorkerLink worker, CancellationToken ct) =>
{
    bool dbOk;
    try { dbOk = await db.Database.CanConnectAsync(ct); } catch { dbOk = false; }
    var w = worker.State switch
    {
        WorkerState.Running => HealthReportWorker.Running,
        WorkerState.Starting => HealthReportWorker.Starting,
        WorkerState.Restarting => HealthReportWorker.Restarting,
        WorkerState.Error => HealthReportWorker.Error,
        _ => HealthReportWorker.Stopped,
    };
    var ok = dbOk && w == HealthReportWorker.Running;
    return Wire.Json(new HealthReport
    {
        Status = ok ? HealthReportStatus.Ok : HealthReportStatus.Degraded,
        Api = "ok",
        Database = dbOk ? HealthReportDatabase.Ok : HealthReportDatabase.Error,
        Worker = w,
        Version = version,
    });
});

// Write-only: the key goes to the secret store. No endpoint returns it.
app.MapPut("/api/secrets/model-key", async (HttpRequest req, SettingsStore settings, CancellationToken ct) =>
{
    var body = await Wire.ReadAsync<StoreModelKeyRequest>(req);
    if (body.Problem is not null) return body.Problem;
    await settings.AddModelKeyAsync(body.Value!.Provider, body.Value.Key, ct);
    return Results.NoContent();
});
app.MapDelete("/api/secrets/model-key/{id}", async (string id, SettingsStore settings, CancellationToken ct) =>
    await settings.RemoveModelKeyAsync(id, ct) ? Results.NoContent() : Wire.NotFound($"model key {id}"));

app.Run();

/// <summary>Visible to WebApplicationFactory in the tests.</summary>
public partial class Program;

namespace Krevu.Api
{
    /// <summary>Before the API takes requests: the database is created or migrated.</summary>
    public sealed class StartupTasks(IServiceProvider services, ILogger<StartupTasks> log) : IHostedService
    {
        public async Task StartAsync(CancellationToken ct)
        {
            using var scope = services.CreateScope();
            var opts = scope.ServiceProvider.GetRequiredService<KrevuOptions>();
            var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
            await db.Database.MigrateAsync(ct);
            log.LogInformation("Database ready at {Path}", opts.DatabasePath);
        }

        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
    }
}
