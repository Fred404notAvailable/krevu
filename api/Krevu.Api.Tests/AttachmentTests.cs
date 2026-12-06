using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Krevu.Api.Http;
using Krevu.Api.Logging;
using Krevu.Api.Sandbox;
using Krevu.Api.Services;
using Krevu.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Krevu.Api.Tests;

public sealed class AttachmentTests
{
    private static MultipartFormDataContent FileContent(string name, byte[] bytes, string mediaType = "application/octet-stream")
    {
        var form = new MultipartFormDataContent();
        var part = new ByteArrayContent(bytes);
        part.Headers.ContentType = MediaTypeHeaderValue.Parse(mediaType);
        form.Add(part, "file", name);
        return form;
    }

    private static async Task<(string ProjId, string ChatId)> ReadyProjectAsync(HttpClient c, string dir)
    {
        Directory.CreateDirectory(dir);
        await c.PutAsync("/api/secrets/model-key", TestApi.Body(new JsonObject { ["provider"] = "DeepSeek", ["key"] = "sk-deepseek-test-att-0000" }));
        var proj = await TestApi.Read<Project>(await c.PostAsync("/api/projects", TestApi.Body(new JsonObject { ["folder"] = dir })));
        var chat = await TestApi.Read<Chat>(await c.PostAsync("/api/chats", TestApi.Body(new JsonObject { ["projectId"] = proj.Id, ["prompt"] = "Attach test" })));
        return (proj.Id, chat.Id);
    }

    [Fact]
    public async Task UploadAndRunEnforceTypeSizeAndCountLimits()
    {
        using var f = new KrevuFactory(record: true);
        var c = f.CreateClient();
        var (_, chatId) = await ReadyProjectAsync(c, Path.Combine(f.DataDir, "work", "att-limits"));

        // Unsupported file type rejected.
        var badType = await c.PostAsync("/api/attachments", FileContent("malware.exe", "MZ\x90\x00"u8.ToArray()));
        Assert.Equal(HttpStatusCode.BadRequest, badType.StatusCode);

        // File > 20 MB rejected.
        var tooBig = new byte[AttachmentService.MaxFileBytes + 1];
        var badSize = await c.PostAsync("/api/attachments", FileContent("huge.txt", tooBig));
        Assert.Equal(HttpStatusCode.BadRequest, badSize.StatusCode);

        // Stage 11 valid small text files -> 11th rejected when starting run.
        var ids = new List<string>();
        for (var i = 0; i < 11; i++)
        {
            var res = await c.PostAsync("/api/attachments", FileContent($"note-{i}.txt", Encoding.UTF8.GetBytes($"note {i}"), "text/plain"));
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var att = await TestApi.Read<Attachment>(res);
            Assert.Equal(AttachmentExtractionStatus.Pending, att.ExtractionStatus);
            ids.Add(att.Id);
        }

        var tooMany = await c.PostAsync("/api/runs", TestApi.Body(new JsonObject
        {
            ["chatId"] = chatId,
            ["prompt"] = "Check 11 attachments",
            ["attachments"] = new JsonArray(ids.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()),
        }));
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
    }

    private static byte[] MakeZip(params (string Entry, byte[] Content, CompressionLevel Level)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content, level) in entries)
            {
                var entry = zip.CreateEntry(name, level);
                using var s = entry.Open();
                s.Write(content, 0, content.Length);
            }
        }
        return ms.ToArray();
    }

    private static byte[] MakeMinimalPdf(string bodyText, string? extraDict = null)
    {
        var streamContent = $"BT /F1 12 Tf 72 720 Td ({bodyText}) Tj ET";
        var objs = new List<string>
        {
            $"1 0 obj << /Type /Catalog /Pages 2 0 R {extraDict ?? ""} >> endobj\n",
            "2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj\n",
            "3 0 obj << /Type /Page /Parent 2 0 R /Resources << /Font << /F1 4 0 R >> >> /MediaBox [0 0 612 792] /Contents 5 0 R >> endobj\n",
            "4 0 obj << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> endobj\n",
            $"5 0 obj << /Length {Encoding.ASCII.GetByteCount(streamContent)} >>\nstream\n{streamContent}\nendstream endobj\n",
        };
        var sb = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        foreach (var o in objs)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(sb.ToString()));
            sb.Append(o);
        }
        var xrefPos = Encoding.ASCII.GetByteCount(sb.ToString());
        sb.Append($"xref\n0 {objs.Count + 1}\n0000000000 65535 f \n");
        foreach (var off in offsets) sb.Append($"{off:D10} 00000 n \n");
        sb.Append($"trailer << /Size {objs.Count + 1} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    private static byte[] MakeDocx(string text, bool withFakeMacro = false)
    {
        var entries = new List<(string, byte[], CompressionLevel)>
        {
            ("[Content_Types].xml", Encoding.UTF8.GetBytes("""
                <?xml version="1.0" encoding="UTF-8"?>
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                  <Default Extension="xml" ContentType="application/xml"/>
                  <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>
                </Types>
                """.Trim()), CompressionLevel.Optimal),
            ("_rels/.rels", Encoding.UTF8.GetBytes("""
                <?xml version="1.0" encoding="UTF-8"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/>
                </Relationships>
                """.Trim()), CompressionLevel.Optimal),
            ("word/document.xml", Encoding.UTF8.GetBytes($"""
                <?xml version="1.0" encoding="UTF-8"?>
                <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
                  <w:body><w:p><w:r><w:t>{System.Security.SecurityElement.Escape(text)}</w:t></w:r></w:p></w:body>
                </w:document>
                """.Trim()), CompressionLevel.Optimal),
        };
        if (withFakeMacro)
            entries.Add(("word/vbaProject.bin", Encoding.ASCII.GetBytes("FAKE_MACRO_MUST_NOT_RUN"), CompressionLevel.Optimal));
        return MakeZip(entries.ToArray());
    }

    private static byte[] MakeXlsx(string cellText) => MakeZip(
        ("[Content_Types].xml", Encoding.UTF8.GetBytes("""
            <?xml version="1.0" encoding="UTF-8"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
              <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
            </Types>
            """.Trim()), CompressionLevel.Optimal),
        ("_rels/.rels", Encoding.UTF8.GetBytes("""
            <?xml version="1.0" encoding="UTF-8"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
            </Relationships>
            """.Trim()), CompressionLevel.Optimal),
        ("xl/workbook.xml", Encoding.UTF8.GetBytes("""
            <?xml version="1.0" encoding="UTF-8"?>
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
              <sheets><sheet name="Data" sheetId="1" r:id="rId1"/></sheets>
            </workbook>
            """.Trim()), CompressionLevel.Optimal),
        ("xl/_rels/workbook.xml.rels", Encoding.UTF8.GetBytes("""
            <?xml version="1.0" encoding="UTF-8"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
            </Relationships>
            """.Trim()), CompressionLevel.Optimal),
        ("xl/worksheets/sheet1.xml", Encoding.UTF8.GetBytes($"""
            <?xml version="1.0" encoding="UTF-8"?>
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <sheetData>
                <row r="1"><c r="A1" t="inlineStr"><is><t>{System.Security.SecurityElement.Escape(cellText)}</t></is></c></row>
              </sheetData>
            </worksheet>
            """.Trim()), CompressionLevel.Optimal));

    private static byte[] MakePptx(string slideText) => MakeZip(
        ("[Content_Types].xml", Encoding.UTF8.GetBytes("""
            <?xml version="1.0" encoding="UTF-8"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/ppt/presentation.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml"/>
              <Override PartName="/ppt/slides/slide1.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.slide+xml"/>
            </Types>
            """.Trim()), CompressionLevel.Optimal),
        ("_rels/.rels", Encoding.UTF8.GetBytes("""
            <?xml version="1.0" encoding="UTF-8"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="ppt/presentation.xml"/>
            </Relationships>
            """.Trim()), CompressionLevel.Optimal),
        ("ppt/presentation.xml", Encoding.UTF8.GetBytes("""
            <?xml version="1.0" encoding="UTF-8"?>
            <p:presentation xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
              <p:sldIdLst><p:sldId id="256" r:id="rId1"/></p:sldIdLst>
            </p:presentation>
            """.Trim()), CompressionLevel.Optimal),
        ("ppt/_rels/presentation.xml.rels", Encoding.UTF8.GetBytes("""
            <?xml version="1.0" encoding="UTF-8"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/slide" Target="slides/slide1.xml"/>
            </Relationships>
            """.Trim()), CompressionLevel.Optimal),
        ("ppt/slides/slide1.xml", Encoding.UTF8.GetBytes($"""
            <?xml version="1.0" encoding="UTF-8"?>
            <p:sld xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main" xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main">
              <p:cSld><p:spTree><p:sp><p:txBody><a:p><a:r><a:t>{System.Security.SecurityElement.Escape(slideText)}</a:t></a:r></a:p></p:txBody></p:sp></p:spTree></p:cSld>
            </p:sld>
            """.Trim()), CompressionLevel.Optimal));

    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGP4z8DwHwAFAAH/iZk9HQAAAABJRU5ErkJggg==");

    [Trait("Category", "Docker")]
    [DockerFact]
    public async Task DockerExtractsDocumentsImagesAdversarialFilesAndProtectsSecrets()
    {
        const string key = "sk-deepseek-ATT-LEAK-CHECK-99";
        const string planted = "ghp_ATT_PLANTED_SECRET_123456";

        using var f = new KrevuFactory(record: true);
        var c = f.CreateClient();
        var dir = Path.Combine(f.DataDir, "work", "att-docker");
        Directory.CreateDirectory(dir);
        await c.PutAsync("/api/secrets/model-key", TestApi.Body(new JsonObject { ["provider"] = "DeepSeek", ["key"] = key }));
        var proj = await TestApi.Read<Project>(await c.PostAsync("/api/projects", TestApi.Body(new JsonObject { ["folder"] = dir })));
        var chat = await TestApi.Read<Chat>(await c.PostAsync("/api/chats", TestApi.Body(new JsonObject { ["projectId"] = proj.Id, ["prompt"] = "Extract docs" })));

        // Build a zip decompression bomb disguised as .docx (>50 MB decompressed payload).
        var bombBytes = MakeZip(("word/document.xml", Encoding.ASCII.GetBytes(new string('A', 60 * 1024 * 1024)), CompressionLevel.SmallestSize));

        var uploads = new (string Name, byte[] Bytes, string ExpectedStatus, string? ExpectedText)[]
        {
            ("notes.txt", Encoding.UTF8.GetBytes($"Plain line {key} and {planted}"), "extracted", "Plain line"),
            ("readme.md", "# Markdown Title\nBody".ToCharArray().Select(ch => (byte)ch).ToArray(), "extracted", "Markdown Title"),
            ("data.csv", "col1,col2\nval1,val2\n"u8.ToArray(), "extracted", "col1 | col2"),
            ("config.json", """{"hello":"json-world"}"""u8.ToArray(), "extracted", "json-world"),
            ("spec.pdf", MakeMinimalPdf("Hello PDF Stream", "/OpenAction << /S /JavaScript /JS (app.alert(1)) >>"), "extracted", "Hello PDF Stream"),
            ("doc.docx", MakeDocx("Hello Word Docx", withFakeMacro: true), "extracted", "Hello Word Docx"),
            ("sheet.xlsx", MakeXlsx("Hello Sheet Xlsx"), "extracted", "Hello Sheet Xlsx"),
            ("slides.pptx", MakePptx("Hello Slide Pptx"), "extracted", "Hello Slide Pptx"),
            ("mockup.png", OnePixelPng, "image", null),
            ("bomb.docx", bombBytes, "failed", null),
        };

        var attIds = new List<string>();
        foreach (var u in uploads)
        {
            var res = await c.PostAsync("/api/attachments", FileContent(u.Name, u.Bytes));
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            attIds.Add((await TestApi.Read<Attachment>(res)).Id);
        }

        // 10 attachments <= limit -> run starts cleanly, each attachment extracted in offline container.
        var startRes = await c.PostAsync("/api/runs", TestApi.Body(new JsonObject
        {
            ["chatId"] = chat.Id,
            ["prompt"] = "Read all 10 attachments",
            ["attachments"] = new JsonArray(attIds.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray()),
        }));
        Assert.Equal(HttpStatusCode.OK, startRes.StatusCode);
        var started = await TestApi.Read<StartRunResult>(startRes);
        Assert.True(started.Ok);
        var runId = started.RunId!;

        var eventsJson = await c.GetStringAsync($"/api/runs/{runId}/events");
        var events = JsonNode.Parse(eventsJson)!["events"]!.AsArray()
            .Select(n => n?["event"])
            .Where(n => n?["type"]?.GetValue<string>() == "attachment.added")
            .Select(n => KrevuJson.Read<Attachment>(n!["payload"]!["attachment"]!.ToJsonString()))
            .ToList();
        Assert.Equal(10, events.Count);

        foreach (var (u, ev) in uploads.Zip(events))
        {
            Assert.Equal(u.Name, ev.Name);
            Assert.NotNull(ev.ExtractionStatus);
            Assert.Equal(u.ExpectedStatus, Wire.Enum(ev.ExtractionStatus!.Value));
            if (u.ExpectedStatus == "extracted")
            {
                Assert.NotNull(ev.ExtractedFileId);
                var path = Path.Combine(f.DataDir, "runs", runId, "files", ev.ExtractedFileId!);
                Assert.True(File.Exists(path));
                var extracted = await File.ReadAllTextAsync(path);
                Assert.Contains(u.ExpectedText!, extracted);
                Assert.DoesNotContain(key, extracted);
                Assert.DoesNotContain(planted, extracted);
            }
            else if (u.ExpectedStatus == "image")
            {
                Assert.NotNull(ev.ExtractedFileId);
            }
            else
            {
                Assert.False(string.IsNullOrWhiteSpace(ev.Error));
            }
        }

        // Trace contains names and sizes only, never extracted text or secrets.
        var traceJson = await c.GetStringAsync($"/api/runs/{runId}/trace");
        Assert.Contains("notes.txt", traceJson);
        Assert.Contains("spec.pdf", traceJson);
        Assert.DoesNotContain("Hello PDF Stream", traceJson);
        Assert.DoesNotContain("Plain line", traceJson);
        Assert.DoesNotContain(key, traceJson);
        Assert.DoesNotContain(planted, traceJson);
        Assert.DoesNotContain(key, eventsJson);
        Assert.DoesNotContain(planted, eventsJson);
        Assert.DoesNotContain(f.Logs.Lines, l => l.Contains(key) || l.Contains(planted));

        // Corrupt PDF also returns failed safely without breaking extraction service.
        var sandbox = f.Service<SandboxService>();
        var badPdf = await sandbox.ExtractAttachmentAsync(runId, "%PDF-corrupt\x00\xff"u8.ToArray(), ".pdf", TimeSpan.FromSeconds(15));
        Assert.False(badPdf.Ok);

        // Tiny host timeout kills and removes extraction container cleanly.
        var timedOut = await sandbox.ExtractAttachmentAsync(runId, "hello"u8.ToArray(), ".txt", TimeSpan.FromMilliseconds(5));
        Assert.False(timedOut.Ok);

        // Zero leftover extraction containers.
        var docker = new DockerCli();
        var ps = await docker.RunAsync(["ps", "-a", "--filter", $"label=krevu.run={runId}", "--format", "{{.Names}}"], timeout: TimeSpan.FromSeconds(15));
        Assert.DoesNotContain("krevu-extract", ps.Text);
    }
}
