using Krevu.Api.Data;
using Krevu.Api.Http;
using Krevu.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Krevu.Api.Services;

/// <summary>Projects are folders on this machine. The API reads them; in Phase 2 it never writes to them.</summary>
public sealed class ProjectService(KrevuDb db, KrevuOptions options, PathGuard guard, TimeProvider time)
{
    public const string DemoName = "krevu-demo";

    public static Project ToContract(ProjectRow r) => new()
    {
        Id = r.Id, Name = r.Name, Folder = r.Folder, FolderExists = Directory.Exists(r.Folder), Branch = BranchOf(r.Folder) ?? r.Branch,
    };

    private static string? BranchOf(string folder)
    {
        try
        {
            var head = Path.Combine(folder, ".git", "HEAD");
            if (!File.Exists(head)) return null;
            var text = File.ReadAllText(head).Trim();
            return text.StartsWith("ref: refs/heads/", StringComparison.Ordinal) ? text["ref: refs/heads/".Length..] : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    public async Task<List<Project>> ListAsync(CancellationToken ct = default) =>
        (await db.Projects.AsNoTracking().OrderBy(p => p.CreatedAt).ToListAsync(ct)).Select(ToContract).ToList();

    public async Task<ProjectRow?> FindAsync(string id, CancellationToken ct = default) => await db.Projects.FindAsync([id], ct);

    /// <summary>
    /// Open a folder as a project; the same folder (in any case) gives the same project.
    /// A folder that is, is inside or contains a forbidden root (the Krevu repo, the vault) is refused.
    /// </summary>
    public async Task<(Project? Project, string? Problem)> AddAsync(string folder, CancellationToken ct = default)
    {
        var clean = folder.Trim().TrimEnd('\\', '/');
        if (guard.WorkspaceProblem(clean) is { } problem) return (null, problem);
        var all = await db.Projects.ToListAsync(ct);
        var existing = all.FirstOrDefault(p => string.Equals(p.Folder, clean, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) return (ToContract(existing), null);
        var name = clean.Split('\\', '/').LastOrDefault(s => s.Length > 0) ?? clean;
        var row = new ProjectRow { Id = Wire.NewId("prj"), Name = name, Folder = clean, Branch = "main", CreatedAt = Clock.Now(time) };
        db.Projects.Add(row);
        await db.SaveChangesAsync(ct);
        return (ToContract(row), null);
    }

    /// <summary>The demo project, in the data folder (contracts/demo-project.json).</summary>
    public async Task<Project> AddDemoAsync(CancellationToken ct = default)
    {
        var folder = Path.Combine(options.DataDir, "projects", DemoName);
        foreach (var (path, content) in DemoFiles)
        {
            var full = Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(full)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllTextAsync(full, content, ct);
        }
        var (project, problem) = await AddAsync(folder, ct);
        return project ?? throw new InvalidOperationException("The data folder cannot hold the demo project: " + problem);
    }

    private static readonly string[] Skip = [".git", "node_modules", "bin", "obj", ".venv", "dist"];

    /// <summary>The project's text files (up to 500, each up to 256 KB), paths relative with forward slashes.</summary>
    public static List<ProjectFile> Files(string folder)
    {
        var files = new List<ProjectFile>();
        if (!Directory.Exists(folder)) return files;
        var stack = new Stack<string>([folder]);
        while (stack.Count > 0 && files.Count < 500)
        {
            var dir = stack.Pop();
            IEnumerable<string> entries;
            try { entries = Directory.EnumerateFileSystemEntries(dir).Order(StringComparer.Ordinal).ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var entry in entries)
            {
                var info = new FileInfo(entry);
                if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;   // never follow links out
                if (info.Attributes.HasFlag(FileAttributes.Directory))
                {
                    if (!Skip.Contains(info.Name, StringComparer.OrdinalIgnoreCase)) stack.Push(entry);
                    continue;
                }
                if (info.Length > 256 * 1024) continue;
                string content;
                try { content = File.ReadAllText(entry); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
                if (content.Contains('\0')) continue;
                files.Add(new ProjectFile { Path = Path.GetRelativePath(folder, entry).Replace('\\', '/'), Content = content });
            }
        }
        return files.OrderBy(f => f.Path, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// The demo project's files: contracts/demo-project.json, the one copy the worker's scripted
    /// run (fake/demo.py) reads too. A small Node 24 service with no dependencies, so it builds and
    /// tests in the sandbox offline.
    /// </summary>
    public IReadOnlyList<(string Path, string Content)> DemoFiles =>
        System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(options.RepoRoot, "contracts", "demo-project.json")))!
            .AsObject().Select(kv => (kv.Key, (string)kv.Value!)).ToList();
}
