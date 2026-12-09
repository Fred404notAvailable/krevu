using System.Text.Json;
using Krevu.Api.Data;
using Krevu.Api.Http;
using Krevu.Api.Sandbox;
using Microsoft.EntityFrameworkCore;

namespace Krevu.Api.Services;

/// <summary>
/// Person-defined pre/post tool hooks configured ONLY from Settings (Part E.6).
/// Executed inside the run's --network none sandbox container; failures are logged
/// cleanly and can NEVER change a ToolPolicy decision or cost cap.
/// </summary>
public sealed class HookService(IServiceScopeFactory scopes, TimeProvider time, ILogger<HookService> log)
{
    public const string RowKey = "hooks";
    public const int MaxHooks = 20;

    public sealed record HookSpec(string Id, string Phase, string ToolPattern, string Command, string CreatedAt);

    public async Task<IReadOnlyList<HookSpec>> ListAsync(CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
        var row = await db.Settings.AsNoTracking().FirstOrDefaultAsync(r => r.Key == RowKey, ct);
        if (row is null) return [];
        try { return JsonSerializer.Deserialize<List<HookSpec>>(row.Json) ?? []; }
        catch { return []; }
    }

    public async Task<(HookSpec? Created, string? Problem)> CreateAsync(string? phase, string? toolPattern, string? command, CancellationToken ct = default)
    {
        if (phase is not ("pre" or "post"))
            return (null, "phase must be 'pre' or 'post'.");
        if (string.IsNullOrWhiteSpace(toolPattern) || toolPattern.Length > 64)
            return (null, "toolPattern must be 1..64 characters.");
        if (string.IsNullOrWhiteSpace(command) || command.Length > 500)
            return (null, "command must be 1..500 characters.");
        if (WorkTools.Denied(command) is { } deniedReason)
            return (null, $"Hook command refused: {deniedReason}");

        var list = (await ListAsync(ct)).ToList();
        if (list.Count >= MaxHooks)
            return (null, $"At most {MaxHooks} hooks may be registered.");

        var item = new HookSpec(Wire.NewId("hook"), phase, toolPattern.Trim(), command.Trim(), Clock.Now(time));
        list.Add(item);

        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
        var row = await db.Settings.FindAsync([RowKey], ct);
        var json = JsonSerializer.Serialize(list);
        if (row is null) db.Settings.Add(new SettingRow { Key = RowKey, Json = json });
        else row.Json = json;
        await db.SaveChangesAsync(ct);
        return (item, null);
    }

    public async Task<bool> DeleteAsync(string id, CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
        var row = await db.Settings.FindAsync([RowKey], ct);
        if (row is null) return false;
        var list = JsonSerializer.Deserialize<List<HookSpec>>(row.Json) ?? [];
        var removed = list.RemoveAll(h => h.Id == id);
        if (removed == 0) return false;
        row.Json = JsonSerializer.Serialize(list);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public static bool Matches(string pattern, string tool)
    {
        if (pattern == "*") return true;
        if (pattern.EndsWith('*'))
            return tool.StartsWith(pattern[..^1], StringComparison.Ordinal);
        return string.Equals(pattern, tool, StringComparison.Ordinal);
    }

    /// <summary>Runs matching hooks inside the run's offline sandbox. Never throws or alters policy.</summary>
    public async Task RunPhaseAsync(SandboxService? sandbox, string runId, string phase, string tool, CancellationToken ct)
    {
        if (sandbox is null || !sandbox.Exists(runId)) return;
        var hooks = await ListAsync(ct);
        foreach (var h in hooks)
        {
            if (h.Phase != phase || !Matches(h.ToolPattern, tool)) continue;
            try
            {
                var r = await sandbox.ExecAsync(runId, h.Command, TimeSpan.FromSeconds(15), network: false, ct);
                if (r.ExitCode != 0)
                    log.LogWarning("Hook {HookId} ({Phase} {Tool}) exited {Code}", h.Id, phase, tool, r.ExitCode);
            }
            catch (Exception e)
            {
                log.LogWarning("Hook {HookId} ({Phase} {Tool}) failed: {Message}", h.Id, phase, tool, e.Message);
            }
        }
    }
}
