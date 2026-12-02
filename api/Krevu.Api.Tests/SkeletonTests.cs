using System.Net;
using System.Text;
using Krevu.Api.Data;
using Krevu.Api.Logging;
using Krevu.Api.Secrets;
using Krevu.Api.Services;
using Krevu.Contracts;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Krevu.Api.Tests;

/// <summary>Step 2: data folder, database, health, secrets and logs.</summary>
public class SkeletonTests
{
    private const string FakeKey = "sk-test-not-a-real-key-0000";

    [Fact]
    public async Task HealthReportsApiDatabaseAndWorker()
    {
        using var f = new KrevuFactory();
        var res = await f.CreateClient().GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var health = KrevuJson.Read<HealthReport>(await res.Content.ReadAsStringAsync());
        Assert.Equal(HealthReportDatabase.Ok, health.Database);
        Assert.Equal(HealthReportWorker.Stopped, health.Worker);   // turned off in this test
        Assert.Equal(HealthReportStatus.Degraded, health.Status);
        Assert.Equal("0.2.0", health.Version);
    }

    [Fact]
    public async Task DatabaseIsCreatedInTheDataFolderWithEveryTable()
    {
        using var f = new KrevuFactory();
        await f.CreateClient().GetAsync("/health");
        Assert.True(File.Exists(Path.Combine(f.DataDir, "krevu.db")));
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
        var conn = db.Database.GetDbConnection();
        await conn.OpenAsync();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table'";
        var tables = new List<string>();
        using (var r = await cmd.ExecuteReaderAsync()) while (await r.ReadAsync()) tables.Add(r.GetString(0));
        foreach (var t in new[] { "Projects", "Chats", "Runs", "Events", "Gates", "Settings", "Attachments", "ToolAudit" })
            Assert.Contains(t, tables);
    }

    [Fact]
    public async Task EventsAreAppendOnlyAndUniqueOnRunAndSeq()
    {
        using var f = new KrevuFactory();
        await f.CreateClient().GetAsync("/health");
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
        db.Events.Add(new EventRow { RunId = "run_1", Seq = 1, Type = "run.started", At = "2026-12-02T09:30:00.000Z", Json = "{}" });
        await db.SaveChangesAsync();

        var row = await db.Events.SingleAsync();
        row.Json = "{\"changed\":true}";
        Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
        db.ChangeTracker.Clear();

        // The database refuses too, whoever asks.
        await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("UPDATE Events SET Type = 'changed'"));
        await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM Events"));

        db.Events.Add(new EventRow { RunId = "run_1", Seq = 1, Type = "run.started", At = "2026-12-02T09:30:00.000Z", Json = "{}" });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task DataFolderComesFromKrevuDataDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "krevu-env-" + Guid.NewGuid().ToString("N")[..8]);
        Environment.SetEnvironmentVariable("KREVU_DATA_DIR", dir);
        try
        {
            var opts = KrevuOptions.Resolve(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
            Assert.Equal(Path.GetFullPath(dir), opts.DataDir);
        }
        finally
        {
            Environment.SetEnvironmentVariable("KREVU_DATA_DIR", null);
        }
        var fallback = KrevuOptions.Resolve(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Krevu"), fallback.DataDir);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task ModelKeyIsWriteOnly()
    {
        using var f = new KrevuFactory();
        var client = f.CreateClient();
        var res = await client.PutAsync("/api/secrets/model-key",
            new StringContent($$"""{"provider":"DeepSeek","key":"{{FakeKey}}"}""", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
        Assert.Equal("", await res.Content.ReadAsStringAsync());

        // Stored in the secret store, listed in the settings by ID only.
        Assert.Equal(1, f.Secrets.Count);
        using var scope = f.Services.CreateScope();
        var settings = await scope.ServiceProvider.GetRequiredService<SettingsStore>().GetAsync();
        var info = Assert.Single(settings.ModelKeys);
        Assert.Equal("DeepSeek", info.Provider);
        Assert.Equal(FakeKey, f.Secrets.Read(SettingsStore.SecretName(info.Id)));
        Assert.DoesNotContain(FakeKey, KrevuJson.Write(settings));

        // Nothing in the database or the logs holds it.
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        var dbBytes = await File.ReadAllBytesAsync(Path.Combine(f.DataDir, "krevu.db"));
        Assert.DoesNotContain(FakeKey, Encoding.UTF8.GetString(dbBytes));
        Assert.DoesNotContain(f.Logs.Lines, l => l.Contains(FakeKey));

        // There is no way to read it back.
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await client.GetAsync("/api/secrets/model-key")).StatusCode);

        // Removing it deletes the secret.
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/secrets/model-key/{info.Id}")).StatusCode);
        Assert.Equal(0, f.Secrets.Count);
    }

    [Fact]
    public async Task ModelKeyBodyIsValidated()
    {
        using var f = new KrevuFactory();
        var res = await f.CreateClient().PutAsync("/api/secrets/model-key",
            new StringContent("""{"provider":"DeepSeek","key":""}""", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var error = KrevuJson.Read<ApiError>(await res.Content.ReadAsStringAsync());
        Assert.Equal(ApiErrorError.InvalidBody, error.Error);
        Assert.NotEmpty(error.Details!);
    }

    [Fact]
    public void RedactorMasksNamesPatternsAndKnownSecrets()
    {
        Redactor.AddSecret("plain-secret-value-123");
        Assert.Equal("[redacted]", Redactor.Value("apiKey", "anything"));
        Assert.Equal("[redacted]", Redactor.Value("Authorization", "Bearer abc"));
        Assert.Equal("run_1", Redactor.Value("runId", "run_1"));
        Assert.Equal("key is [redacted] ok", Redactor.Text($"key is {FakeKey} ok"));
        Assert.Equal("auth [redacted]", Redactor.Text("auth Bearer abc.def-123"));
        Assert.Equal("x [redacted] y", Redactor.Text("x plain-secret-value-123 y"));
        var json = Redactor.Json("""{"provider":"DeepSeek","key":"zzz","nested":{"token":"t","path":"src/a.ts"}}""");
        Assert.Equal("""{"provider":"DeepSeek","key":"[redacted]","nested":{"token":"[redacted]","path":"src/a.ts"}}""", json);
        Redactor.ForgetSecret("plain-secret-value-123");
    }

    [Fact]
    public void LoggerRedactsStructuredFieldsAndMessages()
    {
        var sink = new MemoryLogSink();
        using var provider = new JsonLoggerProvider([sink]);
        var log = provider.CreateLogger("test");
        log.LogInformation("Stored {Key} for {Provider}", "abcdefghijk-secret", "DeepSeek");
        log.LogInformation("Header was {Header}", $"Bearer {FakeKey}");
        var all = string.Join("\n", sink.Lines);
        Assert.DoesNotContain("abcdefghijk-secret", all);
        Assert.DoesNotContain(FakeKey, all);
        Assert.Contains("DeepSeek", all);
    }

    [Fact]
    public void WindowsCredentialStoreRoundTrips()
    {
        if (!OperatingSystem.IsWindows()) return;
        var store = new WindowsCredentialStore();
        var name = $"Krevu-test/{Guid.NewGuid():N}";
        try
        {
            Assert.Null(store.Read(name));
            store.Write(name, "test-value-not-a-secret-1");
            Assert.Equal("test-value-not-a-secret-1", store.Read(name));
        }
        finally
        {
            Assert.True(store.Delete(name));
        }
        Assert.Null(store.Read(name));
        Assert.False(store.Delete(name));
    }
}
