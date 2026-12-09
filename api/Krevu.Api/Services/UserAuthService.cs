using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Krevu.Api.Data;
using Krevu.Api.Http;
using Microsoft.EntityFrameworkCore;

namespace Krevu.Api.Services;

/// <summary>
/// Multi-user account authentication with persistent SQLite sessions and RBAC roles
/// ("admin", "developer", "viewer"). Reuses PBKDF2-SHA256 hashing and HttpOnly cookies.
/// When no user accounts exist and RequireAuth is false, localhost dev remains open.
/// </summary>
public sealed partial class UserAuthService(IServiceScopeFactory scopes, KrevuOptions options, TimeProvider time, ILogger<UserAuthService> log)
{
    public static readonly string[] Roles = ["admin", "developer", "viewer"];
    public static readonly TimeSpan ShortSession = TimeSpan.FromHours(12);
    public static readonly TimeSpan LongSession = TimeSpan.FromDays(7);
    private const int LockoutThreshold = 5;
    private static readonly TimeSpan MaxLockout = TimeSpan.FromMinutes(15);

    [GeneratedRegex(@"^[^\s@]+@[^\s@]+\.[^\s@]+$")]
    private static partial Regex EmailPattern();

    public sealed record UserPrincipal(string UserId, string Email, string Name, string Role);
    public sealed record UserSummary(string UserId, string Email, string Name, string Role, bool Disabled, string CreatedAt);
    public sealed record AuthResult(bool Ok, int StatusCode, string Code, string Message, UserPrincipal? User = null, string? RawToken = null, int? RetryAfterSeconds = null);

    private readonly SemaphoreSlim _regGate = new(1, 1);
    private readonly ConcurrentDictionary<string, (int Fails, DateTimeOffset? LockedUntil)> _lockouts = new(StringComparer.OrdinalIgnoreCase);

    public async Task<bool> HasUsersAsync(CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
        return await db.Users.AsNoTracking().AnyAsync(ct);
    }

    public async Task EnsureSeededAdminAsync(CancellationToken ct = default)
    {
        var email = options.AdminEmail?.Trim();
        var pass = options.AdminPassword;
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(pass) || pass.Length < 6) return;
        var norm = email.ToLowerInvariant();

        await _regGate.WaitAsync(ct);
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
            if (await db.Users.AnyAsync(u => u.Email == norm, ct)) return;
            db.Users.Add(new UserRow
            {
                Id = Wire.NewId("u"),
                Email = norm,
                Name = "Admin",
                Role = "admin",
                PasswordHash = PasscodeService.HashPasscode(pass),
                Disabled = false,
                CreatedAt = Clock.Now(time),
            });
            await db.SaveChangesAsync(ct);
            log.LogInformation("Seeded initial admin user {Email}", norm);
        }
        finally
        {
            _regGate.Release();
        }
    }

    public async Task<AuthResult> RegisterAsync(string? name, string? email, string? password, bool remember, HttpContext? ctx, CancellationToken ct = default)
    {
        var cleanEmail = (email ?? "").Trim().ToLowerInvariant();
        if (cleanEmail.Length == 0 || cleanEmail.Length > 200 || !EmailPattern().IsMatch(cleanEmail))
            return new(false, StatusCodes.Status400BadRequest, "invalid_body", "Enter a valid email address.");
        if (string.IsNullOrEmpty(password) || password.Length < 6 || password.Length > 128)
            return new(false, StatusCodes.Status400BadRequest, "invalid_body", "Password must be 6 to 128 characters.");

        var displayName = string.IsNullOrWhiteSpace(name) ? cleanEmail.Split('@')[0] : name.Trim();
        if (displayName.Length > 80) displayName = displayName[..80];

        await _regGate.WaitAsync(ct);
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
            if (await db.Users.AnyAsync(u => u.Email == cleanEmail, ct))
                return new(false, StatusCodes.Status409Conflict, "conflict", "An account with this email already exists.");

            var firstUser = !await db.Users.AnyAsync(ct);
            var role = firstUser ? "admin" : "developer";
            var user = new UserRow
            {
                Id = Wire.NewId("u"),
                Email = cleanEmail,
                Name = displayName,
                Role = role,
                PasswordHash = PasscodeService.HashPasscode(password),
                Disabled = false,
                CreatedAt = Clock.Now(time),
            };
            db.Users.Add(user);
            await db.SaveChangesAsync(ct);

            var rawToken = await MintSessionAsync(db, user, remember, ctx, ct);
            return new(true, StatusCodes.Status201Created, "ok", "Account created.",
                new(user.Id, user.Email, user.Name, user.Role), rawToken);
        }
        finally
        {
            _regGate.Release();
        }
    }

    public async Task<AuthResult> LoginAsync(string? email, string? password, bool remember, HttpContext? ctx, CancellationToken ct = default)
    {
        var norm = (email ?? "").Trim().ToLowerInvariant();
        if (norm.Length == 0 || string.IsNullOrEmpty(password))
            return new(false, StatusCodes.Status400BadRequest, "invalid_body", "Email and password are required.");

        var now = time.GetUtcNow();
        if (_lockouts.TryGetValue(norm, out var lockState) && lockState.LockedUntil is { } u && now < u)
        {
            var secs = Math.Max(1, (int)Math.Ceiling((u - now).TotalSeconds));
            return new(false, StatusCodes.Status429TooManyRequests, "conflict",
                $"Too many failed attempts. Try again in {secs} s.", RetryAfterSeconds: secs);
        }

        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
        var user = await db.Users.FirstOrDefaultAsync(x => x.Email == norm, ct);
        if (user is null || !PasscodeService.VerifyHash(password, user.PasswordHash))
        {
            int? retryAfter = null;
            _lockouts.AddOrUpdate(norm, _ => (1, null), (_, prev) =>
            {
                var fails = prev.Fails + 1;
                if (fails < LockoutThreshold) return (fails, null);
                var secs = Math.Min(MaxLockout.TotalSeconds, 5.0 * Math.Pow(2, fails - LockoutThreshold));
                retryAfter = (int)Math.Ceiling(secs);
                return (fails, now.AddSeconds(secs));
            });
            if (retryAfter is not null)
                return new(false, StatusCodes.Status429TooManyRequests, "conflict",
                    $"Too many failed attempts. Try again in {retryAfter} s.", RetryAfterSeconds: retryAfter);
            return new(false, StatusCodes.Status401Unauthorized, "unauthorized", "Incorrect email or password.");
        }

        if (user.Disabled)
            return new(false, StatusCodes.Status403Forbidden, "forbidden", "This account has been disabled.");

        _lockouts.TryRemove(norm, out _);
        var rawToken = await MintSessionAsync(db, user, remember, ctx, ct);
        return new(true, StatusCodes.Status200OK, "ok", "Signed in.",
            new(user.Id, user.Email, user.Name, user.Role), rawToken);
    }

    public async Task<UserPrincipal?> AuthenticateAsync(HttpContext ctx, CancellationToken ct = default)
    {
        var token = ExtractToken(ctx);
        if (string.IsNullOrEmpty(token)) return null;
        var hash = HashToken(token);

        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
        var session = await db.UserSessions.FirstOrDefaultAsync(s => s.TokenHash == hash, ct);
        if (session is null) return null;

        if (!DateTimeOffset.TryParse(session.ExpiresAt, out var exp) || time.GetUtcNow() >= exp)
        {
            db.UserSessions.Remove(session);
            await db.SaveChangesAsync(ct);
            return null;
        }

        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == session.UserId, ct);
        if (user is null || user.Disabled)
        {
            db.UserSessions.Remove(session);
            await db.SaveChangesAsync(ct);
            return null;
        }
        return new(user.Id, user.Email, user.Name, user.Role);
    }

    public async Task LogoutAsync(HttpContext ctx, CancellationToken ct = default)
    {
        var token = ExtractToken(ctx);
        if (!string.IsNullOrEmpty(token))
        {
            var hash = HashToken(token);
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
            var row = await db.UserSessions.FirstOrDefaultAsync(s => s.TokenHash == hash, ct);
            if (row is not null)
            {
                db.UserSessions.Remove(row);
                await db.SaveChangesAsync(ct);
            }
        }
        ctx.Response.Cookies.Delete(PasscodeService.CookieName, new CookieOptions { Path = "/" });
    }

    public async Task<List<UserSummary>> ListUsersAsync(CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
        return (await db.Users.AsNoTracking().OrderBy(u => u.CreatedAt).ToListAsync(ct))
            .Select(u => new UserSummary(u.Id, u.Email, u.Name, u.Role, u.Disabled, u.CreatedAt))
            .ToList();
    }

    public async Task<(bool Ok, int StatusCode, string Code, string Message, UserSummary? User)> UpdateUserAsync(
        string? actorUserId, string targetUserId, string? role, bool? disabled, CancellationToken ct = default)
    {
        if (role is not null && !Roles.Contains(role))
            return (false, StatusCodes.Status400BadRequest, "invalid_body", "Role must be admin, developer, or viewer.", null);

        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
        var target = await db.Users.FirstOrDefaultAsync(u => u.Id == targetUserId, ct);
        if (target is null)
            return (false, StatusCodes.Status404NotFound, "not_found", $"user {targetUserId} was not found", null);

        var nextRole = role ?? target.Role;
        var nextDisabled = disabled ?? target.Disabled;
        if (target.Role == "admin" && !target.Disabled && (nextRole != "admin" || nextDisabled))
        {
            var otherActiveAdmins = await db.Users.AsNoTracking()
                .CountAsync(u => u.Id != targetUserId && u.Role == "admin" && !u.Disabled, ct);
            if (otherActiveAdmins == 0)
                return (false, StatusCodes.Status409Conflict, "conflict", "At least one active admin account must remain.", null);
        }

        if (actorUserId == targetUserId && nextDisabled)
            return (false, StatusCodes.Status409Conflict, "conflict", "You cannot disable your own active admin account.", null);

        var roleOrStatusChanged = target.Role != nextRole || target.Disabled != nextDisabled;
        target.Role = nextRole;
        target.Disabled = nextDisabled;
        if (roleOrStatusChanged)
        {
            var stale = await db.UserSessions.Where(s => s.UserId == targetUserId).ToListAsync(ct);
            if (stale.Count > 0) db.UserSessions.RemoveRange(stale);
        }
        await db.SaveChangesAsync(ct);
        return (true, StatusCodes.Status200OK, "ok", "User updated.",
            new(target.Id, target.Email, target.Name, target.Role, target.Disabled, target.CreatedAt));
    }

    private async Task<string> MintSessionAsync(KrevuDb db, UserRow user, bool remember, HttpContext? ctx, CancellationToken ct)
    {
        var raw = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var expires = time.GetUtcNow().Add(remember ? LongSession : ShortSession);
        db.UserSessions.Add(new UserSessionRow
        {
            TokenHash = HashToken(raw),
            UserId = user.Id,
            Role = user.Role,
            ExpiresAt = expires.ToString("O"),
            CreatedAt = Clock.Now(time),
        });
        await db.SaveChangesAsync(ct);

        ctx?.Response.Cookies.Append(PasscodeService.CookieName, raw, new CookieOptions
        {
            Path = "/",
            HttpOnly = true,
            SameSite = SameSiteMode.Strict,
            IsEssential = true,
            Expires = expires,
        });
        return raw;
    }

    private static string? ExtractToken(HttpContext ctx)
    {
        var auth = ctx.Request.Headers.Authorization.ToString();
        if (auth.StartsWith("Bearer ", StringComparison.Ordinal))
            return auth["Bearer ".Length..].Trim();
        if (ctx.Request.Cookies.TryGetValue(PasscodeService.CookieName, out var ck) && !string.IsNullOrEmpty(ck))
            return ck;
        return null;
    }

    private static string HashToken(string raw) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
}
