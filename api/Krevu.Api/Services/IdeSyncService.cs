using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Krevu.Api.Sandbox;

namespace Krevu.Api.Services;

/// <summary>
/// Tracks live IDE dirty/saved user edits and agent-edited files per run so:
/// 1) Agents are told which files the user edited on their next task,
/// 2) Agents never overwrite an unsaved IDE edit or an unacknowledged user edit (pausing on conflict),
/// 3) The IDE extension shows files edited by agents.
/// </summary>
public sealed class IdeSyncService(EventHub? hub = null)
{
    private sealed class RunState
    {
        public readonly object Sync = new();
        public readonly HashSet<string> Dirty = new(StringComparer.Ordinal);
        public readonly HashSet<string> UnseenUserSaved = new(StringComparer.Ordinal);
        public readonly List<string> PendingForAgent = [];
        public readonly HashSet<string> AgentEdited = new(StringComparer.Ordinal);
    }

    public sealed record IdeStateSnapshot(IReadOnlyList<string> Dirty, IReadOnlyList<string> PendingForAgent, IReadOnlyList<string> AgentEdited);

    private readonly ConcurrentDictionary<string, RunState> _runs = new();

    private RunState For(string runId) => _runs.GetOrAdd(runId, _ => new RunState());

    public static string? NormalizeRelative(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim().Replace('\\', '/');
        if (trimmed.StartsWith("/workspace/", StringComparison.Ordinal))
            trimmed = trimmed["/workspace/".Length..];
        else if (trimmed == "/workspace")
            return null;
        var (normalized, problem) = SandboxPath.Normalize(trimmed);
        if (problem is not null || string.IsNullOrEmpty(normalized) || normalized == ".") return null;
        if (normalized == ".git" || normalized.StartsWith(".git/", StringComparison.Ordinal)) return null;
        return normalized;
    }

    /// <summary>
    /// Updates dirty buffers and records newly saved user edits from the IDE.
    /// Emits `user.edited` events for newly saved files when <see cref="EventHub"/> is available.
    /// </summary>
    public async Task<IReadOnlyList<string>> ApplyIdeStateAsync(string runId, IEnumerable<string>? dirty, IEnumerable<string>? saved, CancellationToken ct = default)
    {
        var state = For(runId);
        List<string> newlySaved = [];
        lock (state.Sync)
        {
            state.Dirty.Clear();
            foreach (var d in dirty ?? [])
            {
                if (NormalizeRelative(d) is { } norm)
                    state.Dirty.Add(norm);
            }
            foreach (var s in saved ?? [])
            {
                if (NormalizeRelative(s) is not { } norm) continue;
                state.UnseenUserSaved.Add(norm);
                if (!state.PendingForAgent.Contains(norm, StringComparer.Ordinal))
                    state.PendingForAgent.Add(norm);
                newlySaved.Add(norm);
            }
        }
        if (hub is not null)
        {
            foreach (var path in newlySaved)
                await hub.AppendAsync(hub.Make("user.edited", runId, new JsonObject { ["path"] = path }), ct);
        }
        return newlySaved;
    }

    public void RecordAgentEdit(string runId, string path)
    {
        if (NormalizeRelative(path) is not { } norm) return;
        var state = For(runId);
        lock (state.Sync)
        {
            state.AgentEdited.Add(norm);
            state.UnseenUserSaved.Remove(norm);
        }
    }

    public void AcknowledgeAgentRead(string runId, string path)
    {
        if (NormalizeRelative(path) is not { } norm || !_runs.TryGetValue(runId, out var state)) return;
        lock (state.Sync)
        {
            state.UnseenUserSaved.Remove(norm);
        }
    }

    public bool IsConflict(string runId, string path, out string? reason)
    {
        reason = null;
        if (NormalizeRelative(path) is not { } norm || !_runs.TryGetValue(runId, out var state)) return false;
        lock (state.Sync)
        {
            if (state.Dirty.Contains(norm))
            {
                reason = "unsaved edit in the IDE";
                return true;
            }
            if (state.UnseenUserSaved.Contains(norm))
            {
                reason = "user-edited file in the IDE";
                return true;
            }
            return false;
        }
    }

    public IReadOnlyList<string> TakeUserEditsForAgent(string runId)
    {
        if (!_runs.TryGetValue(runId, out var state)) return [];
        lock (state.Sync)
        {
            if (state.PendingForAgent.Count == 0) return [];
            var result = state.PendingForAgent.Distinct(StringComparer.Ordinal).ToList();
            state.PendingForAgent.Clear();
            foreach (var p in result) state.UnseenUserSaved.Remove(p);
            return result;
        }
    }

    public IReadOnlyList<string> GetAgentEdited(string runId)
    {
        if (!_runs.TryGetValue(runId, out var state)) return [];
        lock (state.Sync) return [.. state.AgentEdited.OrderBy(s => s, StringComparer.Ordinal)];
    }

    public IdeStateSnapshot GetSnapshot(string runId)
    {
        if (!_runs.TryGetValue(runId, out var state)) return new([], [], []);
        lock (state.Sync)
        {
            return new(
                [.. state.Dirty.OrderBy(s => s, StringComparer.Ordinal)],
                [.. state.PendingForAgent],
                [.. state.AgentEdited.OrderBy(s => s, StringComparer.Ordinal)]
            );
        }
    }

    public void Clear(string runId) => _runs.TryRemove(runId, out _);
}
