using System.Text;
using Krevu.Contracts;

namespace Krevu.Api.Services;

/// <summary>
/// Project notes (KREVU.md in the project root): read and atomically saved through PathGuard,
/// and drafted on demand through the Architect via one checked model call (never auto-saved).
/// </summary>
public sealed class ProjectNotesService(PathGuard guard, IWorkerCommands worker, SettingsStore settings)
{
    public const string FileName = "KREVU.md";
    public const int MaxBytes = 512 * 1024;
    public const int MaxTokens = 4000;
    public const int MaxChars = MaxTokens * 3;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public (ProjectNotes? Notes, string? Problem) Read(string projectFolder)
    {
        var check = guard.Check(projectFolder, FileName);
        if (!check.Inside || check.FullPath is null) return (null, check.Reason);
        if (Directory.Exists(check.FullPath)) return (null, "KREVU.md is a folder, not a file.");
        if (!File.Exists(check.FullPath))
            return (new ProjectNotes { Exists = false, Content = "", SizeBytes = 0, Truncated = false, Preview = "" }, null);

        var info = new FileInfo(check.FullPath);
        if (info.Length > MaxBytes)
            return (null, $"KREVU.md is larger than {MaxBytes / 1024} KB.");

        var bytes = File.ReadAllBytes(check.FullPath);
        if (Array.IndexOf(bytes, (byte)0, 0, Math.Min(bytes.Length, ReadOnlyTools.BinaryProbeBytes)) >= 0)
            return (null, "KREVU.md appears to be a binary file.");

        string content;
        try { content = Utf8NoBom.GetString(bytes); }
        catch (DecoderFallbackException) { return (null, "KREVU.md is not valid UTF-8 text."); }
        if (content.Length > 0 && content[0] == '\uFEFF') content = content[1..];

        return (new ProjectNotes
        {
            Exists = true,
            Content = content,
            SizeBytes = bytes.Length,
            Truncated = content.Length > MaxChars,
            Preview = BuildPreview(content),
        }, null);
    }

    public ProjectNotesSummary? Summary(string projectFolder)
    {
        var (notes, _) = Read(projectFolder);
        return notes is { Exists: true }
            ? new ProjectNotesSummary { SizeBytes = notes.SizeBytes, Preview = notes.Preview, Truncated = notes.Truncated }
            : null;
    }

    public async Task<(ProjectNotes? Notes, string? Problem)> SaveAsync(string projectFolder, string content, CancellationToken ct = default)
    {
        var check = guard.Check(projectFolder, FileName);
        if (!check.Inside || check.FullPath is null) return (null, check.Reason);
        if (Directory.Exists(check.FullPath)) return (null, "KREVU.md is a folder, not a file.");
        if (content.Contains('\0')) return (null, "KREVU.md cannot contain NUL characters.");
        var bytes = Utf8NoBom.GetBytes(content);
        if (bytes.Length > MaxBytes) return (null, $"KREVU.md cannot exceed {MaxBytes / 1024} KB.");

        var dir = Path.GetDirectoryName(check.FullPath)!;
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, $".krevu-md.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await fs.WriteAsync(bytes, ct);
                await fs.FlushAsync(ct);
            }
            File.Move(tmp, check.FullPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { }
        }
        return Read(projectFolder);
    }

    public async Task<(DraftProjectNotesResponse? Draft, string? Problem)> DraftAsync(string projectId, CancellationToken ct = default)
    {
        var s = await settings.GetAsync(ct);
        return await worker.DraftNotesAsync(projectId, s.CostCap, ct);
    }

    public static string BuildPreview(string content)
    {
        var lines = content.Replace("\r\n", "\n").Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .Take(3)
            .ToList();
        var joined = string.Join("\n", lines);
        return joined.Length <= 240 ? joined : joined[..239] + "…";
    }
}
