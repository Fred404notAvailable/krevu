using System.Text.Json;
using System.Text.Json.Nodes;
using Krevu.Api.Http;
using Krevu.Api.Sandbox;
using Krevu.Contracts;

namespace Krevu.Api.Services;

/// <summary>
/// Per-project approval rules stored in &lt;DataDir&gt;/approval-rules.json (created only from Settings endpoints).
///
/// Wildcard rules (limited &amp; documented):
///   - Either an exact match (e.g. "dotnet test", "playwright/browser_evaluate", "src/server.ts"), OR
///   - A single trailing "*" after at least 3 non-wildcard characters (e.g. "dotnet test *", "playwright/browser_*", "src/*").
///   - Bare "*", leading "*", mid-string wildcards ("a*b"), "..", absolute paths, secret files, network flags,
///     and any command matched by WorkTools.Denied are rejected when saving and ignored when evaluating.
///
/// Security invariant: rules are ONLY evaluated when a tool request's base policy decision is
/// ToolDecision.NeedsApproval. They NEVER override ToolDecision.Denied, NEVER enable network access,
/// NEVER widen paths outside the workspace, and NEVER allow tools outside the sandbox.
/// </summary>
public sealed class ApprovalRuleService(KrevuOptions options, TimeProvider time)
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly SemaphoreSlim _gate = new(1, 1);

    public static readonly HashSet<string> AllowedTools = new(StringComparer.Ordinal)
    {
        "shell.run", "test.run", "check.run", "fs.write", "fs.patch", "fs.delete", "mcp.call",
    };

    private string StorePath => Path.Combine(options.DataDir, "approval-rules.json");

    private async Task<List<ApprovalRule>> ReadAsync(CancellationToken ct)
    {
        if (!File.Exists(StorePath)) return [];
        var json = await File.ReadAllTextAsync(StorePath, ct);
        return string.IsNullOrWhiteSpace(json) ? [] : (JsonSerializer.Deserialize<List<ApprovalRule>>(json, JsonOpts) ?? []);
    }

    private async Task WriteAsync(List<ApprovalRule> rules, CancellationToken ct)
    {
        Directory.CreateDirectory(options.DataDir);
        var tmp = Path.Combine(options.DataDir, $".rules-{Guid.NewGuid():N}.tmp");
        await File.WriteAllTextAsync(tmp, JsonSerializer.Serialize(rules, JsonOpts), ct);
        File.Move(tmp, StorePath, overwrite: true);
    }

    public static string? ValidatePattern(string tool, string rawPattern)
    {
        if (!AllowedTools.Contains(tool))
            return $"Approval rules apply only to sandbox/approval tools ({string.Join(", ", AllowedTools.Order(StringComparer.Ordinal))}).";

        var pattern = (rawPattern ?? "").Trim();
        if (pattern.Length == 0 || pattern.Length > 240)
            return "Pattern is required (at most 240 characters).";
        if (pattern.Contains('\0') || pattern.Contains('\n') || pattern.Contains('\r'))
            return "Pattern must be a single line without NUL or newline characters.";

        var firstStar = pattern.IndexOf('*');
        if (firstStar >= 0)
        {
            if (firstStar != pattern.Length - 1 || pattern.IndexOf('*', firstStar + 1) >= 0)
                return "Only a single trailing wildcard (*) at the end of the pattern is allowed.";
            if (pattern[..^1].Length < 3)
                return "A wildcard pattern must have at least 3 characters before the trailing *.";
        }

        var sample = pattern.EndsWith('*') ? pattern[..^1] : pattern;
        if (sample.Contains("..", StringComparison.Ordinal) || sample.StartsWith('/') || sample.StartsWith('\\')
            || (sample.Length >= 2 && char.IsLetter(sample[0]) && sample[1] == ':'))
            return "Pattern cannot traverse or target paths outside the workspace.";

        if (tool is "fs.write" or "fs.patch" or "fs.delete")
        {
            var probe = pattern.EndsWith('*') ? $"{sample}probe" : sample;
            var (norm, why) = SandboxPath.Normalize(probe);
            if (norm is null) return $"Invalid sandbox file pattern: {why}";
            if (MentionService.IsSecretPath(norm)) return "Approval rules cannot target secret-like files.";
        }

        if (tool == "shell.run")
        {
            if (WorkTools.Denied(sample) is { } deniedWhy)
                return $"Approval rules cannot allow blocked commands: {deniedWhy}.";
            if (sample.Contains("--network", StringComparison.OrdinalIgnoreCase))
                return "Approval rules cannot enable network access.";
        }

        if (tool == "mcp.call")
        {
            var slash = pattern.IndexOf('/');
            if (slash <= 0 || slash == pattern.Length - 1)
                return "MCP rules use <server>/<tool> (for example playwright/browser_evaluate).";
        }

        return null;
    }

    public async Task<ApprovalRuleList> ListAsync(string? projectId = null, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var all = await ReadAsync(ct);
            var filtered = string.IsNullOrWhiteSpace(projectId)
                ? all
                : all.Where(r => r.ProjectId == projectId).ToList();
            return new ApprovalRuleList { Rules = filtered };
        }
        finally { _gate.Release(); }
    }

    public async Task<(ApprovalRule? Rule, string? Problem)> CreateAsync(SaveApprovalRuleRequest req, CancellationToken ct = default)
    {
        var tool = (req.Tool ?? "").Trim();
        var pattern = (req.Pattern ?? "").Trim();
        if (string.IsNullOrWhiteSpace(req.ProjectId)) return (null, "projectId is required.");
        if (ValidatePattern(tool, pattern) is { } problem) return (null, problem);

        await _gate.WaitAsync(ct);
        try
        {
            var all = await ReadAsync(ct);
            if (all.Any(r => r.ProjectId == req.ProjectId && r.Tool == tool && r.Pattern == pattern))
                return (null, "An approval rule with the same tool and pattern already exists for this project.");
            var created = new ApprovalRule
            {
                Id = $"rule_{Guid.NewGuid():N}"[..13],
                ProjectId = req.ProjectId,
                Tool = tool,
                Pattern = pattern,
                CreatedAt = Clock.Now(time),
            };
            all.Add(created);
            await WriteAsync(all, ct);
            return (created, null);
        }
        finally { _gate.Release(); }
    }

    public async Task<(ApprovalRule? Rule, string? Problem, bool NotFound)> UpdateAsync(string id, SaveApprovalRuleRequest req, CancellationToken ct = default)
    {
        var tool = (req.Tool ?? "").Trim();
        var pattern = (req.Pattern ?? "").Trim();
        if (string.IsNullOrWhiteSpace(req.ProjectId)) return (null, "projectId is required.", false);
        if (ValidatePattern(tool, pattern) is { } problem) return (null, problem, false);

        await _gate.WaitAsync(ct);
        try
        {
            var all = await ReadAsync(ct);
            var idx = all.FindIndex(r => r.Id == id);
            if (idx < 0) return (null, null, true);
            if (all.Where(r => r.Id != id).Any(r => r.ProjectId == req.ProjectId && r.Tool == tool && r.Pattern == pattern))
                return (null, "An approval rule with the same tool and pattern already exists for this project.", false);
            var updated = new ApprovalRule
            {
                Id = all[idx].Id,
                ProjectId = req.ProjectId,
                Tool = tool,
                Pattern = pattern,
                CreatedAt = all[idx].CreatedAt,
            };
            all[idx] = updated;
            await WriteAsync(all, ct);
            return (updated, null, false);
        }
        finally { _gate.Release(); }
    }

    public async Task<bool> DeleteAsync(string id, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var all = await ReadAsync(ct);
            if (all.RemoveAll(r => r.Id == id) == 0) return false;
            await WriteAsync(all, ct);
            return true;
        }
        finally { _gate.Release(); }
    }

    public async Task<ApprovalRule?> MatchAsync(string projectId, string tool, JsonObject args, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(projectId) || !AllowedTools.Contains(tool)) return null;
        var target = ExtractTarget(tool, args);
        if (target is null) return null;

        await _gate.WaitAsync(ct);
        try
        {
            var rules = await ReadAsync(ct);
            return rules.FirstOrDefault(r => r.ProjectId == projectId && r.Tool == tool && ValidatePattern(r.Tool, r.Pattern) is null && Matches(r.Pattern, target));
        }
        finally { _gate.Release(); }
    }

    public static string? ExtractTarget(string tool, JsonObject args)
    {
        static string? Str(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        switch (tool)
        {
            case "shell.run":
            {
                var cmd = Str(args, "command");
                if (string.IsNullOrWhiteSpace(cmd) || WorkTools.Denied(cmd) is not null) return null;
                return cmd.Trim();
            }
            case "test.run":
                return (Str(args, "suite") ?? "").Trim();
            case "check.run":
                return (Str(args, "command") ?? "check").Trim();
            case "fs.write" or "fs.patch" or "fs.delete":
            {
                var raw = Str(args, "path");
                var (norm, _) = SandboxPath.Normalize(raw);
                if (norm is null || MentionService.IsSecretPath(norm)) return null;
                return norm;
            }
            case "mcp.call":
            {
                var srv = Str(args, "server");
                var mtool = Str(args, "tool");
                return !string.IsNullOrWhiteSpace(srv) && !string.IsNullOrWhiteSpace(mtool) ? $"{srv}/{mtool}" : null;
            }
            default:
                return null;
        }
    }

    public static bool Matches(string pattern, string target)
    {
        if (!pattern.EndsWith('*'))
            return string.Equals(pattern, target, StringComparison.Ordinal);
        var prefix = pattern[..^1];
        if (!target.StartsWith(prefix, StringComparison.Ordinal)) return false;
        // Require boundary when matching prefixes like "dotnet test" vs "dotnet test2",
        // or prefix ending cleanly with a separator ('/', ' ', '-', '_').
        if (target.Length == prefix.Length) return true;
        var last = prefix[^1];
        if (last is ' ' or '/' or '-' or '_' or ':') return true;
        var next = target[prefix.Length];
        return next is ' ' or '/' or ':';
    }
}
