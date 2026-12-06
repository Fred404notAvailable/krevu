using System.IO.Compression;
using Krevu.Api.Data;
using Krevu.Api.Http;
using Microsoft.EntityFrameworkCore;

namespace Krevu.Api.Services;

/// <summary>
/// Manages local data safety (Part H.4): retention pruning of finished run screenshots/snapshots
/// and zip backup/restore of the Krevu data directory with zip-slip validation.
/// </summary>
public sealed class DataSafetyService(KrevuOptions options, IServiceScopeFactory scopes, TimeProvider time)
{
    public sealed record PruneResult(int PrunedRuns, int DeletedFiles, long FreedBytes, int RetentionDays);
    public sealed record BackupResult(string ArchivePath, long SizeBytes, int EntryCount);

    public async Task<PruneResult> PruneOldRunsAsync(int retentionDays, CancellationToken ct = default)
    {
        if (retentionDays <= 0)
            return new PruneResult(0, 0, 0, retentionDays);

        var cutoff = time.GetUtcNow().AddDays(-retentionDays);
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
        var runs = await db.Runs.AsNoTracking()
            .Where(r => r.FinishedAt != null && (r.Phase == "done" || r.Phase == "failed" || r.Phase == "stopped"))
            .ToListAsync(ct);

        int prunedRuns = 0, deletedFiles = 0;
        long freedBytes = 0;

        foreach (var run in runs)
        {
            if (!DateTimeOffset.TryParse(run.FinishedAt, out var finishedAt) || finishedAt > cutoff)
                continue;

            var touchedRun = false;
            foreach (var dir in new[] { Path.Combine(options.DataDir, "files", run.Id), Path.Combine(options.DataDir, "snapshots", run.Id) })
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        freedBytes += new FileInfo(file).Length;
                        File.Delete(file);
                        deletedFiles++;
                        touchedRun = true;
                    }
                    catch { }
                }
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
            if (touchedRun) prunedRuns++;
        }

        return new PruneResult(prunedRuns, deletedFiles, freedBytes, retentionDays);
    }

    public BackupResult CreateBackup(string? destinationZipPath = null)
    {
        var backupsDir = Path.Combine(options.DataDir, "backups");
        Directory.CreateDirectory(backupsDir);
        var stamp = time.GetUtcNow().ToString("yyyyMMdd-HHmmss");
        var dest = string.IsNullOrWhiteSpace(destinationZipPath)
            ? Path.Combine(backupsDir, $"krevu-backup-{stamp}.zip")
            : Path.GetFullPath(destinationZipPath);

        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        if (File.Exists(dest)) File.Delete(dest);

        var root = Path.GetFullPath(options.DataDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        int count = 0;
        using (var archive = ZipFile.Open(dest, ZipArchiveMode.Create))
        {
            foreach (var file in Directory.EnumerateFiles(options.DataDir, "*", SearchOption.AllDirectories))
            {
                var full = Path.GetFullPath(file);
                if (full.StartsWith(Path.GetFullPath(backupsDir), StringComparison.OrdinalIgnoreCase)) continue;
                if (full.EndsWith("-wal", StringComparison.OrdinalIgnoreCase) || full.EndsWith("-shm", StringComparison.OrdinalIgnoreCase)) continue;
                var rel = Path.GetRelativePath(root, full).Replace('\\', '/');
                using var src = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var entry = archive.CreateEntry(rel, CompressionLevel.Optimal);
                using var dst = entry.Open();
                src.CopyTo(dst);
                count++;
            }
        }
        return new BackupResult(dest, new FileInfo(dest).Length, count);
    }

    public static int RestoreBackup(string zipPath, string targetDataDir)
    {
        if (!File.Exists(zipPath)) throw new FileNotFoundException("Backup archive not found.", zipPath);
        Directory.CreateDirectory(targetDataDir);
        var root = Path.GetFullPath(targetDataDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

        using var archive = ZipFile.OpenRead(zipPath);
        // Validate every entry before writing any file (zip-slip protection).
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;
            var candidate = Path.GetFullPath(Path.Combine(targetDataDir, entry.FullName));
            if (!candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Unsafe path inside backup archive: {entry.FullName}");
        }

        var restored = 0;
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;
            var dest = Path.GetFullPath(Path.Combine(targetDataDir, entry.FullName));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            using var src = entry.Open();
            using var dst = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None);
            src.CopyTo(dst);
            restored++;
        }
        return restored;
    }
}
