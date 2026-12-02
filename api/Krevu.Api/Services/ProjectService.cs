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

    /// <summary>The demo project: a small Express service in the data folder, the same files as the mock's.</summary>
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

    private const string ServerBefore = """
        import express from 'express';

        const app = express();
        app.use(express.json());

        app.get('/health', (_req, res) => res.json({ ok: true }));

        app.listen(3000, () => console.log('Listening on :3000'));

        """;

    /// <summary>web/src/api/mock/script.ts DEMO_FILES.</summary>
    public static readonly (string Path, string Content)[] DemoFiles =
    [
        ("package.json", """
            {
              "name": "krevu-demo",
              "private": true,
              "type": "module",
              "scripts": {
                "dev": "tsx watch src/server.ts",
                "test": "vitest run"
              },
              "dependencies": {
                "express": "^5.1.0",
                "jsonwebtoken": "^9.0.2",
                "pg": "^8.13.0"
              }
            }

            """),
        ("README.md", "# krevu-demo\n\nA small Express service used to try Krevu.\n\n```\nnpm run dev\n```\n"),
        ("src/server.ts", ServerBefore),
    ];
}
