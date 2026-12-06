using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Krevu.Api.Data;
using Krevu.Api.Http;
using Krevu.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Krevu.Api.Services;

/// <summary>
/// Manages versioned custom crew profiles (Part F).
/// Hard invariants enforced at load, save, and runtime:
/// - The built-in tool ceiling per role can only be narrowed, NEVER widened.
/// - Tool gate, cost caps, approval gates, PathGuard, and sandbox policy are never editable here.
/// </summary>
public sealed class CrewProfileService(KrevuOptions options, IServiceScopeFactory scopes, TimeProvider time)
{
    public const string RunProfilesRowKey = "run-crew-profiles";
    public const int MaxInstructionChars = 2000;
    public const int MaxSkillHints = 12;
    public static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    public sealed record AgentProfileDto(string Instructions, List<string> AllowedTools, List<string> SkillHints);

    public sealed record CrewProfileDto(
        string Id,
        string Name,
        int Version,
        bool BuiltIn,
        string UpdatedAt,
        Dictionary<string, AgentProfileDto> Agents);

    public sealed record AgentDiffDto(
        string Agent,
        bool InstructionsChanged,
        List<string> RemovedTools,
        List<string> AddedSkillHints,
        List<string> RemovedSkillHints);

    public sealed record CrewDiffDto(bool Customized, List<AgentDiffDto> Changes);

    public sealed record DryRunStageDto(
        string Agent,
        string RoleSummary,
        List<string> Tools,
        List<string> SkillHints,
        bool WouldWrite,
        bool NeedsApproval);

    public sealed record DryRunResultDto(
        string ProfileId,
        int Version,
        double Cost,
        string Prompt,
        List<DryRunStageDto> Stages);

    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> BuiltInTools =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["prompt_optimizer"] = ["vault.search_skills", "vault.read_skill", "fs.list", "fs.read", "files.text", "files.image"],
            ["architect"] = ["fs.list", "fs.read", "fs.search", "vault.read_skill", "files.text", "files.image"],
            ["developer"] =
            [
                "fs.list", "fs.read", "fs.write", "fs.patch", "fs.delete",
                "shell.run", "check.run", "deps.add", "deps.install", "db.migrate",
                "vault.read_skill", "files.text", "files.image",
            ],
            ["qa"] = ["fs.list", "fs.read", "test.run", "deps.install", "vault.read_skill", "files.text", "files.image", "mcp.call", "serve.start", "serve.stop"],
            ["security"] = ["fs.list", "fs.read", "security.scan", "vault.read_skill"],
            ["review"] = ["fs.list", "fs.read", "sandbox.diff", "vault.read_skill", "files.text", "files.image"],
            ["devops"] = ["fs.list", "fs.read", "sandbox.export", "docs.write", "git.preflight", "git.commit", "vault.read_skill", "deps.install"],
        };

    private static readonly IReadOnlyDictionary<string, string> DefaultInstructions =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["prompt_optimizer"] = "Select relevant vault skills for the prompt without reading secret files.",
            ["architect"] = "Propose a bounded plan listing exact filesAllowed and packages before any code is written.",
            ["developer"] = "Implement each plan task cleanly inside its listed filesAllowed in the offline sandbox.",
            ["qa"] = "Run project tests honestly inside the sandbox and report all failures verbatim.",
            ["security"] = "Run offline security, secret, and dependency licence checks against changed files.",
            ["review"] = "Audit the diff against acceptance criteria using cited changed lines only.",
            ["devops"] = "Export approved changes to the workspace and create a local branch commit on explicit approval.",
        };

    public string ProfilePath => Path.Combine(options.DataDir, "crew-profile.json");

    public CrewProfileDto BuiltInProfile() => new(
        "builtin",
        "Built-in crew",
        1,
        true,
        Clock.Now(time),
        BuiltInTools.ToDictionary(
            kv => kv.Key,
            kv => new AgentProfileDto(DefaultInstructions[kv.Key], [.. kv.Value], []),
            StringComparer.Ordinal));

    public CrewProfileDto Current()
    {
        if (!File.Exists(ProfilePath)) return BuiltInProfile();
        try
        {
            var raw = File.ReadAllText(ProfilePath, Encoding.UTF8);
            var loaded = JsonSerializer.Deserialize<CrewProfileDto>(raw, WebJson);
            if (loaded is null) return BuiltInProfile();
            var (normalized, problem) = ValidateAndNormalize(loaded, keepMetadata: true);
            return normalized ?? BuiltInProfile();
        }
        catch
        {
            return BuiltInProfile();
        }
    }

    public (CrewProfileDto? Profile, string? Problem) Save(CrewProfileDto input)
    {
        var current = Current();
        var (normalized, problem) = ValidateAndNormalize(input, keepMetadata: false, nextVersion: current.Version + 1);
        if (normalized is null) return (null, problem);

        Directory.CreateDirectory(Path.GetDirectoryName(ProfilePath)!);
        File.WriteAllText(ProfilePath, JsonSerializer.Serialize(normalized, WebJson), Encoding.UTF8);
        return (normalized, null);
    }

    public CrewProfileDto ResetToBuiltIn()
    {
        if (File.Exists(ProfilePath)) File.Delete(ProfilePath);
        return BuiltInProfile();
    }

    public (CrewProfileDto? Normalized, string? Problem) ValidateAndNormalize(
        CrewProfileDto input,
        bool keepMetadata = false,
        int nextVersion = 1)
    {
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 80)
            return (null, "Crew profile name must be 1..80 characters.");
        if (input.Agents is null || input.Agents.Count == 0)
            return (null, "Crew profile must define at least one agent.");

        foreach (var key in input.Agents.Keys)
        {
            if (!BuiltInTools.ContainsKey(key))
                return (null, $"Unknown agent role '{key}'. Built-in roles are: {string.Join(", ", BuiltInTools.Keys)}.");
        }

        var normalizedAgents = new Dictionary<string, AgentProfileDto>(StringComparer.Ordinal);
        foreach (var (agent, builtInList) in BuiltInTools)
        {
            if (!input.Agents.TryGetValue(agent, out var spec))
            {
                normalizedAgents[agent] = new AgentProfileDto(DefaultInstructions[agent], [.. builtInList], []);
                continue;
            }
            var instr = (spec.Instructions ?? "").Trim();
            if (instr.Length == 0 || instr.Length > MaxInstructionChars)
                return (null, $"Agent '{agent}' instructions must be 1..{MaxInstructionChars} characters.");
            var tools = (spec.AllowedTools ?? []).Select(t => t.Trim()).Where(t => t.Length > 0).Distinct(StringComparer.Ordinal).ToList();
            var builtInSet = builtInList.ToHashSet(StringComparer.Ordinal);
            foreach (var t in tools)
            {
                if (!builtInSet.Contains(t))
                    return (null, $"Agent '{agent}' cannot add tool '{t}'. Tool lists may only narrow built-in permissions ({string.Join(", ", builtInList)}).");
            }
            var hints = (spec.SkillHints ?? []).Select(s => s.Trim()).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).ToList();
            if (hints.Count > MaxSkillHints || hints.Any(h => h.Length > 80))
                return (null, $"Agent '{agent}' skillHints must have at most {MaxSkillHints} items, each <= 80 chars.");
            normalizedAgents[agent] = new AgentProfileDto(instr, tools, hints);
        }

        var builtIn = BuiltInProfile();
        var isBuiltIn = input.BuiltIn && keepMetadata && input.Id == "builtin";
        if (!keepMetadata)
        {
            var diff = ComputeDiff(new CrewProfileDto("draft", input.Name.Trim(), nextVersion, false, "", normalizedAgents), builtIn);
            isBuiltIn = !diff.Customized && string.Equals(input.Name.Trim(), builtIn.Name, StringComparison.Ordinal);
        }

        if (isBuiltIn)
            return (builtIn, null);

        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(normalizedAgents)));
        var id = keepMetadata && !string.IsNullOrWhiteSpace(input.Id)
            ? input.Id.Trim()
            : $"crew_{Convert.ToHexString(hashBytes)[..8].ToLowerInvariant()}_v{nextVersion}";
        var version = keepMetadata && input.Version >= 1 ? input.Version : Math.Max(1, nextVersion);
        var updatedAt = keepMetadata && !string.IsNullOrWhiteSpace(input.UpdatedAt) ? input.UpdatedAt : Clock.Now(time);
        return (new CrewProfileDto(id, input.Name.Trim(), version, false, updatedAt, normalizedAgents), null);
    }

    public CrewDiffDto ComputeDiff(CrewProfileDto? current = null, CrewProfileDto? baseline = null)
    {
        var cur = current ?? Current();
        var baseProfile = baseline ?? BuiltInProfile();
        var changes = new List<AgentDiffDto>();

        foreach (var (agent, baseSpec) in baseProfile.Agents)
        {
            cur.Agents.TryGetValue(agent, out var curSpec);
            curSpec ??= baseSpec;
            var instrChanged = !string.Equals(curSpec.Instructions.Trim(), baseSpec.Instructions.Trim(), StringComparison.Ordinal);
            var curSet = curSpec.AllowedTools.ToHashSet(StringComparer.Ordinal);
            var removedTools = baseSpec.AllowedTools.Where(t => !curSet.Contains(t)).ToList();
            var addedHints = curSpec.SkillHints.Where(h => !baseSpec.SkillHints.Contains(h, StringComparer.Ordinal)).ToList();
            var removedHints = baseSpec.SkillHints.Where(h => !curSpec.SkillHints.Contains(h, StringComparer.Ordinal)).ToList();
            if (instrChanged || removedTools.Count > 0 || addedHints.Count > 0 || removedHints.Count > 0)
                changes.Add(new AgentDiffDto(agent, instrChanged, removedTools, addedHints, removedHints));
        }
        return new CrewDiffDto(changes.Count > 0, changes);
    }

    /// <summary>Scripted-model $0 dry run previewing the stages and tools touched for a prompt.</summary>
    public DryRunResultDto DryRun(string prompt)
    {
        var profile = Current();
        var trimmed = (prompt ?? "").Trim();
        var stages = new List<DryRunStageDto>();
        foreach (var (agent, tools) in BuiltInTools)
        {
            var spec = profile.Agents.GetValueOrDefault(agent) ?? new AgentProfileDto(DefaultInstructions[agent], [.. tools], []);
            var allowedSet = spec.AllowedTools.ToHashSet(StringComparer.Ordinal);
            var activeTools = tools.Where(allowedSet.Contains).ToList();
            var wouldWrite = agent == "developer" && activeTools.Any(t => t is "fs.write" or "fs.patch" or "fs.delete");
            var needsApproval = agent is "architect" or "devops";
            var summary = string.IsNullOrEmpty(trimmed)
                ? spec.Instructions
                : $"{spec.Instructions} (preview for '{(trimmed.Length > 60 ? trimmed[..60] + "..." : trimmed)}')";
            stages.Add(new DryRunStageDto(agent, summary, activeTools, [.. spec.SkillHints], wouldWrite, needsApproval));
        }
        return new DryRunResultDto(profile.Id, profile.Version, 0.0, trimmed, stages);
    }

    public async Task RecordRunProfileAsync(string runId, string profileId, CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
        var row = await db.Settings.FindAsync([RunProfilesRowKey], ct);
        var map = row is not null
            ? (JsonSerializer.Deserialize<Dictionary<string, string>>(row.Json) ?? new Dictionary<string, string>(StringComparer.Ordinal))
            : new Dictionary<string, string>(StringComparer.Ordinal);
        map[runId] = profileId;
        if (map.Count > 500)
        {
            var keep = map.Keys.TakeLast(500).ToHashSet(StringComparer.Ordinal);
            foreach (var old in map.Keys.Where(k => !keep.Contains(k)).ToList())
                map.Remove(old);
        }
        var json = JsonSerializer.Serialize(map);
        if (row is null) db.Settings.Add(new SettingRow { Key = RunProfilesRowKey, Json = json });
        else row.Json = json;
        await db.SaveChangesAsync(ct);
    }

    public async Task<string?> GetRunProfileIdAsync(string runId, CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
        var row = await db.Settings.AsNoTracking().FirstOrDefaultAsync(r => r.Key == RunProfilesRowKey, ct);
        if (row is null) return null;
        try
        {
            var map = JsonSerializer.Deserialize<Dictionary<string, string>>(row.Json);
            return map is not null && map.TryGetValue(runId, out var id) ? id : null;
        }
        catch { return null; }
    }

    public bool IsToolAllowedForRun(string runId, string agent, string tool)
    {
        var profileId = GetRunProfileIdAsync(runId).GetAwaiter().GetResult();
        if (profileId is null or "builtin") return true;
        var current = Current();
        if (current.Id != profileId) return true;
        if (!BuiltInTools.TryGetValue(agent, out var builtIn)) return false;
        if (!builtIn.Contains(tool, StringComparer.Ordinal)) return false;
        return current.Agents.TryGetValue(agent, out var spec)
            && spec.AllowedTools.Contains(tool, StringComparer.Ordinal);
    }

    public CrewProfileOverride ToContractOverride(CrewProfileDto p) => new()
    {
        Id = p.Id,
        Version = p.Version,
        Agents = p.Agents.Select(kv => new CrewAgentOverride
        {
            Agent = Wire.ParseEnum<AgentId>(kv.Key),
            Instructions = kv.Value.Instructions,
            AllowedTools = [.. kv.Value.AllowedTools],
            SkillHints = [.. kv.Value.SkillHints],
        }).ToList(),
    };
}
