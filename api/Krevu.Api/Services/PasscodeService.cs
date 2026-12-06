using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Krevu.Api.Data;
using Krevu.Api.Http;
using Microsoft.EntityFrameworkCore;

namespace Krevu.Api.Services;

/// <summary>
/// Optional local passcode authentication for single-user deployments (Part D).
/// Off by default. Uses PBKDF2-SHA256 (210,000 iterations, per-passcode 16-byte random salt),
/// constant-time verification, exponential lockout after consecutive failures, and expiring
/// HttpOnly/Bearer session tokens. Plaintext passcodes are never stored or logged.
/// </summary>
public sealed class PasscodeService(IServiceScopeFactory scopes, TimeProvider time, ILogger<PasscodeService> log)
{
    public const string RowKey = "passcode";
    public const string CookieName = "krevu_session";
    public const int Iterations = 210_000;
    public const int LockoutThreshold = 5;
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(12);
    public static readonly TimeSpan MaxLockout = TimeSpan.FromMinutes(15);

    private sealed record StoredPasscode(string Hash, string UpdatedAt);
    private sealed record SessionEntry(DateTimeOffset ExpiresAt);

    public sealed record AuthStatus(bool Enabled, bool Authenticated, string? LockedUntil, int? RetryAfterSeconds);
    public sealed record UnlockOutcome(bool Ok, int StatusCode, string Code, string Message, AuthStatus Status, string? RawToken = null);

    private readonly object _lockSync = new();
    private readonly ConcurrentDictionary<string, SessionEntry> _sessions = new();
    private int _failures;
    private DateTimeOffset? _lockedUntil;

    private async Task<StoredPasscode?> ReadStoredAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
        var row = await db.Settings.AsNoTracking().FirstOrDefaultAsync(r => r.Key == RowKey, ct);
        if (row is null) return null;
        try { return JsonSerializer.Deserialize<StoredPasscode>(row.Json); }
        catch { return null; }
    }

    public async Task<bool> IsEnabledAsync(CancellationToken ct = default) =>
        await ReadStoredAsync(ct) is { Hash.Length: > 0 };

    public bool HasValidSession(HttpContext ctx)
    {
        var token = ExtractToken(ctx);
        if (string.IsNullOrEmpty(token)) return false;
        var hash = HashToken(token);
        if (!_sessions.TryGetValue(hash, out var entry)) return false;
        var now = time.GetUtcNow();
        if (now >= entry.ExpiresAt)
        {
            _sessions.TryRemove(hash, out _);
            return false;
        }
        return true;
    }

    public async Task<AuthStatus> StatusAsync(HttpContext ctx, CancellationToken ct = default)
    {
        var enabled = await IsEnabledAsync(ct);
        var authenticated = !enabled || HasValidSession(ctx);
        var (until, retry) = LockoutInfo();
        return new(enabled, authenticated, until?.ToString("O"), retry);
    }

    public async Task<UnlockOutcome> UnlockAsync(string? passcode, HttpContext ctx, CancellationToken ct = default)
    {
        var stored = await ReadStoredAsync(ct);
        if (stored is null)
            return new(true, StatusCodes.Status200OK, "ok", "Passcode is off.", new(false, true, null, null));

        var now = time.GetUtcNow();
        lock (_lockSync)
        {
            if (_lockedUntil is { } u && now < u)
            {
                var secs = Math.Max(1, (int)Math.Ceiling((u - now).TotalSeconds));
                return new(false, StatusCodes.Status429TooManyRequests, "conflict",
                    $"Too many incorrect attempts. Try again in {secs} s.",
                    new(true, false, u.ToString("O"), secs));
            }
        }

        if (string.IsNullOrEmpty(passcode) || !VerifyHash(passcode, stored.Hash))
        {
            DateTimeOffset? lockedUntil = null;
            int? retryAfter = null;
            lock (_lockSync)
            {
                _failures++;
                if (_failures >= LockoutThreshold)
                {
                    var seconds = Math.Min(MaxLockout.TotalSeconds, 5.0 * Math.Pow(2, _failures - LockoutThreshold));
                    _lockedUntil = now.AddSeconds(seconds);
                    lockedUntil = _lockedUntil;
                    retryAfter = (int)Math.Ceiling(seconds);
                }
            }
            if (retryAfter is not null)
            {
                return new(false, StatusCodes.Status429TooManyRequests, "conflict",
                    $"Too many incorrect attempts. Try again in {retryAfter} s.",
                    new(true, false, lockedUntil?.ToString("O"), retryAfter));
            }
            return new(false, StatusCodes.Status401Unauthorized, "unauthorized",
                "Incorrect passcode.", new(true, false, null, null));
        }

        lock (_lockSync)
        {
            _failures = 0;
            _lockedUntil = null;
        }
        var rawToken = MintSession(ctx);
        return new(true, StatusCodes.Status200OK, "ok", "Unlocked.", new(true, true, null, null), rawToken);
    }

    public void Logout(HttpContext ctx)
    {
        var token = ExtractToken(ctx);
        if (!string.IsNullOrEmpty(token))
            _sessions.TryRemove(HashToken(token), out _);
        ctx.Response.Cookies.Delete(CookieName, new CookieOptions { Path = "/" });
    }

    public async Task<(bool Ok, int StatusCode, string Code, string Message)> SetPasscodeAsync(
        string? currentPasscode, string? newPasscode, HttpContext? ctx, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(newPasscode) || newPasscode.Length < 4 || newPasscode.Length > 128)
            return (false, StatusCodes.Status400BadRequest, "invalid_body", "Passcode must be 4 to 128 characters.");

        var stored = await ReadStoredAsync(ct);
        if (stored is not null && (string.IsNullOrEmpty(currentPasscode) || !VerifyHash(currentPasscode, stored.Hash)))
            return (false, StatusCodes.Status401Unauthorized, "unauthorized", "Current passcode is incorrect.");

        var hash = HashPasscode(newPasscode);
        var json = JsonSerializer.Serialize(new StoredPasscode(hash, Clock.Now(time)));

        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
        var row = await db.Settings.FindAsync([RowKey], ct);
        if (row is null) db.Settings.Add(new SettingRow { Key = RowKey, Json = json });
        else row.Json = json;
        await db.SaveChangesAsync(ct);

        _sessions.Clear();
        lock (_lockSync) { _failures = 0; _lockedUntil = null; }
        if (ctx is not null) MintSession(ctx);
        log.LogInformation("Local passcode hash updated.");
        return (true, StatusCodes.Status200OK, "ok", "Local passcode updated.");
    }

    public async Task<(bool Ok, int StatusCode, string Code, string Message)> DisablePasscodeAsync(
        string? currentPasscode, HttpContext? ctx, CancellationToken ct = default)
    {
        var stored = await ReadStoredAsync(ct);
        if (stored is null)
            return (true, StatusCodes.Status200OK, "ok", "Local passcode is already off.");
        if (string.IsNullOrEmpty(currentPasscode) || !VerifyHash(currentPasscode, stored.Hash))
            return (false, StatusCodes.Status401Unauthorized, "unauthorized", "Current passcode is incorrect.");

        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
        var row = await db.Settings.FindAsync([RowKey], ct);
        if (row is not null)
        {
            db.Settings.Remove(row);
            await db.SaveChangesAsync(ct);
        }
        _sessions.Clear();
        lock (_lockSync) { _failures = 0; _lockedUntil = null; }
        if (ctx is not null) ctx.Response.Cookies.Delete(CookieName, new CookieOptions { Path = "/" });
        log.LogInformation("Local passcode disabled.");
        return (true, StatusCodes.Status200OK, "ok", "Local passcode disabled.");
    }

    public static async Task<bool> ResetFromCliAsync(KrevuDb db, CancellationToken ct = default)
    {
        var row = await db.Settings.FindAsync([RowKey], ct);
        if (row is null) return false;
        db.Settings.Remove(row);
        await db.SaveChangesAsync(ct);
        return true;
    }

    private string MintSession(HttpContext ctx)
    {
        var raw = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var expires = time.GetUtcNow().Add(SessionLifetime);
        _sessions[HashToken(raw)] = new(expires);
        ctx.Response.Cookies.Append(CookieName, raw, new CookieOptions
        {
            Path = "/",
            HttpOnly = true,
            SameSite = SameSiteMode.Strict,
            IsEssential = true,
            Expires = expires,
        });
        return raw;
    }

    private (DateTimeOffset? Until, int? RetryAfterSeconds) LockoutInfo()
    {
        var now = time.GetUtcNow();
        lock (_lockSync)
        {
            if (_lockedUntil is { } u && now < u)
                return (u, Math.Max(1, (int)Math.Ceiling((u - now).TotalSeconds)));
            return (null, null);
        }
    }

    private static string? ExtractToken(HttpContext ctx)
    {
        var auth = ctx.Request.Headers.Authorization.ToString();
        if (auth.StartsWith("Bearer ", StringComparison.Ordinal))
            return auth["Bearer ".Length..].Trim();
        if (ctx.Request.Cookies.TryGetValue(CookieName, out var ck) && !string.IsNullOrEmpty(ck))
            return ck;
        return null;
    }

    private static string HashToken(string raw) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));

    public static string HashPasscode(string passcode)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var derived = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(passcode), salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2$sha256${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(derived)}";
    }

    public static bool VerifyHash(string passcode, string encoded)
    {
        var parts = encoded.Split('$');
        if (parts.Length != 5 || parts[0] != "pbkdf2" || parts[1] != "sha256") return false;
        if (!int.TryParse(parts[2], out var iter) || iter < 10_000) return false;
        try
        {
            var salt = Convert.FromBase64String(parts[3]);
            var expected = Convert.FromBase64String(parts[4]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(passcode), salt, iter, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch { return false; }
    }
}
