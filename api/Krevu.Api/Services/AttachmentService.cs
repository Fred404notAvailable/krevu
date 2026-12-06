using System.Text;
using Krevu.Api.Data;
using Krevu.Api.Http;
using Krevu.Api.Logging;
using Krevu.Api.Mcp;
using Krevu.Api.Sandbox;
using Krevu.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Krevu.Api.Services;

/// <summary>
/// Stages prompt attachments outside the project folder, enforces count/size/type limits,
/// and extracts documents inside an offline sandbox container (never on the host).
/// </summary>
public sealed class AttachmentService(KrevuDb db, KrevuOptions options, RunFiles runFiles, SandboxService sandbox)
{
    public const int MaxFilesPerPrompt = 10;
    public const long MaxFileBytes = 20L * 1024 * 1024;
    public TimeSpan ExtractTimeout { get; set; } = TimeSpan.FromSeconds(30);

    private static readonly Dictionary<string, string> AllowedTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".txt"] = "text/plain",
        [".md"] = "text/markdown",
        [".markdown"] = "text/markdown",
        [".csv"] = "text/csv",
        [".tsv"] = "text/tab-separated-values",
        [".json"] = "application/json",
        [".pdf"] = "application/pdf",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".webp"] = "image/webp",
        [".gif"] = "image/gif",
    };

    public static bool IsAllowedExtension(string fileName, out string ext, out string mediaType)
    {
        ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (AllowedTypes.TryGetValue(ext, out var mt))
        {
            mediaType = mt;
            return true;
        }
        mediaType = "";
        return false;
    }

    private string StagedDir(string attachmentId) => Path.Combine(options.DataDir, "attachments", "staged", attachmentId);
    private string RunAttachmentDir(string runId, string attachmentId) => Path.Combine(options.DataDir, "runs", runId, "attachments", attachmentId);

    private static string SafeName(string fileName)
    {
        var baseName = Path.GetFileName((fileName ?? "").Replace('\\', '/')).Trim();
        if (baseName.Length == 0 || baseName is "." or "..") return "attachment.bin";
        var cleaned = new string(baseName.Select(c => char.IsControl(c) || c is '/' or '\\' or ':' ? '_' : c).ToArray());
        return cleaned.Length > 120 ? cleaned[^120..] : cleaned;
    }

    public async Task<(Attachment? Attachment, string? Problem)> StageAsync(string fileName, Stream stream, long? declaredLength, CancellationToken ct = default)
    {
        var safeName = SafeName(fileName);
        if (!IsAllowedExtension(safeName, out _, out var mediaType))
            return (null, $"Unsupported attachment type for '{safeName}'. Supported: text, Markdown, CSV/TSV, JSON, PDF, Word (.docx), Excel (.xlsx), PowerPoint (.pptx), and images (PNG, JPG, WEBP, GIF).");

        if (declaredLength is > MaxFileBytes)
            return (null, $"Attachment '{safeName}' exceeds the 20 MB limit.");

        using var ms = new MemoryStream();
        var buffer = new byte[64 * 1024];
        long total = 0;
        while (true)
        {
            var read = await stream.ReadAsync(buffer, ct);
            if (read == 0) break;
            total += read;
            if (total > MaxFileBytes)
                return (null, $"Attachment '{safeName}' exceeds the 20 MB limit.");
            ms.Write(buffer, 0, read);
        }

        var id = Wire.NewId("att");
        var dir = StagedDir(id);
        Directory.CreateDirectory(dir);
        await File.WriteAllBytesAsync(Path.Combine(dir, safeName), ms.ToArray(), ct);

        var contract = new Attachment
        {
            Id = id,
            Name = safeName,
            MediaType = mediaType,
            SizeBytes = (int)total,
            ExtractionStatus = AttachmentExtractionStatus.Pending,
        };
        db.Attachments.Add(new AttachmentRow
        {
            Id = id,
            Name = safeName,
            MediaType = mediaType,
            SizeBytes = (int)total,
            Json = KrevuJson.Write(contract),
        });
        await db.SaveChangesAsync(ct);
        return (contract, null);
    }

    public async Task<(List<Attachment>? Attachments, string? Problem)> AttachAndExtractAsync(
        string runId, string chatId, IReadOnlyList<string> attachmentIds, CancellationToken ct = default)
    {
        if (attachmentIds.Count > MaxFilesPerPrompt)
            return (null, $"At most {MaxFilesPerPrompt} attachments are allowed per prompt.");

        var rows = new List<AttachmentRow>();
        foreach (var rawId in attachmentIds.Distinct(StringComparer.Ordinal))
        {
            var row = await db.Attachments.FirstOrDefaultAsync(a => a.Id == rawId, ct);
            if (row is null) return (null, $"Attachment '{rawId}' was not found.");
            if (row.RunId is not null && row.RunId != runId)
                return (null, $"Attachment '{rawId}' already belongs to another run.");
            rows.Add(row);
        }

        var results = new List<Attachment>();
        foreach (var row in rows)
        {
            var stagedPath = Path.Combine(StagedDir(row.Id), row.Name);
            var runDir = RunAttachmentDir(runId, row.Id);
            Directory.CreateDirectory(runDir);
            var storedPath = Path.Combine(runDir, row.Name);
            if (File.Exists(stagedPath))
                File.Move(stagedPath, storedPath, overwrite: true);

            row.RunId = runId;
            row.ChatId = chatId;

            Attachment updated;
            if (!File.Exists(storedPath))
            {
                updated = new Attachment
                {
                    Id = row.Id, Name = row.Name, MediaType = row.MediaType, SizeBytes = (int)row.SizeBytes,
                    ExtractionStatus = AttachmentExtractionStatus.Failed, Error = "Attached file is missing from staging.",
                };
            }
            else
            {
                var bytes = await File.ReadAllBytesAsync(storedPath, ct);
                var ext = Path.GetExtension(row.Name).ToLowerInvariant();
                var (ok, kind, text, error) = await sandbox.ExtractAttachmentAsync(runId, bytes, ext, ExtractTimeout, ct);
                if (!ok)
                {
                    var safeErr = SecretMask.Text(Redactor.Text(error ?? "Could not extract attachment."));
                    updated = new Attachment
                    {
                        Id = row.Id, Name = row.Name, MediaType = row.MediaType, SizeBytes = (int)row.SizeBytes,
                        ExtractionStatus = AttachmentExtractionStatus.Failed, Error = safeErr,
                    };
                }
                else if (kind == "image")
                {
                    var fileId = await runFiles.SaveAsync(runId, bytes, row.MediaType, ct);
                    updated = new Attachment
                    {
                        Id = row.Id, Name = row.Name, MediaType = row.MediaType, SizeBytes = (int)row.SizeBytes,
                        ExtractionStatus = AttachmentExtractionStatus.Image, ExtractedFileId = fileId,
                    };
                }
                else
                {
                    var safeText = SecretMask.Text(Redactor.Text(text));
                    var fileId = await runFiles.SaveAsync(runId, Encoding.UTF8.GetBytes(safeText), "text/plain", ct);
                    updated = new Attachment
                    {
                        Id = row.Id, Name = row.Name, MediaType = row.MediaType, SizeBytes = (int)row.SizeBytes,
                        ExtractionStatus = AttachmentExtractionStatus.Extracted, ExtractedFileId = fileId,
                    };
                }
            }

            row.Json = KrevuJson.Write(updated);
            results.Add(updated);
        }

        await db.SaveChangesAsync(ct);
        return (results, null);
    }
}
