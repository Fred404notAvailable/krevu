using System.IO.Compression;
using System.Net;
using System.Text.Json.Nodes;
using Krevu.Api.Data;
using Krevu.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace Krevu.Api.Tests;

[Collection("ProcessEnvironment")]
public sealed class PartHDataSafetyAndSecurityTests
{
    [Fact]
    public async Task AllEfCoreMigrations_UpgradeSequentiallyFromInitialSchemaWithoutDataLoss()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"krevu-mig-{Guid.NewGuid():N}.db");
        try
        {
            var opts = new DbContextOptionsBuilder<KrevuDb>()
                .UseSqlite($"Data Source={dbPath}")
                .Options;

            await using var db = new KrevuDb(opts);
            var migrator = db.Database.GetService<IMigrator>();
            var migrations = db.Database.GetMigrations().ToList();
            Assert.Contains("20261202155234_Initial", migrations);
            Assert.True(migrations.Count >= 8);

            // Migrate to the very first schema version (Initial) and seed initial rows.
            await migrator.MigrateAsync(migrations[0]);
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO Projects (Id, Name, Folder, Branch, CreatedAt) VALUES ('proj_m1', 'Migrated', 'C:/tmp/m1', 'main', '2026-12-01T00:00:00Z');");
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO Chats (Id, ProjectId, Title, CreatedAt, UpdatedAt, Pinned, Archived, MessagesJson) VALUES ('chat_m1', 'proj_m1', 'Old chat', '2026-12-01T00:00:00Z', '2026-12-01T00:00:00Z', 0, 0, '[]');");

            // Step sequentially through EVERY subsequent migration version to current.
            for (var i = 1; i < migrations.Count; i++)
                await migrator.MigrateAsync(migrations[i]);

            var proj = await db.Projects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == "proj_m1");
            Assert.NotNull(proj);
            Assert.Equal("Migrated", proj.Name);

            var chat = await db.Chats.AsNoTracking().FirstOrDefaultAsync(c => c.Id == "chat_m1");
            Assert.NotNull(chat);
            Assert.Null(chat.RemovedAt);
        }
        finally
        {
            try { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); File.Delete(dbPath); } catch { }
        }
    }

    [Fact]
    public async Task BackupRestore_RoundTripsData_And_BlocksZipSlip()
    {
        using var f = new KrevuFactory();
        var c = f.CreateClient();
        var safety = f.Services.GetRequiredService<DataSafetyService>();

        var sampleFile = Path.Combine(f.DataDir, "files", "run_b1", "shot.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(sampleFile)!);
        await File.WriteAllTextAsync(sampleFile, "important artifact");

        var res = await c.PostAsync("/api/data/backup", null);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var json = JsonNode.Parse(await res.Content.ReadAsStringAsync())!;
        var archivePath = (string)json["archivePath"]!;
        Assert.True(File.Exists(archivePath));
        Assert.True((int)json["entryCount"]! >= 1);

        var restoreDir = Path.Combine(Path.GetTempPath(), $"krevu-restore-{Guid.NewGuid():N}");
        try
        {
            var count = DataSafetyService.RestoreBackup(archivePath, restoreDir);
            Assert.True(count >= 1);
            Assert.Equal("important artifact", await File.ReadAllTextAsync(Path.Combine(restoreDir, "files", "run_b1", "shot.txt")));

            // Zip-slip archive must throw before writing outside targetDir.
            var badZip = Path.Combine(Path.GetTempPath(), $"krevu-bad-{Guid.NewGuid():N}.zip");
            try
            {
                using (var z = ZipFile.Open(badZip, ZipArchiveMode.Create))
                {
                    var e = z.CreateEntry("../../escape.txt");
                    using var s = new StreamWriter(e.Open());
                    await s.WriteAsync("evil");
                }
                Assert.Throws<InvalidOperationException>(() => DataSafetyService.RestoreBackup(badZip, restoreDir));
            }
            finally { try { File.Delete(badZip); } catch { } }
        }
        finally
        {
            try { Directory.Delete(restoreDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task RetentionPruning_RemovesOnlyExpiredFinishedRunArtifacts_And_HonorsZeroKeepForever()
    {
        using var f = new KrevuFactory();
        var c = f.CreateClient();
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();

        var oldRunDir = Path.Combine(f.DataDir, "files", "run_old");
        var oldSnapDir = Path.Combine(f.DataDir, "snapshots", "run_old");
        var freshRunDir = Path.Combine(f.DataDir, "files", "run_fresh");
        Directory.CreateDirectory(oldRunDir);
        Directory.CreateDirectory(oldSnapDir);
        Directory.CreateDirectory(freshRunDir);
        await File.WriteAllTextAsync(Path.Combine(oldRunDir, "s1.png"), "old");
        await File.WriteAllTextAsync(Path.Combine(oldSnapDir, "snap.json"), "{}");
        await File.WriteAllTextAsync(Path.Combine(freshRunDir, "s2.png"), "new");

        db.Runs.AddRange(
            new RunRow
            {
                Id = "run_old", ChatId = "chat_1", ProjectId = "proj_1", Prompt = "old",
                Phase = "done", StartedAt = "2020-01-01T00:00:00Z", FinishedAt = "2020-01-01T00:05:00Z", CostCap = 2,
            },
            new RunRow
            {
                Id = "run_fresh", ChatId = "chat_1", ProjectId = "proj_1", Prompt = "fresh",
                Phase = "done", StartedAt = DateTimeOffset.UtcNow.ToString("O"), FinishedAt = DateTimeOffset.UtcNow.ToString("O"), CostCap = 2,
            });
        await db.SaveChangesAsync();

        // retentionDays = 0 keeps everything.
        var zeroRes = JsonNode.Parse(await (await c.PostAsync("/api/data/prune", TestApi.Body(new JsonObject { ["retentionDays"] = 0 }))).Content.ReadAsStringAsync())!;
        Assert.Equal(0, (int)zeroRes["prunedRuns"]!);
        Assert.True(File.Exists(Path.Combine(oldRunDir, "s1.png")));

        // retentionDays = 7 prunes old run artifacts & snapshots, preserves recent run.
        var pruneRes = JsonNode.Parse(await (await c.PostAsync("/api/data/prune", TestApi.Body(new JsonObject { ["retentionDays"] = 7 }))).Content.ReadAsStringAsync())!;
        Assert.Equal(1, (int)pruneRes["prunedRuns"]!);
        Assert.False(Directory.Exists(oldRunDir));
        Assert.False(Directory.Exists(oldSnapDir));
        Assert.True(File.Exists(Path.Combine(freshRunDir, "s2.png")));
    }

    [Fact]
    public async Task TrustBoundaries_RejectForeignOriginAndUnauthenticatedWorkerCalls()
    {
        using var f = new KrevuFactory();
        var c = f.CreateClient();

        using var csrfReq = new HttpRequestMessage(HttpMethod.Post, "/api/crew/reset");
        csrfReq.Headers.Add("Origin", "https://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await c.SendAsync(csrfReq)).StatusCode);

        using var noTokenWorker = new HttpRequestMessage(HttpMethod.Post, "/internal/events");
        noTokenWorker.Content = TestApi.Body(new JsonObject { ["type"] = "log.line" });
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.SendAsync(noTokenWorker)).StatusCode);
    }
}
