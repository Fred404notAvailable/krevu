using System.Text.Json;
using Krevu.Api.Data;
using Krevu.Api.Http;
using Microsoft.EntityFrameworkCore;

namespace Krevu.Api.Services;

/// <summary>
/// Stores local skill/plan approval outcomes (names and decisions only, never file contents
/// or prompts) when Settings.LearnFromApprovals is enabled (Part E.4).
/// </summary>
public sealed class ApprovalLearningService(IServiceScopeFactory scopes, TimeProvider time)
{
    public const string RowKey = "approval-learning";
    public const int MaxEntries = 50;
    public const int MaxHintChars = 500;

    public sealed record OutcomeRecord(string Kind, string Decision, List<string> Skills, string At);

    public async Task<IReadOnlyList<OutcomeRecord>> ListAsync(CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
        var row = await db.Settings.AsNoTracking().FirstOrDefaultAsync(r => r.Key == RowKey, ct);
        if (row is null) return [];
        try { return JsonSerializer.Deserialize<List<OutcomeRecord>>(row.Json) ?? []; }
        catch { return []; }
    }

    public async Task RecordAsync(string kind, string decision, IEnumerable<string> skillNames, CancellationToken ct = default)
    {
        var cleanSkills = skillNames
            .Select(s => s.Trim())
            .Where(s => s.Length > 0 && s.Length <= 80)
            .Distinct(StringComparer.Ordinal)
            .Take(5)
            .ToList();

        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
        var row = await db.Settings.FindAsync([RowKey], ct);
        var list = row is not null
            ? (JsonSerializer.Deserialize<List<OutcomeRecord>>(row.Json) ?? [])
            : [];
        list.Add(new OutcomeRecord(kind, decision, cleanSkills, Clock.Now(time)));
        if (list.Count > MaxEntries) list = list[^MaxEntries..];
        var json = JsonSerializer.Serialize(list);
        if (row is null) db.Settings.Add(new SettingRow { Key = RowKey, Json = json });
        else row.Json = json;
        await db.SaveChangesAsync(ct);
    }

    public async Task ClearAsync(CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
        var row = await db.Settings.FindAsync([RowKey], ct);
        if (row is not null)
        {
            db.Settings.Remove(row);
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task<string?> BuildHintsAsync(CancellationToken ct = default)
    {
        var list = await ListAsync(ct);
        if (list.Count == 0) return null;
        var counts = new Dictionary<string, (int Approved, int Rejected)>(StringComparer.Ordinal);
        foreach (var item in list)
        {
            foreach (var s in item.Skills)
            {
                counts.TryGetValue(s, out var cur);
                if (item.Decision == "approved" || item.Decision == "approve") cur.Approved++;
                else if (item.Decision == "rejected" || item.Decision == "reject") cur.Rejected++;
                counts[s] = cur;
            }
        }
        if (counts.Count == 0) return null;
        var parts = counts
            .OrderByDescending(kv => kv.Value.Approved - kv.Value.Rejected)
            .Take(8)
            .Select(kv => $"{kv.Key} (+{kv.Value.Approved}/-{kv.Value.Rejected})");
        var summary = "Past skill outcomes: " + string.Join(", ", parts);
        return summary.Length <= MaxHintChars ? summary : summary[..MaxHintChars];
    }
}
