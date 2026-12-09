using System.Net;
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
    // 127.0.0.1 by default; KREVU_API_HOST=0.0.0.0 in containers/EC2/Kubernetes.
    var opts = KrevuOptions.Resolve(ctx.Configuration);
    var ip = opts.Host is "0.0.0.0" or "*" or "+" ? IPAddress.Any
        : opts.Host is "::" ? IPAddress.IPv6Any
        : IPAddress.Parse(opts.Host);
    k.Listen(ip, opts.Port);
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
{
    var opts = sp.GetRequiredService<KrevuOptions>();
    return opts.SecretStore switch
    {
        "windows" when OperatingSystem.IsWindows() => new WindowsCredentialStore(),
        "file" => new FileSecretStore(opts.DataDir),
        _ => new InMemorySecretStore(),
    };
});
builder.Services.AddScoped<SettingsStore>();
builder.Services.AddScoped<ProjectService>();
builder.Services.AddScoped<ProjectNotesService>();
builder.Services.AddSingleton<MentionService>();
builder.Services.AddSingleton<TemplateService>();
builder.Services.AddSingleton<ApprovalRuleService>();
builder.Services.AddScoped<AttachmentService>();
builder.Services.AddScoped<ChatService>();
builder.Services.AddSingleton<RunQueueService>();
builder.Services.AddScoped<RunService>();
builder.Services.AddScoped<TraceService>();
builder.Services.AddSingleton<EventHub>();
builder.Services.AddSingleton(sp =>
{
    var o = sp.GetRequiredService<KrevuOptions>();
    return new PathGuard(PathGuard.LoadForbiddenRoots(o.VaultConfig, o.RepoRoot));
});
builder.Services.AddSingleton<IPathGuard>(sp => sp.GetRequiredService<PathGuard>());
builder.Services.AddSingleton(sp => new ReadOnlyTools(sp.GetRequiredService<KrevuOptions>().Vault));
builder.Services.AddSingleton<ToolPolicy>();
builder.Services.AddSingleton<WorkTools>();
builder.Services.AddSingleton<GitTools>();
// The sandbox (docs/sandbox.md): one Docker container per run, through the docker CLI.
builder.Services.AddSingleton(sp => new Krevu.Api.Sandbox.DockerCli());
builder.Services.AddSingleton(sp => Krevu.Api.Sandbox.SandboxOptionsFrom.Config(sp.GetRequiredService<IConfiguration>(), sp.GetRequiredService<KrevuOptions>()));
builder.Services.AddSingleton<Krevu.Api.Sandbox.SandboxService>();
builder.Services.AddSingleton<ProjectFilesService>();
builder.Services.AddSingleton<LicencePolicy>();
builder.Services.AddSingleton<ApprovalLearningService>();
builder.Services.AddSingleton<HookService>();
builder.Services.AddSingleton<CrewProfileService>();
builder.Services.AddSingleton<DataSafetyService>();
builder.Services.AddSingleton<SnapshotStore>();
builder.Services.AddSingleton<PasscodeService>();
builder.Services.AddSingleton<UserAuthService>();
builder.Services.AddSingleton<IdeSyncService>();
builder.Services.AddSingleton<IIdeCompleter, WorkerIdeCompleter>();
builder.Services.AddSingleton<IdeCompletionService>();
builder.Services.AddSingleton<IdeProxy>();
builder.Services.AddSingleton<PreviewHostService>();
// Phase 7: the MCP host (docs/mcp-host.md): approved servers only, run inside the sandbox, reached through the tool gate.
builder.Services.AddSingleton<Krevu.Api.Mcp.IMcpRegistry>(sp => new Krevu.Api.Mcp.McpRegistry(sp.GetRequiredService<KrevuOptions>().Vault));
builder.Services.AddSingleton<Krevu.Api.Mcp.IMcpLauncher, Krevu.Api.Mcp.DockerMcpLauncher>();
builder.Services.AddSingleton<Krevu.Api.Mcp.McpHost>();
builder.Services.AddSingleton<Krevu.Api.Mcp.RunFiles>();

builder.Services.AddHttpClient("worker", c => c.Timeout = TimeSpan.FromSeconds(60))
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { UseProxy = false });
// The key test's one tiny call; its own timeout comes from config/model.json.
builder.Services.AddHttpClient("model", c => c.Timeout = Timeout.InfiniteTimeSpan);
builder.Services.AddScoped<ModelKeyTest>();
builder.Services.AddSingleton<WorkerLink>();
builder.Services.AddSingleton<IWorkerCommands, WorkerClient>();
builder.Services.AddHostedService<StartupTasks>();
builder.Services.AddHostedService<SandboxReaperService>();
builder.Services.AddSingleton<WorkerSupervisor>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<WorkerSupervisor>());

builder.Services.AddSingleton<HttpMetricsCollector>();
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .SetIsOriginAllowed(origin => KrevuOptions.Resolve(builder.Configuration).AllowedOrigins
        .Any(a => string.Equals(a.TrimEnd('/'), origin.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)))
    .AllowAnyHeader().AllowAnyMethod().AllowCredentials()));

var app = builder.Build();
if (args.Contains("--reset-passcode", StringComparer.OrdinalIgnoreCase))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
    await db.Database.MigrateAsync();
    var removed = await PasscodeService.ResetFromCliAsync(db);
    Console.WriteLine(removed ? "Local passcode cleared." : "No local passcode was set.");
    return;
}
// Capture size-capped sandbox snapshots after completed agent/test/gate steps for rewind (Part C).
{
    var hub = app.Services.GetRequiredService<EventHub>();
    var snaps = app.Services.GetRequiredService<SnapshotStore>();
    hub.Stored += async (runId, ev) =>
    {
        var type = (string?)ev["type"];
        if (type is "agent.finished" or "tests.passed" or "tests.failed" or "gate.opened")
        {
            var seq = ev["seq"]?.GetValue<int>() ?? 0;
            var p = ev["payload"] as System.Text.Json.Nodes.JsonObject;
            var step = type switch
            {
                "agent.finished" => $"agent:{p?["agent"]?.GetValue<string>() ?? "step"}",
                "gate.opened" => $"gate:{p?["kind"]?.GetValue<string>() ?? "gate"}",
                _ => type,
            };
            var at = (string?)ev["at"] ?? DateTimeOffset.UtcNow.ToString("O");
            await snaps.CaptureFromSandboxAsync(runId, seq, step, at);
        }
    };
}
app.UseMiddleware<HttpMetricsMiddleware>();
app.UseMiddleware<Guards>();
app.UseCors();
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });
app.MapKrevu();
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
            await scope.ServiceProvider.GetRequiredService<UserAuthService>().EnsureSeededAdminAsync(ct);

            // Runs that were mid-step when the API last stopped become interrupted (they resume when the
            // worker is ready); runs waiting at a gate stay as they are.
            await scope.ServiceProvider.GetRequiredService<RunService>()
                .InterruptActiveAsync("Krevu stopped while this run was in progress.", ct);

            // Sandbox containers this API left behind (a crash, a stop) are orphans: no run owns them now.
            await RemoveOrphanSandboxes(ct);

            // Which MCP servers load (approved by a person in the vault's registry, enabled by Krevu), and why not the others.
            var mcp = services.GetRequiredService<Krevu.Api.Mcp.McpHost>();
            mcp.CheckAll();
            // A sandbox that goes (finish, stop, cost cap, a restart) takes the run's MCP sessions with it.
            services.GetRequiredService<Krevu.Api.Sandbox.SandboxService>().Destroyed += runId => mcp.StopRunAsync(runId);

            // The crew's chat messages follow the events.
            var hub = services.GetRequiredService<EventHub>();
            hub.Stored += async (runId, e) =>
            {
                using var s = services.CreateScope();
                await s.ServiceProvider.GetRequiredService<ChatService>().SayForEventAsync(runId, e);
            };

            // A run that ends takes its sandbox with it (docs/sandbox.md). An interrupted run keeps
            // it: it continues when the worker is ready (and is rebuilt if the API restarted).
            hub.Stored += async (runId, e) =>
            {
                var type = (string?)e["type"];
                var ends = type is "run.finished" or "run.stopped" || (type == "run.failed" && (string?)e["payload"]?["reason"] != "interrupted");
                if (!ends) return;
                try
                {
                    await services.GetRequiredService<Krevu.Api.Sandbox.SandboxService>().DestroyAsync(runId);
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or OperationCanceledException)
                {
                    log.LogWarning("Could not remove the sandbox of {RunId}: {Error}", runId, ex.Message);
                }
            };

            // Drain any queued runs whenever an active run completes, pauses, or stops at a gate.
            hub.Stored += async (_, e) =>
            {
                var type = (string?)e["type"];
                if (type is "run.finished" or "run.failed" or "run.stopped" or "run.paused" or "gate.opened")
                    await services.GetRequiredService<RunQueueService>().DrainAsync(services);
            };

            // A worker that is ready picks up the runs a restart left waiting or interrupted.
            services.GetRequiredService<WorkerLink>().Ready += launch => Task.Run(async () =>
            {
                try
                {
                    using var s = services.CreateScope();
                    await s.ServiceProvider.GetRequiredService<RunService>().RecoverAfterRestartAsync();
                }
                catch (Exception e) when (e is ObjectDisposedException or OperationCanceledException) { }
            });

            // A worker that dies interrupts the runs that were mid-step; they continue on its next launch.
            services.GetRequiredService<WorkerLink>().Exited += launch => Task.Run(async () =>
            {
                try
                {
                    using var s = services.CreateScope();
                    await s.ServiceProvider.GetRequiredService<RunService>().InterruptActiveAsync("The worker stopped while this run was in progress.");
                }
                catch (Exception e) when (e is ObjectDisposedException or OperationCanceledException) { }
            });
        }

        /// <summary>On shutdown too: a run that continues after a restart rebuilds its container (docs/sandbox.md).</summary>
        // Not the host's token: a cancelled shutdown would cut docker rm off and leave a stopped container behind.
        // Each docker call has its own time limit.
        public Task StopAsync(CancellationToken ct) => RemoveOrphanSandboxes(CancellationToken.None);

        private async Task RemoveOrphanSandboxes(CancellationToken ct)
        {
            try
            {
                await services.GetRequiredService<Krevu.Api.Sandbox.SandboxService>().CleanupOrphansAsync(ct);
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or OperationCanceledException)
            {
                log.LogWarning("Could not check for sandbox containers: {Error}", e.Message);
            }
        }
    }

    /// <summary>Periodically removes exited/orphaned sandbox containers whose run is no longer active.</summary>
    public sealed class SandboxReaperService(IServiceProvider services, ILogger<SandboxReaperService> log) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
            try
            {
                while (await timer.WaitForNextTickAsync(stoppingToken))
                {
                    try
                    {
                        var sb = services.GetRequiredService<Krevu.Api.Sandbox.SandboxService>();
                        if (!await sb.AvailableAsync(stoppingToken)) continue;
                        using var scope = services.CreateScope();
                        var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
                        var activeIds = (await db.Runs.AsNoTracking()
                            .Where(r => !RunState.Finished.Contains(r.Phase))
                            .Select(r => r.Id)
                            .ToListAsync(stoppingToken)).ToHashSet(StringComparer.Ordinal);
                        await sb.PruneStaleAsync(activeIds, stoppingToken);
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        log.LogWarning("Sandbox reaper sweep failed: {Error}", e.Message);
                    }
                }
            }
            catch (OperationCanceledException) { }
        }
    }
}
