using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Krevu.Api.Data;
using Krevu.Api.Worker;
using Krevu.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Krevu.Api.Services;

/// <summary>
/// Bounded FIFO queue holding excess starts when active runs reach <see cref="KrevuOptions.MaxConcurrentRuns"/>.
/// Keeps RunRow.Phase contract-valid ("planning") and dispatches the next queued run when any active run frees a slot.
/// </summary>
public sealed class RunQueueService(ILogger<RunQueueService> log)
{
    private sealed record Item(string RunId, WorkerCommand Command);

    private readonly Lock _gate = new();
    private readonly List<Item> _pending = [];
    private int _draining;

    public int QueuedCount
    {
        get { lock (_gate) return _pending.Count; }
    }

    public IReadOnlyList<string> QueuedRunIds
    {
        get { lock (_gate) return [.. _pending.Select(x => x.RunId)]; }
    }

    public void Enqueue(string runId, WorkerCommand command)
    {
        lock (_gate)
        {
            if (_pending.Any(x => x.RunId == runId)) return;
            _pending.Add(new Item(runId, command));
        }
        log.LogInformation("Queued run {RunId} waiting for free execution slot", runId);
    }

    public bool Remove(string runId)
    {
        lock (_gate)
        {
            var idx = _pending.FindIndex(x => x.RunId == runId);
            if (idx < 0) return false;
            _pending.RemoveAt(idx);
            return true;
        }
    }

    public async Task DrainAsync(IServiceProvider services, CancellationToken ct = default)
    {
        if (Interlocked.CompareExchange(ref _draining, 1, 0) != 0) return;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                Item? next;
                lock (_gate) next = _pending.Count > 0 ? _pending[0] : null;
                if (next is null) break;

                using var scope = services.CreateScope();
                var opts = scope.ServiceProvider.GetRequiredService<KrevuOptions>();
                var db = scope.ServiceProvider.GetRequiredService<KrevuDb>();
                var worker = scope.ServiceProvider.GetRequiredService<IWorkerCommands>();
                var hub = scope.ServiceProvider.GetRequiredService<EventHub>();

                if (opts.MaxConcurrentRuns > 0)
                {
                    var queuedIds = QueuedRunIds;
                    var active = await CountActiveAsync(db, opts.MaxConcurrentRuns, queuedIds, ct);
                    if (active >= opts.MaxConcurrentRuns) break;
                }

                lock (_gate)
                {
                    if (_pending.Count == 0 || _pending[0].RunId != next.RunId) continue;
                    _pending.RemoveAt(0);
                }

                // Skip if the queued run was already stopped/failed before reaching the head of the queue.
                var row = await db.Runs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == next.RunId, ct);
                if (row is null || RunState.Finished.Contains(row.Phase)) continue;

                var sent = await worker.SendAsync(next.Command, ct);
                if (!sent)
                {
                    await hub.AppendAsync(hub.Make("run.failed", next.RunId, new JsonObject
                    {
                        ["reason"] = "interrupted",
                        ["message"] = "Could not reach the worker when dequeuing this run. Start the run again.",
                    }), ct);
                }
                else
                {
                    await hub.AppendAsync(hub.Make("agent.progress", next.RunId, new JsonObject
                    {
                        ["agent"] = "prompt_optimizer",
                        ["message"] = "Run slot opened; starting now.",
                    }), ct);
                }
            }
        }
        finally
        {
            Volatile.Write(ref _draining, 0);
        }
    }

    public static async Task<int> CountActiveAsync(KrevuDb db, int maxCap, IReadOnlyCollection<string> queuedIds, CancellationToken ct = default)
    {
        if (maxCap <= 0) return 0;
        var candidates = await db.Runs.AsNoTracking()
            .Where(r => !r.Paused && !RunState.Finished.Contains(r.Phase) && !RunState.Waiting.Contains(r.Phase))
            .Select(r => r.Id)
            .ToListAsync(ct);
        var queuedSet = queuedIds.ToHashSet(StringComparer.Ordinal);
        return candidates.Count(id => !queuedSet.Contains(id));
    }
}
