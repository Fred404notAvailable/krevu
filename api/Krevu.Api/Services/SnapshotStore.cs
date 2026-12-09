using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Krevu.Api.Http;
using Krevu.Api.Sandbox;
using Krevu.Contracts;

namespace Krevu.Api.Services;

/// <summary>
/// Size-capped per-step workspace snapshots stored inside Krevu's data folder
/// so a person can rewind a run's sandbox copy to the state after any completed step.
/// Never touches the real project folder.
/// </summary>
public sealed class SnapshotStore(KrevuOptions options, SandboxService sandbox, EventHub hub, IWorkerCommands? worker = null, ILogger<SnapshotStore>? log = null)
{
    public const int MaxFileBytes = 256 * 1024;
    public const int MaxSnapshotBytes = 4 * 1024 * 1024;
    public const int MaxRunBytes = 16 * 1024 * 1024;
    public const int MaxSnapshotsPerRun = 20;

    public sealed record SnapshotSummary(string Id, int Seq, string Step, string At, int FileCount, long TotalBytes);
    private sealed record SnapshotManifest(string Id, int Seq, string Step, string At, int FileCount, long TotalBytes, Dictionary<string, string> Files);
    public sealed record RewindOutcome(bool Ok, int StatusCode, string? Code, string? Message, SnapshotSummary? Restored = null);

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();
    private SemaphoreSlim LockFor(string runId) => _locks.GetOrAdd(runId, _ => new SemaphoreSlim(1, 1));
    private string RunDir(string runId) => Path.Combine(options.DataDir, "snapshots", runId);

    public IReadOnlyList<SnapshotSummary> List(string runId)
    {
        var dir = RunDir(runId);
        if (!Directory.Exists(dir)) return [];
        var list = new List<SnapshotSummary>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            try
            {
                var m = JsonSerializer.Deserialize<SnapshotManifest>(File.ReadAllText(file));
                if (m is not null) list.Add(new(m.Id, m.Seq, m.Step, m.At, m.FileCount, m.TotalBytes));
            }
            catch { }
        }
        return [.. list.OrderBy(s => s.Seq)];
    }

    public async Task CaptureFromSandboxAsync(string runId, int seq, string step, string at, CancellationToken ct = default)
    {
        if (!sandbox.Exists(runId)) return;
        IReadOnlyDictionary<string, byte[]> files;
        try { files = await sandbox.SnapshotWorkspaceAsync(runId, MaxFileBytes, MaxSnapshotBytes, ct); }
        catch (Exception e) { log?.LogDebug("Snapshot capture skipped for {RunId}: {Error}", runId, e.Message); return; }

        await SaveSnapshotAsync(runId, seq, step, at, files, ct);
    }

    public async Task<SnapshotSummary?> SaveSnapshotAsync(string runId, int seq, string step, string at, IReadOnlyDictionary<string, byte[]> files, CancellationToken ct = default)
    {
        var sem = LockFor(runId);
        await sem.WaitAsync(ct);
        try
        {
            long totalBytes = 0;
            var encoded = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (rel, bytes) in files.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                if (IdeSyncService.NormalizeRelative(rel) is not { } clean) continue;
                if (bytes.Length > MaxFileBytes) continue;
                if (totalBytes + bytes.Length > MaxSnapshotBytes) break;
                encoded[clean] = Convert.ToBase64String(bytes);
                totalBytes += bytes.Length;
            }

            var id = $"snap_{seq:D4}";
            var manifest = new SnapshotManifest(id, seq, step, at, encoded.Count, totalBytes, encoded);
            var dir = RunDir(runId);
            Directory.CreateDirectory(dir);
            var target = Path.Combine(dir, $"{id}.json");
            File.WriteAllText(target, JsonSerializer.Serialize(manifest));
            EnforceRunCap(dir);
            return new(manifest.Id, manifest.Seq, manifest.Step, manifest.At, manifest.FileCount, manifest.TotalBytes);
        }
        finally { sem.Release(); }
    }

    public async Task<RewindOutcome> RewindAsync(string runId, string projectFolder, string snapshotId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(snapshotId) || snapshotId.Contains("..") || snapshotId.Contains('/') || snapshotId.Contains('\\'))
            return new(false, StatusCodes.Status400BadRequest, "invalid_body", "Valid snapshotId is required.");

        var file = Path.Combine(RunDir(runId), $"{snapshotId}.json");
        if (!File.Exists(file))
            return new(false, StatusCodes.Status404NotFound, "not_found", $"Snapshot {snapshotId} was not found.");

        SnapshotManifest? manifest;
        try { manifest = JsonSerializer.Deserialize<SnapshotManifest>(File.ReadAllText(file)); }
        catch { return new(false, StatusCodes.Status500InternalServerError, "internal", "Snapshot manifest is corrupt."); }
        if (manifest is null) return new(false, StatusCodes.Status404NotFound, "not_found", $"Snapshot {snapshotId} was not found.");

        var targetFiles = manifest.Files.ToDictionary(kv => kv.Key, kv => Convert.FromBase64String(kv.Value), StringComparer.Ordinal);
        await sandbox.RestoreWorkspaceSnapshotAsync(runId, projectFolder, targetFiles, ct);

        var detail = $"Rewound sandbox to step '{manifest.Step}' (seq {manifest.Seq}). Review changes and Continue or Stop.";
        await hub.AppendAsync(hub.Make("run.paused", runId, new JsonObject { ["reason"] = "user", ["detail"] = detail }), ct);
        if (worker is not null)
        {
            var pauseCmd = KrevuJson.Read<WorkerCommand>(new JsonObject
            {
                ["contractVersion"] = Contract.Version,
                ["type"] = "pause_run",
                ["runId"] = runId,
            }.ToJsonString());
            await worker.SendAsync(pauseCmd, ct);
        }

        return new(true, StatusCodes.Status200OK, null, null,
            new(manifest.Id, manifest.Seq, manifest.Step, manifest.At, manifest.FileCount, manifest.TotalBytes));
    }

    private static void EnforceRunCap(string dir)
    {
        var files = Directory.EnumerateFiles(dir, "*.json")
            .Select(f => new FileInfo(f))
            .OrderBy(f => f.Name, StringComparer.Ordinal)
            .ToList();
        while (files.Count > MaxSnapshotsPerRun || files.Sum(f => f.Length) > MaxRunBytes)
        {
            if (files.Count <= 1) break;
            var remove = files.Count > 2 ? files[1] : files[0];
            files.Remove(remove);
            try { remove.Delete(); } catch { break; }
        }
    }
}
