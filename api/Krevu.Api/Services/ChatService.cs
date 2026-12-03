using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Krevu.Api.Data;
using Krevu.Api.Http;
using Krevu.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Krevu.Api.Services;

public sealed partial class ChatService(KrevuDb db, TimeProvider time)
{
    public async Task<ChatRow?> FindAsync(string id, CancellationToken ct = default) => await db.Chats.FindAsync([id], ct);

    /// <summary>The stored messages (written by this class through the contract serializer).</summary>
    public static List<ChatMessage> Messages(ChatRow r) =>
        System.Text.Json.JsonSerializer.Deserialize<List<ChatMessage>>(r.MessagesJson, KrevuJson.Options) ?? [];

    public async Task<Chat> ToContractAsync(ChatRow r, CancellationToken ct = default) => new()
    {
        Id = r.Id, Title = r.Title, ProjectId = r.ProjectId, CreatedAt = r.CreatedAt, UpdatedAt = r.UpdatedAt,
        Pinned = r.Pinned, Archived = r.Archived, Messages = Messages(r), RunIds = await RunIdsAsync(r.Id, ct),
    };

    private async Task<List<string>> RunIdsAsync(string chatId, CancellationToken ct) =>
        await db.Runs.AsNoTracking().Where(x => x.ChatId == chatId).OrderBy(x => x.StartedAt).Select(x => x.Id).ToListAsync(ct);

    /// <summary>The list row, with the status word the mock gives (web/src/api/mock/mockChats.ts chatStatus).</summary>
    public async Task<List<ChatSummary>> ListAsync(CancellationToken ct = default)
    {
        var chats = await db.Chats.AsNoTracking().Where(c => c.RemovedAt == null).ToListAsync(ct);
        var projects = await db.Projects.AsNoTracking().ToDictionaryAsync(p => p.Id, ct);
        var runs = await db.Runs.AsNoTracking().ToListAsync(ct);
        var list = new List<ChatSummary>();
        foreach (var c in chats)
        {
            var mine = runs.Where(r => r.ChatId == c.Id).OrderBy(r => r.StartedAt).ToList();
            var last = Messages(c).LastOrDefault();
            projects.TryGetValue(c.ProjectId, out var project);
            list.Add(new ChatSummary
            {
                Id = c.Id, Title = c.Title, ProjectId = c.ProjectId, CreatedAt = c.CreatedAt, UpdatedAt = c.UpdatedAt,
                Pinned = c.Pinned, Archived = c.Archived, RunIds = mine.Select(r => r.Id).ToList(),
                Status = Status(mine.LastOrDefault()),
                LastMessage = last?.Text ?? "No messages yet.",
                ProjectName = project?.Name ?? "Unknown project",
                FolderMissing = project is null || !Directory.Exists(project.Folder),
            });
        }
        return [.. list.OrderByDescending(c => c.Pinned).ThenByDescending(c => c.UpdatedAt, StringComparer.Ordinal)];
    }

    public static ChatStatus Status(RunRow? run) => run?.Phase switch
    {
        null => ChatStatus.Idle,
        "done" => ChatStatus.Done,
        "failed" or "handback" or "interrupted" => ChatStatus.Failed,
        "plan-gate" or "write-gate" or "review-gate" => ChatStatus.NeedsYou,
        _ => run.Paused ? ChatStatus.NeedsYou : ChatStatus.Running,
    };

    public async Task<Chat> CreateAsync(string projectId, string prompt, CancellationToken ct = default)
    {
        var now = Clock.Now(time);
        var row = new ChatRow
        {
            Id = Wire.NewId("chat"), ProjectId = projectId, Title = TitleFromPrompt(prompt), CreatedAt = now, UpdatedAt = now,
            MessagesJson = KrevuJson.Write<IReadOnlyList<ChatMessage>>([new ChatMessage { Id = Wire.NewId("msg"), Role = ChatRole.User, Text = prompt.Trim(), At = now }]),
        };
        db.Chats.Add(row);
        await db.SaveChangesAsync(ct);
        return await ToContractAsync(row, ct);
    }

    public async Task AppendAsync(ChatRow row, ChatRole role, string text, CancellationToken ct = default)
    {
        var now = Clock.Now(time);
        row.MessagesJson = KrevuJson.Write<IReadOnlyList<ChatMessage>>([.. Messages(row), new ChatMessage { Id = Wire.NewId("msg"), Role = role, Text = text, At = now }]);
        if (string.CompareOrdinal(now, row.UpdatedAt) > 0) row.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>PATCH /api/chats/{id}. Renaming, pinning and archiving do not move the chat in the list (updatedAt stays).</summary>
    public async Task PatchAsync(ChatRow row, ChatPatch p, CancellationToken ct = default)
    {
        if (p.Title is { } title) row.Title = title.Trim();
        if (p.Pinned is { } pinned) row.Pinned = pinned;
        if (p.Archived is { } archived) row.Archived = archived;
        if (p.Removed is { } removed) row.RemovedAt = removed ? row.RemovedAt ?? Clock.Now(time) : null;
        await db.SaveChangesAsync(ct);
    }

    public async Task TouchAsync(ChatRow row, CancellationToken ct = default)
    {
        var now = Clock.Now(time);
        if (string.CompareOrdinal(now, row.UpdatedAt) > 0) row.UpdatedAt = now;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>web/src/api/mock/script.ts titleFromPrompt.</summary>
    public static string TitleFromPrompt(string prompt)
    {
        var t = TrailingPunct().Replace(Spaces().Replace(prompt.Trim(), " "), "");
        var shortT = t.Length > 48 ? LastWord().Replace(t[..45], "") + "…" : t;
        return shortT.Length > 0 ? char.ToUpperInvariant(shortT[0]) + shortT[1..] : "New chat";
    }

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"[.?!]+$")] private static partial Regex TrailingPunct();
    [GeneratedRegex(@"\s+\S*$")] private static partial Regex LastWord();

    /// <summary>
    /// The crew's messages in the chat, written when the events that cause them are stored.
    /// The mock engine writes the same words (its say() calls); the worker only sends events.
    /// </summary>
    public async Task SayForEventAsync(string runId, JsonObject e, CancellationToken ct = default)
    {
        var run = await db.Runs.FindAsync([runId], ct);
        if (run is null || await db.Chats.FindAsync([run.ChatId], ct) is not { } chat) return;
        var p = e["payload"] as JsonObject ?? [];
        string? S(string n) => p[n] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        int Count(string type) => db.Events.Count(x => x.RunId == runId && x.Type == type);
        var text = (string)e["type"]! switch
        {
            "plan.proposed" => (p["version"]?.GetValue<int>() ?? 1) > 1 ? "Revised plan ready for your review." : "Plan ready for your review.",
            "gate.resolved" when S("kind") == "plan" && S("decision") == "approved" => "Plan approved. The crew is building.",
            "gate.resolved" when S("kind") == "plan" && S("decision") == "rejected"
                && db.Gates.Count(g => g.RunId == runId && g.Kind == "plan" && g.Decision == "rejected") == 1
                => $"Plan rejected: \"{S("reason")}\". The Architect is revising it.",
            "tests.failed" when Count("heal.attempt") == 0 => $"{p["failed"]?["name"]} failed. Healing.",
            "heal.exhausted" => $"Couldn't fix this in {p["attempts"]} attempts.",
            "heal.stopped" => "Healing stopped. Edit by hand, retry with a hint, or roll back.",
            "rounds.exhausted" => S("detail"),
            "tests.passed" => Count("heal.attempt") is var a && a > 0 ? $"Tests pass after {a} heal attempt{(a > 1 ? "s" : "")}." : "Tests pass.",
            "review.opened" => "Changes ready for your review.",
            "run.finished" when p["stats"] is JsonObject st =>
                $"Done. {st["filesChanged"]} files changed, {st["testsPassing"]} tests passing, ${st["cost"]!.GetValue<double>().ToString("0.00", CultureInfo.InvariantCulture)}.",
            "run.failed" => S("message"),
            "run.stopped" => S("detail") ?? "You stopped the run.",
            "steer.received" => "Noted. The crew will use this from the next step.",
            _ => null,
        };
        if (text is not null) await AppendAsync(chat, ChatRole.Crew, text, ct);
    }
}
