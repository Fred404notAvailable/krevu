using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Krevu.Contracts;

namespace Krevu.Api.Services;

/// <summary>
/// File and folder search for @ mentions plus reference resolution (path + sha256, never content).
/// Skips forbidden roots, build/dependency folders, binary files, and secret-like files (.env, *.key, *.pem, credentials).
/// </summary>
public sealed partial class MentionService(PathGuard guard)
{
    public const int DefaultSearchLimit = 50;
    public const int MaxScanEntries = 4000;
    public const int MaxMentionsPerRun = 20;

    private static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "node_modules", "bin", "obj", ".venv", "venv", "dist", "build", "target", "out",
        ".next", ".nuxt", "__pycache__", ".pytest_cache", ".mypy_cache", ".vs", ".idea", "coverage",
    };

    private static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".ico", ".bmp", ".svgz",
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx",
        ".zip", ".tar", ".gz", ".7z", ".rar",
        ".exe", ".dll", ".so", ".dylib", ".pdb", ".wasm", ".db", ".sqlite", ".sqlite3",
        ".woff", ".woff2", ".ttf", ".eot", ".mp3", ".mp4", ".wav", ".avi", ".mov",
    };

    [GeneratedRegex(@"^(id_(rsa|ed25519|dsa|ecdsa).*|service-account.*\.json|firebase-adminsdk.*\.json|\.npmrc|\.pypirc|\.netrc|\.htpasswd)$", RegexOptions.IgnoreCase)]
    private static partial Regex SecretFilePattern();

    /// <summary>True for files that look like secrets (.env, *.key, *.pem, credentials, private keys).</summary>
    public static bool IsSecretPath(string relPath)
    {
        var norm = relPath.Replace('\\', '/').TrimStart('/');
        if (norm.Length == 0) return false;
        foreach (var seg in norm.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (seg.Equals(".env", StringComparison.OrdinalIgnoreCase) || seg.StartsWith(".env.", StringComparison.OrdinalIgnoreCase))
                return true;
            if (seg.Contains("credential", StringComparison.OrdinalIgnoreCase) || seg.Contains("secret", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        var name = Path.GetFileName(norm);
        var ext = Path.GetExtension(name);
        if (ext is ".key" or ".pem" or ".p12" or ".pfx" or ".jks" or ".keystore" or ".crt" or ".cer" or ".der"
            || ext.Equals(".key", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".pem", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".p12", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".pfx", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".jks", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".keystore", StringComparison.OrdinalIgnoreCase))
            return true;
        return SecretFilePattern().IsMatch(name);
    }

    public static bool IsBinaryFile(string fullPath, long length)
    {
        if (BinaryExtensions.Contains(Path.GetExtension(fullPath))) return true;
        if (length > ReadOnlyTools.MaxFileBytes) return true;
        try
        {
            Span<byte> probe = stackalloc byte[Math.Min((int)length, ReadOnlyTools.BinaryProbeBytes)];
            if (probe.Length == 0) return false;
            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var read = fs.Read(probe);
            return probe[..read].IndexOf((byte)0) >= 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    public ProjectMentionList Search(string projectFolder, string query, int limit = DefaultSearchLimit)
    {
        if (guard.WorkspaceProblem(projectFolder) is not null || !Directory.Exists(projectFolder))
            return new ProjectMentionList { Entries = [], Truncated = false };

        var cap = Math.Clamp(limit, 1, 200);
        var q = (query ?? "").Trim().Replace('\\', '/');
        var matches = new List<ProjectMentionEntry>();
        var stack = new Stack<string>([projectFolder]);
        var scanned = 0;

        while (stack.Count > 0 && scanned < MaxScanEntries)
        {
            var dir = stack.Pop();
            IEnumerable<string> items;
            try { items = Directory.EnumerateFileSystemEntries(dir).Order(StringComparer.OrdinalIgnoreCase).ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }

            foreach (var entry in items)
            {
                if (++scanned > MaxScanEntries) break;
                var rel = Path.GetRelativePath(projectFolder, entry).Replace('\\', '/');
                var name = Path.GetFileName(entry);
                var isDir = Directory.Exists(entry);

                if (isDir)
                {
                    if (SkipDirs.Contains(name)) continue;
                    var check = guard.Check(projectFolder, rel);
                    if (!check.Inside) continue;
                    stack.Push(entry);
                    if (Matches(rel, q))
                        matches.Add(new ProjectMentionEntry { Path = rel, Kind = ProjectMentionEntryKind.Folder });
                }
                else
                {
                    if (IsSecretPath(rel)) continue;
                    var check = guard.Check(projectFolder, rel);
                    if (!check.Inside) continue;
                    var info = new FileInfo(entry);
                    if (IsBinaryFile(entry, info.Length)) continue;
                    if (Matches(rel, q))
                        matches.Add(new ProjectMentionEntry { Path = rel, Kind = ProjectMentionEntryKind.File });
                }
            }
        }

        var ordered = matches
            .OrderByDescending(m => q.Length > 0 && Path.GetFileName(m.Path).StartsWith(q, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(m => q.Length > 0 && m.Path.StartsWith(q, StringComparison.OrdinalIgnoreCase))
            .ThenBy(m => m.Kind == ProjectMentionEntryKind.Folder ? 0 : 1)
            .ThenBy(m => m.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new ProjectMentionList
        {
            Entries = ordered.Take(cap).ToList(),
            Truncated = ordered.Count > cap || scanned >= MaxScanEntries,
        };
    }

    private static bool Matches(string rel, string q) =>
        q.Length == 0 || rel.Contains(q, StringComparison.OrdinalIgnoreCase);

    public (List<MentionRef>? Refs, string? Problem) Resolve(string projectFolder, IReadOnlyList<string>? paths)
    {
        if (paths is null || paths.Count == 0) return ([], null);
        if (paths.Count > MaxMentionsPerRun)
            return (null, $"At most {MaxMentionsPerRun} mentions are allowed per prompt.");

        var root = PathGuard.Real(Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectFolder)));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var resolved = new List<MentionRef>();

        foreach (var raw in paths)
        {
            var p = raw.Trim();
            if (p.Length == 0) continue;
            var check = guard.Check(projectFolder, p);
            if (!check.Inside || check.FullPath is null)
                return (null, $"Mention '{raw}' was refused: {check.Reason}.");

            var rel = Path.GetRelativePath(root, check.FullPath).Replace('\\', '/');
            if (rel == ".")
                return (null, "Mentioning '.' is not allowed; pick a specific file or subfolder.");
            if (IsSecretPath(rel))
                return (null, $"Mention '{rel}' was refused: secret-like files cannot be mentioned.");
            if (!seen.Add(rel)) continue;

            if (Directory.Exists(check.FullPath))
            {
                if (SkipDirs.Contains(Path.GetFileName(check.FullPath)))
                    return (null, $"Mention '{rel}' was refused: skipped folder.");
                resolved.Add(new MentionRef { Path = rel, Kind = MentionRefKind.Folder });
            }
            else if (File.Exists(check.FullPath))
            {
                var info = new FileInfo(check.FullPath);
                if (IsBinaryFile(check.FullPath, info.Length))
                    return (null, $"Mention '{rel}' was refused: binary or oversized files cannot be mentioned (use attachments instead).");
                var hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(check.FullPath)));
                resolved.Add(new MentionRef { Path = rel, Kind = MentionRefKind.File, Sha256 = hash });
            }
            else
            {
                return (null, $"Mention '{rel}' does not exist in this project.");
            }
        }
        return (resolved, null);
    }
}
