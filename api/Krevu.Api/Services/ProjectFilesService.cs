using System.Text;

namespace Krevu.Api.Services;

public sealed class ProjectFilesService(IPathGuard guard)
{
    public const int MaxReadBytes = 512 * 1024;
    public const int MaxWriteBytes = 512 * 1024;
    public const int MaxListEntries = 500;

    private static readonly HashSet<string> SkippedDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "node_modules", "bin", "obj", ".venv", "dist",
    };

    public sealed record FileEntry(string Path, string Name, string Kind, long? Size);
    public sealed record FileOpResult(bool Ok, int StatusCode, string? Code, string? Message, object? Body = null);

    public FileOpResult List(string projectFolder, string? rel)
    {
        var shown = string.IsNullOrWhiteSpace(rel) ? "." : rel.Trim();
        var check = guard.Check(projectFolder, shown);
        if (!check.Inside || check.FullPath is null)
            return Fail(403, "forbidden", check.Reason);
        if (IsGitOrSecret(shown, out var reason))
            return Fail(403, "forbidden", reason!);
        if (!Directory.Exists(check.FullPath))
            return Fail(404, "not_found", $"Directory not found: {shown}");
        if (HasReparsePoint(projectFolder, check.FullPath))
            return Fail(403, "forbidden", "Symlinks and junctions are not allowed.");

        var entries = new List<FileEntry>();
        var truncated = false;
        foreach (var entry in Directory.EnumerateFileSystemEntries(check.FullPath).Order(StringComparer.Ordinal))
        {
            var info = new FileInfo(entry);
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            var isDir = info.Attributes.HasFlag(FileAttributes.Directory);
            if (isDir && SkippedDirs.Contains(info.Name)) continue;
            var entryRel = Path.GetRelativePath(projectFolder, entry).Replace('\\', '/');
            if (MentionService.IsSecretPath(entryRel)) continue;
            if (entries.Count >= MaxListEntries) { truncated = true; break; }
            entries.Add(new FileEntry(entryRel, info.Name, isDir ? "dir" : "file", isDir ? null : info.Length));
        }
        return Ok(new { path = shown, entries, truncated });
    }

    public FileOpResult Read(string projectFolder, string? rel)
    {
        var (ok, check, norm, err) = ResolveSafe(projectFolder, rel, allowRoot: false);
        if (!ok || check.FullPath is null || norm is null) return err!;
        if (!File.Exists(check.FullPath))
            return Fail(404, "not_found", $"File not found: {norm}");
        var info = new FileInfo(check.FullPath);
        if (info.Length > MaxReadBytes)
            return Fail(400, "invalid_body", $"{norm} exceeds the {MaxReadBytes / 1024} KiB limit.");
        var bytes = File.ReadAllBytes(check.FullPath);
        if (bytes.Contains((byte)0))
            return Fail(400, "invalid_body", $"{norm} appears to be a binary file.");
        return Ok(new { path = norm, content = Encoding.UTF8.GetString(bytes), size = bytes.Length });
    }

    public FileOpResult Write(string projectFolder, string? rel, string? content)
    {
        if (content is null) return Fail(400, "invalid_body", "content is required.");
        var (ok, check, norm, err) = ResolveSafe(projectFolder, rel, allowRoot: false);
        if (!ok || check.FullPath is null || norm is null) return err!;
        if (Directory.Exists(check.FullPath))
            return Fail(409, "conflict", $"{norm} is a directory.");
        var bytes = Encoding.UTF8.GetBytes(content);
        if (bytes.Length > MaxWriteBytes)
            return Fail(400, "invalid_body", $"Content exceeds the {MaxWriteBytes / 1024} KiB limit.");
        var parent = Path.GetDirectoryName(check.FullPath)!;
        if (!EnsureSafeParentDirectories(projectFolder, parent))
            return Fail(403, "forbidden", "Symlink parent directory is not allowed.");
        var created = !File.Exists(check.FullPath);
        File.WriteAllBytes(check.FullPath, bytes);
        return Ok(new { path = norm, created, bytes = bytes.Length });
    }

    public FileOpResult MoveOrRename(string projectFolder, string? fromRel, string? toRel, bool overwrite = false)
    {
        var (okFrom, checkFrom, normFrom, errFrom) = ResolveSafe(projectFolder, fromRel, allowRoot: false);
        if (!okFrom || checkFrom.FullPath is null || normFrom is null) return errFrom!;
        var (okTo, checkTo, normTo, errTo) = ResolveSafe(projectFolder, toRel, allowRoot: false);
        if (!okTo || checkTo.FullPath is null || normTo is null) return errTo!;
        if (!File.Exists(checkFrom.FullPath))
            return Fail(404, "not_found", $"Source file not found: {normFrom}");
        if (File.Exists(checkTo.FullPath) && !overwrite)
            return Fail(409, "conflict", $"Target already exists: {normTo}");
        if (Directory.Exists(checkTo.FullPath))
            return Fail(409, "conflict", $"Target {normTo} is a directory.");
        var parent = Path.GetDirectoryName(checkTo.FullPath)!;
        if (!EnsureSafeParentDirectories(projectFolder, parent))
            return Fail(403, "forbidden", "Symlink parent directory is not allowed.");
        File.Move(checkFrom.FullPath, checkTo.FullPath, overwrite);
        return Ok(new { from = normFrom, to = normTo });
    }

    public FileOpResult Delete(string projectFolder, string? rel)
    {
        var (ok, check, norm, err) = ResolveSafe(projectFolder, rel, allowRoot: false);
        if (!ok || check.FullPath is null || norm is null) return err!;
        if (!File.Exists(check.FullPath))
            return Fail(404, "not_found", $"File not found: {norm}");
        File.Delete(check.FullPath);
        return Ok(new { path = norm, deleted = true });
    }

    private (bool Ok, PathCheck Check, string? Norm, FileOpResult? Err) ResolveSafe(string projectFolder, string? raw, bool allowRoot)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return (false, default, null, Fail(400, "invalid_body", "path is required."));
        var trimmed = raw.Trim();
        var check = guard.Check(projectFolder, trimmed);
        if (!check.Inside || check.FullPath is null)
            return (false, check, null, Fail(403, "forbidden", check.Reason));
        var norm = Path.GetRelativePath(projectFolder, check.FullPath).Replace('\\', '/');
        if (!allowRoot && (norm == "." || string.IsNullOrEmpty(norm)))
            return (false, check, null, Fail(403, "forbidden", "Cannot target project root."));
        if (IsGitOrSecret(norm, out var reason))
            return (false, check, null, Fail(403, "forbidden", reason!));
        if (HasReparsePoint(projectFolder, check.FullPath))
            return (false, check, null, Fail(403, "forbidden", "Symlinks and junctions are not allowed."));
        return (true, check, norm, null);
    }

    private static bool IsGitOrSecret(string norm, out string? reason)
    {
        var clean = norm.Replace('\\', '/').Trim('/');
        if (clean.Split('/').Any(seg => seg.Equals(".git", StringComparison.OrdinalIgnoreCase)))
        {
            reason = ".git paths are not editable.";
            return true;
        }
        if (MentionService.IsSecretPath(clean))
        {
            reason = $"{clean}: secret-like files cannot be read or written.";
            return true;
        }
        reason = null;
        return false;
    }

    private static bool HasReparsePoint(string root, string fullPath)
    {
        var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        var cur = Path.GetFullPath(fullPath);
        while (cur.Length >= rootFull.Length)
        {
            if (File.Exists(cur) && File.GetAttributes(cur).HasFlag(FileAttributes.ReparsePoint)) return true;
            if (Directory.Exists(cur) && new DirectoryInfo(cur).Attributes.HasFlag(FileAttributes.ReparsePoint)) return true;
            if (string.Equals(cur, rootFull, StringComparison.OrdinalIgnoreCase)) break;
            var parent = Path.GetDirectoryName(cur);
            if (parent is null || parent == cur) break;
            cur = parent;
        }
        return false;
    }

    private static bool EnsureSafeParentDirectories(string root, string targetParent)
    {
        var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        if (HasReparsePoint(rootFull, targetParent)) return false;
        Directory.CreateDirectory(targetParent);
        return !HasReparsePoint(rootFull, targetParent);
    }

    private static FileOpResult Ok(object body) => new(true, StatusCodes.Status200OK, null, null, body);
    private static FileOpResult Fail(int status, string code, string message) => new(false, status, code, message);
}
