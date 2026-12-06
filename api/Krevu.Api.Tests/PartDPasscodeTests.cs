using System.Net;
using System.Net.WebSockets;
using System.Text.Json.Nodes;
using Krevu.Api.Data;
using Krevu.Api.Services;
using Krevu.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Krevu.Api.Tests;

[Collection("ProcessEnvironment")]
public sealed class PartDPasscodeTests
{
    private sealed class MutableTime(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task Passcode_OffByDefault_ThenProtectsRestWsIdeAndPreview_WithHashLockoutExpiryAndCliReset()
    {
        var clock = new MutableTime(new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero));
        using var f = new KrevuFactory(
            settings: new Dictionary<string, string?> { ["Krevu:AllowedOrigins"] = "http://127.0.0.1:5173" },
            record: true,
            kestrel: true,
            services: s =>
            {
                s.AddSingleton<TimeProvider>(clock);
            });
        var baseClient = f.CreateClient();
        using var c = new HttpClient(new HttpClientHandler { UseCookies = false, UseProxy = false }) { BaseAddress = baseClient.BaseAddress };

        // 1. Off by default: normal endpoints succeed with zero session.
        var status0 = JsonNode.Parse(await (await c.GetAsync("/api/auth/status")).Content.ReadAsStringAsync())!.AsObject();
        Assert.False((bool)status0["enabled"]!);
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/settings")).StatusCode);

        // 2. Enable passcode -> stored ONLY as PBKDF2 hash on disk, never plaintext or in logs.
        const string secretPass = "krevu-unlock-9482";
        var setRes = await c.PutAsync("/api/auth/passcode", TestApi.Body(new JsonObject { ["newPasscode"] = secretPass }));
        Assert.Equal(HttpStatusCode.OK, setRes.StatusCode);

        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
            var rows = await db.Settings.AsNoTracking().ToListAsync();
            var passRow = Assert.Single(rows, r => r.Key == PasscodeService.RowKey);
            Assert.Contains("pbkdf2$sha256$", passRow.Json);
            Assert.DoesNotContain(secretPass, passRow.Json);
        }
        Assert.All(f.Logs.Lines, e => Assert.DoesNotContain(secretPass, e));

        // 3. With passcode enabled, unauthenticated REST, WS, IDE, and Preview all refuse with 401.
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/settings")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/projects")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/runs/run_1/ide/")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/runs/run_1/preview/")).StatusCode);

        // WebSocket stream refused with 401 before upgrade when unauthenticated.
        var baseUri = f.ClientOptions.BaseAddress!;
        var wsUri = new Uri($"ws://{baseUri.Authority}/api/runs/run_1/stream?afterSeq=0");
        using (var ws = new ClientWebSocket())
        {
            ws.Options.SetRequestHeader("Origin", "http://127.0.0.1:5173");
            await Assert.ThrowsAsync<WebSocketException>(() => ws.ConnectAsync(wsUri, CancellationToken.None));
        }

        // Origin check still enforces 403 on bad origin even for auth endpoints.
        using (var badOrig = new HttpRequestMessage(HttpMethod.Get, "/api/auth/status"))
        {
            badOrig.Headers.Add("Origin", "https://evil.example");
            Assert.Equal(HttpStatusCode.Forbidden, (await c.SendAsync(badOrig)).StatusCode);
        }

        // 4. Lockout after repeated failures -> returns 429, then recovers after backoff.
        for (var i = 0; i < PasscodeService.LockoutThreshold - 1; i++)
        {
            var bad = await c.PostAsync("/api/auth/unlock", TestApi.Body(new JsonObject { ["passcode"] = "wrong" }));
            Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode);
        }
        var locked = await c.PostAsync("/api/auth/unlock", TestApi.Body(new JsonObject { ["passcode"] = "wrong" }));
        Assert.Equal((HttpStatusCode)429, locked.StatusCode);
        // Even correct passcode is blocked while locked out!
        var lockedValid = await c.PostAsync("/api/auth/unlock", TestApi.Body(new JsonObject { ["passcode"] = secretPass }));
        Assert.Equal((HttpStatusCode)429, lockedValid.StatusCode);

        clock.Now = clock.Now.AddSeconds(10);
        var unlockRes = await c.PostAsync("/api/auth/unlock", TestApi.Body(new JsonObject { ["passcode"] = secretPass }));
        Assert.Equal(HttpStatusCode.OK, unlockRes.StatusCode);
        var unlockJson = JsonNode.Parse(await unlockRes.Content.ReadAsStringAsync())!.AsObject();
        var token = (string)unlockJson["token"]!;
        Assert.False(string.IsNullOrEmpty(token));

        // 5. Authenticated bearer token unlocks REST cleanly.
        using (var authedReq = new HttpRequestMessage(HttpMethod.Get, "/api/settings"))
        {
            authedReq.Headers.Add("Authorization", $"Bearer {token}");
            Assert.Equal(HttpStatusCode.OK, (await c.SendAsync(authedReq)).StatusCode);
        }

        // 6. Session expires after SessionLifetime (12 h).
        clock.Now = clock.Now.Add(PasscodeService.SessionLifetime).AddMinutes(1);
        using (var expiredReq = new HttpRequestMessage(HttpMethod.Get, "/api/settings"))
        {
            expiredReq.Headers.Add("Authorization", $"Bearer {token}");
            Assert.Equal(HttpStatusCode.Unauthorized, (await c.SendAsync(expiredReq)).StatusCode);
        }

        // 7. CLI-only reset removes passcode hash cleanly and unlocks API access.
        using (var scope = f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
            Assert.True(await PasscodeService.ResetFromCliAsync(db));
        }
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/settings")).StatusCode);
        Assert.All(f.Logs.Lines, e => Assert.DoesNotContain(secretPass, e));
    }
}
