using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Krevu.Api.Data;
using Krevu.Api.Http;
using Krevu.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Krevu.Api.Services;

/// <summary>
/// Stores run events and hands them to live subscribers. Each run has one lock:
/// giving the next seq, storing, updating the run and pushing happen under it, and a
/// new subscriber reads its replay and joins the live list under it too, so no
/// subscriber misses an event or sees one twice.
/// </summary>
public sealed class EventHub(IServiceScopeFactory scopes, TimeProvider time, ILogger<EventHub> log)
{
    private sealed class RunChannel
    {
        public readonly SemaphoreSlim Lock = new(1, 1);
        public readonly List<Channel<SequencedEvent>> Subscribers = [];
    }

    private readonly ConcurrentDictionary<string, RunChannel> _runs = new();
    private RunChannel For(string runId) => _runs.GetOrAdd(runId, _ => new RunChannel());

    /// <summary>Raised after an event is stored (outside the lock), for chat messages and other side effects.</summary>
    public event Func<string, JsonObject, Task>? Stored;

    /// <summary>Store one event: the next seq for its run, the run's phase and cost, then every subscriber. Null if the run does not exist.</summary>
    public async Task<int?> AppendAsync(RunEvent ev, CancellationToken ct = default)
    {
        // No event carries a secret's value: code in file.changed, diffs, log lines (SecretMask).
        var masked = SecretMask.Json(JsonNode.Parse(KrevuJson.Write<RunEvent>(ev)))!.ToJsonString();
        ev = KrevuJson.Read<RunEvent>(masked);
        var json = KrevuJson.Write<RunEvent>(ev);
        var node = JsonNode.Parse(json)!.AsObject();
        var runId = (string)node["runId"]!;
        var ch = For(runId);
        int seq;
        await ch.Lock.WaitAsync(ct);
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
            var run = await db.Runs.FindAsync([runId], ct);
            if (run is null) return null;
            seq = run.LastSeq + 1;
            run.LastSeq = seq;
            db.Events.Add(new EventRow { RunId = runId, Seq = seq, Type = (string)node["type"]!, At = (string)node["at"]!, Json = json });
            await RunState.ApplyAsync(db, run, node, ct);
            await db.SaveChangesAsync(ct);

            var sequenced = new SequencedEvent { Seq = seq, Event = ev };
            foreach (var sub in ch.Subscribers) sub.Writer.TryWrite(sequenced);
        }
        finally
        {
            ch.Lock.Release();
        }
        if (Stored is { } handlers)
            try { await handlers(runId, node); } catch (Exception e) { log.LogWarning("After storing an event: {Error}", e.Message); }
        return seq;
    }

    /// <summary>The stored events after <paramref name="afterSeq"/>, oldest first.</summary>
    public static async Task<List<SequencedEvent>> ReadAsync(KrevuDb db, string runId, int afterSeq, CancellationToken ct = default) =>
        (await db.Events.AsNoTracking().Where(e => e.RunId == runId && e.Seq > afterSeq).OrderBy(e => e.Seq).ToListAsync(ct))
            .Select(e => new SequencedEvent { Seq = e.Seq, Event = KrevuJson.Read<RunEvent>(e.Json) }).ToList();

    /// <summary>Replay after <paramref name="afterSeq"/> and every later event, with nothing lost or repeated in between.</summary>
    public async Task<Subscription> SubscribeAsync(string runId, int afterSeq, CancellationToken ct = default)
    {
        var ch = For(runId);
        var channel = Channel.CreateUnbounded<SequencedEvent>(new UnboundedChannelOptions { SingleReader = true });
        await ch.Lock.WaitAsync(ct);
        try
        {
            using var scope = scopes.CreateScope();
            var replay = await ReadAsync(scope.ServiceProvider.GetRequiredService<KrevuDb>(), runId, afterSeq, ct);
            ch.Subscribers.Add(channel);
            return new Subscription(replay, channel.Reader, () =>
            {
                ch.Lock.Wait();
                try { ch.Subscribers.Remove(channel); } finally { ch.Lock.Release(); }
                channel.Writer.TryComplete();
            });
        }
        finally
        {
            ch.Lock.Release();
        }
    }

    public sealed record Subscription(IReadOnlyList<SequencedEvent> Replay, ChannelReader<SequencedEvent> Live, Action Dispose) : IDisposable
    {
        void IDisposable.Dispose() => Dispose();
    }

    /// <summary>An event the API itself writes (run.started, run.failed on restart), checked against the contract like any other.</summary>
    public RunEvent Make(string type, string runId, JsonObject payload) =>
        KrevuJson.Read<RunEvent>(new JsonObject
        {
            ["contractVersion"] = Contract.Version,
            ["type"] = type,
            ["runId"] = runId,
            ["at"] = Clock.Now(time),
            ["payload"] = payload,
        }.ToJsonString());
}

/// <summary>How each event moves the run's summary and its gates. Mirrors the mock engine.</summary>
public static class RunState
{
    public static readonly string[] Finished = ["done", "completed_with_errors", "failed", "interrupted"];
    /// <summary>A run in these phases waits for the person; a restart does not interrupt it.</summary>
    public static readonly string[] Waiting = ["plan-gate", "write-gate", "review-gate", "handback"];

    public static async Task ApplyAsync(KrevuDb db, RunRow run, JsonObject e, CancellationToken ct)
    {
        var p = e["payload"] as JsonObject ?? [];
        var at = (string)e["at"]!;
        string? S(string name) => p[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        switch ((string)e["type"]!)
        {
            case "agent.started":
                var agent = S("agent");
                if (agent is "prompt_optimizer" or "architect") run.Phase = "planning";
                else if (agent == "developer" && run.Phase is "planning" or "plan-gate" or "write-gate") run.Phase = "building";
                // Retry with a hint: the Developer's fix after a hand-back.
                else if (agent == "developer" && run.Phase == "handback") run.Phase = "healing";
                break;
            case "gate.opened":
                var kind = S("kind") ?? "plan";
                run.Phase = kind switch { "plan" => "plan-gate", "write" => "write-gate", _ => "review-gate" };
                var gateId = S("gateId")!;
                if (await db.Gates.FindAsync([gateId], ct) is null)
                    db.Gates.Add(new GateRow { Id = gateId, RunId = run.Id, Kind = kind, OpenedAt = at });
                break;
            case "gate.resolved":
                var g = await db.Gates.FindAsync([S("gateId")!], ct);
                if (g is not null && g.ResolvedAt is null)
                {
                    g.ResolvedAt = at;
                    g.Decision = S("decision");
                }
                if (S("decision") == "approved" && S("kind") is "plan" or "write") run.Phase = "building";
                else if (S("decision") == "rejected" && S("kind") == "plan") run.Phase = "planning";
                // Changes asked for at Gate 2: the Developer is at work again.
                else if (S("decision") == "changes_requested") run.Phase = "building";
                break;
            case "tests.started": run.Phase = "testing"; break;
            case "tests.failed": run.Phase = "healing"; break;
            case "heal.attempt": run.Phase = "healing"; break;
            case "heal.exhausted":
            case "heal.stopped":
            case "rounds.exhausted": run.Phase = "handback"; break;
            case "run.paused": run.Paused = true; break;
            case "run.resumed":
                run.Paused = false;
                // After recover_run or raise_cap the run is back where it was.
                if (run.Phase is "interrupted" or "failed" && run.ResumePhase is { } back)
                {
                    run.Phase = back;
                    run.FinishedAt = null;
                    run.ResumePhase = null;
                }
                break;
            case "cost.updated":
                if (p["cost"] is JsonValue c && c.TryGetValue<double>(out var cost)) run.Cost = cost;
                break;
            case "run.finished":
                run.Phase = S("outcome") == "completed_with_errors" ? "completed_with_errors" : "done";
                run.Paused = false;
                run.FinishedAt = at;
                break;
            case "run.stopped":   // the last event of a stopped run (no run.failed follows since Phase 3)
            case "run.failed":
                // A run stopped at its cap, or interrupted, can go on later: remember where it was.
                if (S("reason") is "cost_cap" or "interrupted" && !Finished.Contains(run.Phase)) run.ResumePhase = run.Phase;
                run.Phase = S("reason") == "interrupted" ? "interrupted" : "failed";
                run.Paused = false;
                run.FinishedAt = at;
                break;
        }
    }
}
