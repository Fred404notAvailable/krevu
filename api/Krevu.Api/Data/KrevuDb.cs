using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Krevu.Api.Data;

// Rows. Times are ISO strings in the wire form (2026-12-02T09:30:00.000Z), so they
// sort as text and go out unchanged. Records with many fields keep their contract
// JSON in a column; the columns next to it are what the API queries by.

public sealed class ProjectRow
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public required string Folder { get; set; }
    public required string Branch { get; set; }
    public required string CreatedAt { get; set; }
}

public sealed class ChatRow
{
    public required string Id { get; set; }
    public required string ProjectId { get; set; }
    public required string Title { get; set; }
    public required string CreatedAt { get; set; }
    public required string UpdatedAt { get; set; }
    public bool Pinned { get; set; }
    public bool Archived { get; set; }
    /// <summary>Set when the chat is removed; lists and GET skip it, PATCH removed:false restores it.</summary>
    public string? RemovedAt { get; set; }
    /// <summary>ChatMessage[] as JSON.</summary>
    public required string MessagesJson { get; set; }
}

public sealed class RunRow
{
    public required string Id { get; set; }
    public required string ChatId { get; set; }
    public required string ProjectId { get; set; }
    public required string Prompt { get; set; }
    /// <summary>RunPhase as on the wire ("plan-gate").</summary>
    public required string Phase { get; set; }
    public bool Paused { get; set; }
    public required string StartedAt { get; set; }
    public string? FinishedAt { get; set; }
    public double Cost { get; set; }
    public double CostCap { get; set; }
    /// <summary>An evaluation run (StartRunRequest.eval; docs/eval-plan.md).</summary>
    public bool Eval { get; set; }
    /// <summary>The seq of the last stored event; the next one gets LastSeq + 1.</summary>
    public int LastSeq { get; set; }
    /// <summary>
    /// The phase the run was in when it was interrupted or stopped at its cost cap. run.resumed
    /// (after recover_run or raise_cap) puts the run back in it.
    /// </summary>
    public string? ResumePhase { get; set; }
    /// <summary>Interrupted by a restart: recover_run is sent when the worker is ready.</summary>
    public bool RecoverPending { get; set; }
    /// <summary>
    /// The workspace files the last failed test.run pointed at (a JSON array), null after a pass.
    /// A heal attempt (task fix-n) may write these as well as the plan's files (docs/tool-policy.md).
    /// </summary>
    public string? FailingFilesJson { get; set; }
    /// <summary>@-mentioned file/folder references (path, kind, sha256 only; never content).</summary>
    public string? MentionsJson { get; set; }
}

/// <summary>Append-only: rows are never changed or removed (SaveChanges refuses, and so do SQLite triggers).</summary>
public sealed class EventRow
{
    public long Id { get; set; }
    public required string RunId { get; set; }
    public int Seq { get; set; }
    public required string Type { get; set; }
    public required string At { get; set; }
    /// <summary>The RunEvent as JSON, as the contract writes it.</summary>
    public required string Json { get; set; }
}

public sealed class GateRow
{
    public required string Id { get; set; }
    public required string RunId { get; set; }
    /// <summary>GateKind on the wire ("plan", "write", "review"), or "tool" for a tool approval.</summary>
    public required string Kind { get; set; }
    public required string OpenedAt { get; set; }
    public string? ResolvedAt { get; set; }
    public string? Decision { get; set; }
    public string? Comment { get; set; }
    /// <summary>For a tool gate: the request it holds.</summary>
    public string? RequestId { get; set; }
}

public sealed class SettingRow
{
    public required string Key { get; set; }
    public required string Json { get; set; }
}

public sealed class AttachmentRow
{
    public required string Id { get; set; }
    public string? RunId { get; set; }
    public string? ChatId { get; set; }
    public required string Name { get; set; }
    public required string MediaType { get; set; }
    public long SizeBytes { get; set; }
    public required string Json { get; set; }
}

public sealed class ToolAuditRow
{
    public long Id { get; set; }
    public required string At { get; set; }
    public required string RunId { get; set; }
    public required string RequestId { get; set; }
    public required string Agent { get; set; }
    public string? Subagent { get; set; }
    public required string Tool { get; set; }
    /// <summary>The arguments as JSON, redacted.</summary>
    public required string ArgumentsJson { get; set; }
    /// <summary>allowed, denied or needs_approval.</summary>
    public required string Decision { get; set; }
    public required string Reason { get; set; }
    /// <summary>What an allowed call returned, in one redacted line (Phase 7: mcp.call): sizes, counts and file IDs, never content.</summary>
    public string? ResultSummary { get; set; }
    /// <summary>Approval rule ID when a Settings approval rule allowed a needs_approval call.</summary>
    public string? RuleId { get; set; }
}

public sealed class UserRow
{
    public required string Id { get; set; }
    public required string Email { get; set; }
    public required string Name { get; set; }
    /// <summary>RBAC role: admin, developer, or viewer.</summary>
    public required string Role { get; set; }
    public required string PasswordHash { get; set; }
    public bool Disabled { get; set; }
    public required string CreatedAt { get; set; }
}

public sealed class UserSessionRow
{
    public required string TokenHash { get; set; }
    public required string UserId { get; set; }
    public required string Role { get; set; }
    public required string ExpiresAt { get; set; }
    public required string CreatedAt { get; set; }
}

public sealed class KrevuDb(DbContextOptions<KrevuDb> options) : DbContext(options)
{
    public DbSet<ProjectRow> Projects => Set<ProjectRow>();
    public DbSet<ChatRow> Chats => Set<ChatRow>();
    public DbSet<RunRow> Runs => Set<RunRow>();
    public DbSet<EventRow> Events => Set<EventRow>();
    public DbSet<GateRow> Gates => Set<GateRow>();
    public DbSet<SettingRow> Settings => Set<SettingRow>();
    public DbSet<AttachmentRow> Attachments => Set<AttachmentRow>();
    public DbSet<ToolAuditRow> ToolAudit => Set<ToolAuditRow>();
    public DbSet<UserRow> Users => Set<UserRow>();
    public DbSet<UserSessionRow> UserSessions => Set<UserSessionRow>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<ProjectRow>().ToTable("Projects").HasKey(x => x.Id);
        b.Entity<ProjectRow>().HasIndex(x => x.Folder);
        b.Entity<ChatRow>().ToTable("Chats").HasKey(x => x.Id);
        b.Entity<ChatRow>().HasIndex(x => x.ProjectId);
        b.Entity<RunRow>().ToTable("Runs").HasKey(x => x.Id);
        b.Entity<RunRow>().HasIndex(x => x.ChatId);
        b.Entity<RunRow>().HasIndex(x => x.Phase);
        b.Entity<RunRow>().Property(x => x.LastSeq).IsConcurrencyToken();
        b.Entity<EventRow>().ToTable("Events").HasKey(x => x.Id);
        b.Entity<EventRow>().HasIndex(x => new { x.RunId, x.Seq }).IsUnique();
        b.Entity<GateRow>().ToTable("Gates").HasKey(x => x.Id);
        b.Entity<GateRow>().HasIndex(x => x.RunId);
        b.Entity<SettingRow>().ToTable("Settings").HasKey(x => x.Key);
        b.Entity<AttachmentRow>().ToTable("Attachments").HasKey(x => x.Id);
        b.Entity<ToolAuditRow>().ToTable("ToolAudit").HasKey(x => x.Id);
        b.Entity<ToolAuditRow>().HasIndex(x => x.RunId);
        b.Entity<UserRow>().ToTable("Users").HasKey(x => x.Id);
        b.Entity<UserRow>().HasIndex(x => x.Email).IsUnique();
        b.Entity<UserSessionRow>().ToTable("UserSessions").HasKey(x => x.TokenHash);
        b.Entity<UserSessionRow>().HasIndex(x => x.UserId);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        RefuseEventChanges();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken ct = default)
    {
        RefuseEventChanges();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, ct);
    }

    private void RefuseEventChanges()
    {
        if (ChangeTracker.Entries<EventRow>().Any(e => e.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("Events are append-only.");
    }
}

/// <summary>For `dotnet ef migrations`: a database in the temp folder.</summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<KrevuDb>
{
    public KrevuDb CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<KrevuDb>().UseSqlite($"Data Source={Path.Combine(Path.GetTempPath(), "krevu-design.db")}").Options);
}
