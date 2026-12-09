using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Krevu.Api.Mcp;

/// <summary>
/// Files a run produces that are not project files: screenshots and large tool outputs (Phase 7). They live under
/// &lt;data&gt;\runs\&lt;runId&gt;\files\, are named by an ID Krevu makes (never by a caller or a server), and are referenced
/// by that ID everywhere: an event, a prompt, a trace or a log never carries their bytes.
/// </summary>
public sealed partial class RunFiles(KrevuOptions options)
{
    /// <summary>A file ID: "f_" and 20 hex characters, then the extension.</summary>
    [GeneratedRegex(@"^f_[0-9a-f]{20}\.(png|jpg|webp|gif|txt)$")]
    private static partial Regex IdShape();

    /// <summary>A run ID as the API makes them.</summary>
    [GeneratedRegex(@"^run_[0-9a-z]{4,40}$")]
    private static partial Regex RunShape();

    public static bool IsId(string id) => IdShape().IsMatch(id);
    public static bool IsRun(string runId) => RunShape().IsMatch(runId);

    private string Dir(string runId) => Path.Combine(options.DataDir, "runs", runId, "files");

    public static string Extension(string mimeType) => mimeType switch
    {
        "image/png" => "png", "image/jpeg" => "jpg", "image/webp" => "webp", "image/gif" => "gif", _ => "txt",
    };

    public static string MimeOf(string id) => Path.GetExtension(id) switch
    {
        ".png" => "image/png", ".jpg" => "image/jpeg", ".webp" => "image/webp", ".gif" => "image/gif", _ => "text/plain; charset=utf-8",
    };

    /// <summary>Stores bytes for a run and returns their ID.</summary>
    public async Task<string> SaveAsync(string runId, byte[] data, string mimeType, CancellationToken ct = default)
    {
        if (!IsRun(runId)) throw new ArgumentException("not a run ID", nameof(runId));
        var id = $"f_{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(10))}.{Extension(mimeType)}";
        var dir = Dir(runId);
        Directory.CreateDirectory(dir);
        await File.WriteAllBytesAsync(Path.Combine(dir, id), data, ct);
        return id;
    }

    /// <summary>
    /// The full path of one of the run's files, or null: only an ID of Krevu's own shape, only in that run's folder.
    /// Anything else (a path, "..", another run's file) is not found.
    /// </summary>
    public string? PathOf(string runId, string id)
    {
        if (!IsRun(runId) || !IsId(id)) return null;
        var dir = Path.GetFullPath(Dir(runId)) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(dir, id));
        return full.StartsWith(dir, StringComparison.OrdinalIgnoreCase) && File.Exists(full) ? full : null;
    }
}
