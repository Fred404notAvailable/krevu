using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Krevu.Api.Services;

/// <summary>
/// The vault as the tool gate sees it (docs/vault-access.md): the registry file, the quarantine
/// folder and the allowed licences, from vault-tools/devcrew.config.yaml. Krevu:Vault:DataDir or
/// KREVU_VAULT_DIR overrides the data folder.
/// </summary>
public sealed record VaultSettings(string DataDir, string RegistryPath, string QuarantineDir, IReadOnlyList<string> AllowedLicenses)
{
    public static VaultSettings Load(string configPath, string? dataDirOverride)
    {
        string? dataDir = null, dbPath = null, quarantine = null;
        var licenses = new List<string>();
        if (File.Exists(configPath))
        {
            string? section = null;
            var inLicenses = false;
            foreach (var raw in File.ReadAllLines(configPath))
            {
                var hash = raw.IndexOf(" #", StringComparison.Ordinal);
                var line = (raw.TrimStart().StartsWith('#') ? "" : hash >= 0 ? raw[..hash] : raw).TrimEnd();
                if (line.Trim().Length == 0) continue;
                var indent = line.Length - line.TrimStart().Length;
                var t = line.Trim();
                if (indent == 0)
                {
                    section = t.TrimEnd(':');
                    inLicenses = t == "allowed_licenses:";
                    continue;
                }
                if (inLicenses && t.StartsWith("- ", StringComparison.Ordinal)) licenses.Add(Unquote(t[2..]));
                if (section != "vault") continue;
                if (t.StartsWith("data_dir:", StringComparison.Ordinal)) dataDir = Unquote(t["data_dir:".Length..]);
                if (t.StartsWith("db_path:", StringComparison.Ordinal)) dbPath = Unquote(t["db_path:".Length..]);
                if (t.StartsWith("quarantine_dir:", StringComparison.Ordinal)) quarantine = Unquote(t["quarantine_dir:".Length..]);
            }
        }
        var rawRoot = dataDirOverride ?? dataDir ?? "vault";
        var dbFile = dbPath ?? "registry.db";
        var root = Path.GetFullPath(rawRoot);
        if (string.IsNullOrWhiteSpace(dataDirOverride) && File.Exists(configPath))
        {
            var configuredDb = Path.Combine(root, dbFile);
            if (!File.Exists(configuredDb) && !File.Exists(configuredDb + ".gz"))
            {
                var repoBundled = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(configPath))!, "..", "krevu-vault-runtime"));
                var bundledDb = Path.Combine(repoBundled, dbFile);
                if (File.Exists(bundledDb) || File.Exists(bundledDb + ".gz"))
                    root = repoBundled;
            }
        }
        var registryPath = Path.Combine(root, dbFile);
        EnsureRegistryUnpacked(registryPath);
        return new VaultSettings(root, registryPath, Path.Combine(root, quarantine ?? "_quarantine"),
            licenses.Count > 0 ? licenses : ["MIT", "Apache-2.0", "BSD-3-Clause", "CC-BY-4.0"]);
    }

    private static readonly Lock UnpackGate = new();

    private static void EnsureRegistryUnpacked(string registryPath)
    {
        var gzPath = registryPath + ".gz";
        if (File.Exists(registryPath) || !File.Exists(gzPath)) return;
        lock (UnpackGate)
        {
            if (File.Exists(registryPath) || !File.Exists(gzPath)) return;
            var tmp = registryPath + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
            try
            {
                using (var src = File.OpenRead(gzPath))
                using (var gz = new GZipStream(src, CompressionMode.Decompress))
                using (var dst = File.Create(tmp))
                    gz.CopyTo(dst);
                File.Move(tmp, registryPath, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* best-effort cleanup */ }
            }
        }
    }

    private static string Unquote(string s) => s.Trim().Trim('"', '\'');
}

/// <summary>A tool's answer: a result, or an error code from the contract with a message.</summary>
public readonly record struct ToolOutcome(JsonObject? Result, string? Code, string? Message)
{
    public static ToolOutcome Ok(JsonObject result) => new(result, null, null);
    public static ToolOutcome Error(string code, string message) => new(null, code, message);
}

/// <summary>
/// fs.list, fs.read, vault.search_skills and vault.read_skill: read-only, with size caps. Paths are
/// checked by the caller (ToolPolicy, through PathGuard) and given here as real, checked paths.
/// </summary>
public sealed partial class ReadOnlyTools(VaultSettings vault)
{
    public const int MaxEntries = 500;
    public const int MaxReadChars = 64 * 1024;
    public const long MaxFileBytes = 4 * 1024 * 1024;
    public const int BinaryProbeBytes = 8 * 1024;
    public const int MaxSkills = 20;
    public const int MaxDescriptionChars = 300;
    public const int MaxSkillChars = 24 * 1024;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // ---------------- files ----------------

    public static ToolOutcome FsList(string realPath, string shownPath)
    {
        if (!Directory.Exists(realPath))
            return File.Exists(realPath) ? ToolOutcome.Error("invalid_arguments", $"{shownPath} is a file; use fs.read.") : ToolOutcome.Error("not_found", $"{shownPath} does not exist.");
        var all = new DirectoryInfo(realPath).EnumerateFileSystemInfos()
            .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).Take(MaxEntries + 1).ToList();
        var entries = new JsonArray();
        foreach (var i in all.Take(MaxEntries))
        {
            var e = new JsonObject { ["name"] = i.Name, ["type"] = i is DirectoryInfo ? "dir" : "file" };
            if (i is FileInfo fi) e["size"] = fi.Length;
            entries.Add(e);
        }
        return ToolOutcome.Ok(new JsonObject { ["path"] = shownPath, ["entries"] = entries, ["truncated"] = all.Count > MaxEntries });
    }

    public static ToolOutcome FsRead(string realPath, string shownPath, int? startLine, int? endLine)
    {
        if (Directory.Exists(realPath)) return ToolOutcome.Error("invalid_arguments", $"{shownPath} is a folder; use fs.list.");
        if (!File.Exists(realPath)) return ToolOutcome.Error("not_found", $"{shownPath} does not exist.");
        if (startLine is < 1 || endLine is < 1 || (startLine is { } s0 && endLine is { } e0 && e0 < s0))
            return ToolOutcome.Error("invalid_arguments", "startLine and endLine are 1-based and endLine is not before startLine.");
        var size = new FileInfo(realPath).Length;
        if (size > MaxFileBytes) return ToolOutcome.Error("failed", $"{shownPath} is {size / 1024 / 1024} MiB; fs.read reads files up to {MaxFileBytes / 1024 / 1024} MiB.");
        var bytes = File.ReadAllBytes(realPath);
        string text;
        try
        {
            if (Array.IndexOf(bytes, (byte)0, 0, Math.Min(bytes.Length, BinaryProbeBytes)) >= 0) throw new DecoderFallbackException();
            text = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return ToolOutcome.Error("failed", $"{shownPath} is a binary file (or not UTF-8 text); fs.read reads text files only.");
        }
        return TextResult(shownPath, text, startLine, endLine);
    }

    /// <summary>The fs.read answer for a text: lines startLine..endLine (1-based), cut at MaxReadChars.</summary>
    public static ToolOutcome TextResult(string shownPath, string text, int? startLine, int? endLine)
    {
        if (startLine is < 1 || endLine is < 1 || (startLine is { } s0 && endLine is { } e0 && e0 < s0))
            return ToolOutcome.Error("invalid_arguments", "startLine and endLine are 1-based and endLine is not before startLine.");
        if (text.Length > 0 && text[0] == (char)0xFEFF) text = text[1..];
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var total = text.EndsWith('\n') ? lines.Length - 1 : lines.Length;
        var from = Math.Max(startLine ?? 1, 1);
        var to = Math.Min(endLine ?? total, total);
        var slice = from > total ? "" : string.Join("\n", lines[(from - 1)..to]);
        var truncated = slice.Length > MaxReadChars;
        if (truncated) slice = slice[..MaxReadChars];
        return ToolOutcome.Ok(new JsonObject
        {
            ["path"] = shownPath, ["text"] = slice, ["startLine"] = from, ["endLine"] = Math.Max(to, from - 1),
            ["totalLines"] = total, ["truncated"] = truncated,
        });
    }

    // ---------------- the vault ----------------

    /// <summary>The rules every returned skill passes: selected in a module, an allowed licence, valid, not quarantined.</summary>
    private string Approved(SqliteCommand cmd)
    {
        var names = new List<string>();
        for (var i = 0; i < vault.AllowedLicenses.Count; i++)
        {
            cmd.Parameters.AddWithValue($"$lic{i}", vault.AllowedLicenses[i]);
            names.Add($"$lic{i}");
        }
        return "s.validation_status IN ('valid', 'valid-with-warnings') " +
               $"AND s.license IN ({(names.Count > 0 ? string.Join(", ", names) : "NULL")}) " +
               "AND EXISTS (SELECT 1 FROM skill_modules m WHERE m.slug = s.slug AND m.status = 'selected')";
    }

    private bool Quarantined(string slug) =>
        slug.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || slug is "." or ".." || Directory.Exists(Path.Combine(vault.QuarantineDir, slug));

    private SqliteConnection? Open()
    {
        if (!File.Exists(vault.RegistryPath)) return null;
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = vault.RegistryPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        c.Open();
        return c;
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")] private static partial Regex Words();

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "with", "use", "using", "in", "on", "to", "of", "as", "at", "by", "from", "or", "an",
        "is", "are", "be", "that", "this", "it", "my", "our", "your", "build", "create", "make", "add", "show",
        "just", "some", "where", "can", "file", "files", "page", "app", "application", "new", "info", "information",
        "data", "sample", "realistic",
    };

    private static readonly Dictionary<string, string[]> Synonyms = new(StringComparer.OrdinalIgnoreCase)
    {
        ["html"] = ["frontend", "ui", "design", "accessibility"],
        ["css"] = ["frontend", "ui", "design", "theme"],
        ["styles"] = ["frontend", "design", "theme"],
        ["website"] = ["frontend", "ui", "design"],
        ["webpage"] = ["frontend", "ui", "design"],
        ["landing"] = ["frontend", "design", "ui"],
        ["dashboard"] = ["frontend", "ui", "design"],
    };

    public ToolOutcome SearchSkills(string query)
    {
        var rawWords = Words().Matches(query).Select(m => m.Value.ToLowerInvariant()).Where(w => w.Length > 1).Distinct().ToList();
        var filtered = rawWords.Where(w => !StopWords.Contains(w)).ToList();
        var baseWords = filtered.Count > 0 ? filtered : rawWords;
        var expanded = new List<string>(baseWords);
        foreach (var w in baseWords)
        {
            if (!Synonyms.TryGetValue(w, out var syns)) continue;
            foreach (var s in syns)
                if (!expanded.Contains(s, StringComparer.OrdinalIgnoreCase)) expanded.Add(s);
        }
        var words = expanded.Take(24).ToList();
        if (words.Count == 0) return ToolOutcome.Error("invalid_arguments", "The query has no words to search for.");
        using var c = Open();
        if (c is null) return ToolOutcome.Error("failed", "The skill vault is not available.");
        using var cmd = c.CreateCommand();
        cmd.Parameters.AddWithValue("$q", string.Join(" OR ", words.Select(w => $"\"{w}\"")));
        cmd.CommandText = "SELECT s.slug, s.description FROM skills_fts f JOIN skills s ON s.id = f.rowid " +
                          $"WHERE skills_fts MATCH $q AND {Approved(cmd)} ORDER BY bm25(skills_fts, 20.0, 8.0, 1.0) LIMIT 50";
        var skills = new JsonArray();
        using var r = cmd.ExecuteReader();
        while (r.Read() && skills.Count < MaxSkills)
        {
            var slug = r.GetString(0);
            if (Quarantined(slug)) continue;
            var d = r.IsDBNull(1) ? "" : r.GetString(1);
            skills.Add(new JsonObject { ["name"] = slug, ["description"] = d.Length > MaxDescriptionChars ? d[..MaxDescriptionChars] + "…" : d });
        }
        return ToolOutcome.Ok(new JsonObject { ["skills"] = skills });
    }

    public ToolOutcome ListSelectedSkills(int limit = 150)
    {
        using var c = Open();
        if (c is null) return ToolOutcome.Error("failed", "The skill vault is not available.");
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT DISTINCT s.slug, s.description FROM skills s WHERE {Approved(cmd)} ORDER BY s.slug LIMIT {Math.Clamp(limit, 1, 200)}";
        var skills = new JsonArray();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var slug = r.GetString(0);
            if (Quarantined(slug)) continue;
            var d = r.IsDBNull(1) ? "" : r.GetString(1);
            skills.Add(new JsonObject { ["name"] = slug, ["description"] = d.Length > MaxDescriptionChars ? d[..MaxDescriptionChars] + "…" : d });
        }
        return ToolOutcome.Ok(new JsonObject { ["skills"] = skills });
    }

    public ToolOutcome ReadSkill(string name)
    {
        var notFound = ToolOutcome.Error("not_found", $"No selected, approved skill is named {name}.");
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200) return notFound;
        using var c = Open();
        if (c is null) return ToolOutcome.Error("failed", "The skill vault is not available.");
        using var cmd = c.CreateCommand();
        cmd.Parameters.AddWithValue("$n", name.Trim());
        cmd.CommandText = $"SELECT s.slug, s.body FROM skills s WHERE (s.slug = $n OR s.name = $n) AND {Approved(cmd)} ORDER BY s.slug = $n DESC LIMIT 5";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var slug = r.GetString(0);
            if (Quarantined(slug)) continue;
            var body = r.GetString(1);
            var truncated = body.Length > MaxSkillChars;
            return ToolOutcome.Ok(new JsonObject { ["name"] = slug, ["text"] = truncated ? body[..MaxSkillChars] : body, ["truncated"] = truncated });
        }
        return notFound;
    }

    public static ToolOutcome SearchText(string rootFolder, string? query, int maxMatches = 25)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > 200)
            return ToolOutcome.Error("invalid_arguments", "fs.search needs a query (1..200 chars).");
        var matches = new JsonArray();
        var stack = new Stack<string>([rootFolder]);
        var filesVisited = 0;
        var skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".git", "node_modules", "bin", "obj", ".venv", "dist" };
        while (stack.Count > 0 && filesVisited < 300 && matches.Count < maxMatches)
        {
            var dir = stack.Pop();
            IEnumerable<string> entries;
            try { entries = Directory.EnumerateFileSystemEntries(dir).Order(StringComparer.Ordinal).ToList(); }
            catch { continue; }
            foreach (var entry in entries)
            {
                var info = new FileInfo(entry);
                if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (info.Attributes.HasFlag(FileAttributes.Directory))
                {
                    if (!skipped.Contains(info.Name)) stack.Push(entry);
                    continue;
                }
                if (info.Length > 256 * 1024) continue;
                var rel = Path.GetRelativePath(rootFolder, entry).Replace('\\', '/');
                if (MentionService.IsSecretPath(rel)) continue;
                filesVisited++;
                string text;
                try { text = File.ReadAllText(entry); } catch { continue; }
                if (text.Contains('\0')) continue;
                var lines = text.Split('\n');
                for (var i = 0; i < lines.Length && matches.Count < maxMatches; i++)
                {
                    if (lines[i].Contains(query, StringComparison.OrdinalIgnoreCase))
                    {
                        var snippet = SecretMask.Text(lines[i].TrimEnd('\r'));
                        if (snippet.Length > 200) snippet = snippet[..200];
                        matches.Add(new JsonObject { ["path"] = rel, ["line"] = i + 1, ["preview"] = snippet });
                    }
                }
            }
        }
        return ToolOutcome.Ok(new JsonObject { ["matches"] = matches, ["truncated"] = matches.Count >= maxMatches });
    }
}
