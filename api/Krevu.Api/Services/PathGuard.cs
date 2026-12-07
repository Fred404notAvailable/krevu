using System.Text.RegularExpressions;

namespace Krevu.Api.Services;

/// <summary>
/// Path confinement. A path is allowed only if, after canonicalizing it and following
/// every link, it is inside the workspace (compared without regard to case) and is not
/// in, and does not contain, a forbidden root. Refused outright, before any of that:
/// <c>..</c> segments, UNC paths, device paths (<c>\\?\</c>, <c>\\.\</c>, CON, NUL ...)
/// and alternate data streams (<c>file.txt:stream</c>).
/// </summary>
public sealed partial class PathGuard(IReadOnlyList<string> forbiddenRoots) : IPathGuard
{
    private static readonly StringComparison Cmp = StringComparison.OrdinalIgnoreCase;

    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³])(\..*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex DeviceName();

    public IReadOnlyList<string> ForbiddenRoots { get; } = forbiddenRoots.Select(Canonical).ToList();

    public PathCheck Check(string workspace, string path)
    {
        if (WorkspaceProblem(workspace) is { } bad) return new PathCheck(false, bad);
        if (ShapeProblem(path) is { } shape) return new PathCheck(false, shape);
        if (!OperatingSystem.IsWindows() && IsWindowsDrivePath(path)) return new PathCheck(false, "outside the workspace");

        var root = Real(Canonical(workspace));
        var full = Path.IsPathRooted(path) ? Canonical(path) : Canonical(Path.Combine(root, path));
        var real = Real(full);
        if (!IsInside(real, root)) return new PathCheck(false, "outside the workspace");
        if (ForbiddenProblem(real) is { } f) return new PathCheck(false, f);
        return new PathCheck(true, "inside the workspace", real);
    }

    /// <summary>Why this folder may not be a workspace, or null. It may not equal, sit inside or contain a forbidden root.</summary>
    public string? WorkspaceProblem(string workspace)
    {
        if (ShapeProblem(workspace) is { } shape) return "workspace: " + shape;
        if (!Path.IsPathFullyQualified(workspace)) return "workspace: not a full path";
        return ForbiddenProblem(Real(Canonical(workspace))) is { } f ? "workspace: " + f : null;
    }

    private string? ForbiddenProblem(string real)
    {
        foreach (var f in ForbiddenRoots)
        {
            var fr = Real(f);
            if (IsInside(real, fr)) return $"inside a forbidden folder ({f})";
            if (IsInside(fr, real)) return $"contains a forbidden folder ({f})";
        }
        return null;
    }

    /// <summary>Problems visible in the text alone.</summary>
    public static string? ShapeProblem(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "empty path";
        if (path.Contains('\0')) return "path contains a NUL character";
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
            return path.Length > 2 && path[2] is '?' or '.' ? "device paths are not allowed" : "UNC paths are not allowed";
        // A colon is only allowed as "C:" at the start; anywhere else it names a stream.
        var colon = path.IndexOf(':');
        if (colon >= 0 && !(colon == 1 && char.IsAsciiLetter(path[0]) && path.IndexOf(':', 2) < 0))
            return "alternate data streams are not allowed";
        if (colon == 1 && (path.Length == 2 || path[2] is not ('\\' or '/'))) return "drive-relative paths are not allowed";
        foreach (var seg in path.Split('\\', '/'))
        {
            if (seg == "..") return "'..' is not allowed";
            if (seg.Length == 0 || seg == "." || (seg.Length == 2 && seg[1] == ':')) continue;
            if (DeviceName().IsMatch(seg.TrimEnd(' ', '.'))) return $"'{seg}' is a device name";
            if (seg.EndsWith('.') || seg.EndsWith(' ')) return $"'{seg}' ends with a dot or a space";
        }
        return null;
    }

    private static string Canonical(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static bool IsInside(string path, string root) =>
        path.Equals(root, Cmp) || path.StartsWith(root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar, Cmp);

    /// <summary>
    /// The path with every symbolic link and junction along it replaced by what it points
    /// to; the part that does not exist yet is kept as written.
    /// </summary>
    public static string Real(string full)
    {
        var root = Path.GetPathRoot(full)!;
        var current = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        var parts = full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            var next = Path.Combine(current, parts[i]);
            FileSystemInfo info = Directory.Exists(next) ? new DirectoryInfo(next) : new FileInfo(next);
            if (!info.Exists)
                return Canonical(Path.Combine([current, .. parts[i..]]));
            if (info.LinkTarget is not null)
            {
                var target = info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? next;
                // A link can point at another link or a relative target: start over from the target.
                next = Real(Canonical(target));
            }
            current = next;
        }
        return Canonical(current);
    }

    /// <summary>
    /// The forbidden roots: mcp.forbidden_roots in vault-tools/devcrew.config.yaml, plus the
    /// Krevu repository and the vault data folder (vault.data_dir, or $KREVU_VAULT_DIR), which
    /// are always forbidden, as in vault-tools/tools/config.py.
    /// </summary>
    public static List<string> LoadForbiddenRoots(string configPath, string repoRoot)
    {
        var roots = new List<string> { repoRoot };
        if (Environment.GetEnvironmentVariable("KREVU_VAULT_DIR") is { Length: > 0 } envVault) roots.Add(envVault);
        if (File.Exists(configPath))
        {
            var lines = File.ReadAllLines(configPath);
            int? listIndent = null;
            string? section = null;
            foreach (var raw in lines)
            {
                var line = StripComment(raw);
                if (line.Trim().Length == 0) continue;
                var indent = line.Length - line.TrimStart().Length;
                if (indent == 0) section = line.Trim().TrimEnd(':');
                var t = line.Trim();
                if (section == "vault" && t.StartsWith("data_dir:", StringComparison.Ordinal) && Environment.GetEnvironmentVariable("KREVU_VAULT_DIR") is not { Length: > 0 })
                    roots.Add(Unquote(t["data_dir:".Length..]));
                if (t == "forbidden_roots:") { listIndent = indent; continue; }
                if (listIndent is { } li)
                {
                    if (indent > li && t.StartsWith("- ", StringComparison.Ordinal)) roots.Add(Unquote(t[2..]));
                    else if (indent <= li) listIndent = null;
                }
            }
        }
        var baseDir = Path.GetDirectoryName(Path.GetFullPath(configPath))!;
        return roots.Where(r => r.Length > 0)
            .Select(r => IsAnyRooted(r) ? r : Path.Combine(baseDir, r))
            .Select(Canonical).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool IsWindowsDrivePath(string p) =>
        p.Length >= 3 && char.IsAsciiLetter(p[0]) && p[1] == ':' && p[2] is '\\' or '/';

    private static bool IsAnyRooted(string p) =>
        Path.IsPathRooted(p) || IsWindowsDrivePath(p);

    private static string StripComment(string line)
    {
        var inQuote = false;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '"') inQuote = !inQuote;
            if (line[i] == '#' && !inQuote && (i == 0 || char.IsWhiteSpace(line[i - 1]))) return line[..i];
        }
        return line;
    }

    private static string Unquote(string s) => s.Trim().Trim('"', '\'');
}
