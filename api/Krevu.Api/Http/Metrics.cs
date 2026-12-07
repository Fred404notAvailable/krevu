using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Krevu.Api.Data;
using Krevu.Api.Worker;
using Microsoft.EntityFrameworkCore;

namespace Krevu.Api.Http;

/// <summary>
/// Tracks HTTP request counts and durations for Prometheus scraping on <c>/metrics</c>.
/// </summary>
public sealed class HttpMetricsMiddleware(RequestDelegate next, HttpMetricsCollector collector)
{
    public async Task InvokeAsync(HttpContext ctx)
    {
        if (ctx.Request.Path == "/metrics")
        {
            await next(ctx);
            return;
        }

        var sw = Stopwatch.StartNew();
        try
        {
            await next(ctx);
        }
        finally
        {
            sw.Stop();
            collector.Record(ctx.Request.Method, ctx.Response.StatusCode, sw.Elapsed.TotalSeconds);
        }
    }
}

public sealed class HttpMetricsCollector
{
    private readonly ConcurrentDictionary<(string Method, int Status), long> _counts = new();
    private long _totalCount;
    private double _totalDurationSeconds;
    private readonly object _durationGate = new();

    public void Record(string method, int status, double seconds)
    {
        _counts.AddOrUpdate((method, status), 1, (_, c) => c + 1);
        Interlocked.Increment(ref _totalCount);
        lock (_durationGate) _totalDurationSeconds += seconds;
    }

    public async Task<string> RenderAsync(KrevuDb db, WorkerLink worker, string version, CancellationToken ct)
    {
        var sb = new StringBuilder(2048);

        sb.AppendLine("# HELP krevu_up Whether the Krevu API process is up (1 = up).");
        sb.AppendLine("# TYPE krevu_up gauge");
        sb.AppendLine("krevu_up 1");

        sb.AppendLine("# HELP krevu_info Krevu API build information.");
        sb.AppendLine("# TYPE krevu_info gauge");
        sb.Append("krevu_info{version=\"").Append(Escape(version)).AppendLine("\"} 1");

        sb.AppendLine("# HELP krevu_worker_state Current worker supervisor state (1 for active state).");
        sb.AppendLine("# TYPE krevu_worker_state gauge");
        foreach (var state in Enum.GetValues<WorkerState>())
        {
            var val = worker.State == state ? 1 : 0;
            sb.Append("krevu_worker_state{state=\"").Append(state.ToString().ToLowerInvariant()).Append("\"} ").AppendLine(val.ToString(CultureInfo.InvariantCulture));
        }

        sb.AppendLine("# HELP krevu_worker_launches_total Total number of Python worker launches since API start.");
        sb.AppendLine("# TYPE krevu_worker_launches_total counter");
        sb.Append("krevu_worker_launches_total ").AppendLine(worker.Launches.ToString(CultureInfo.InvariantCulture));

        var runsByPhase = await db.Runs.AsNoTracking()
            .GroupBy(r => r.Phase)
            .Select(g => new { Phase = g.Key, Count = g.Count(), Cost = g.Sum(r => r.Cost) })
            .ToListAsync(ct);

        sb.AppendLine("# HELP krevu_runs_by_phase Number of runs in each phase.");
        sb.AppendLine("# TYPE krevu_runs_by_phase gauge");
        foreach (var row in runsByPhase)
            sb.Append("krevu_runs_by_phase{phase=\"").Append(Escape(row.Phase)).Append("\"} ").AppendLine(row.Count.ToString(CultureInfo.InvariantCulture));

        sb.AppendLine("# HELP krevu_runs_total Total number of runs stored in Krevu.");
        sb.AppendLine("# TYPE krevu_runs_total gauge");
        sb.Append("krevu_runs_total ").AppendLine(runsByPhase.Sum(x => x.Count).ToString(CultureInfo.InvariantCulture));

        sb.AppendLine("# HELP krevu_run_cost_dollars_total Cumulative USD cost across all runs.");
        sb.AppendLine("# TYPE krevu_run_cost_dollars_total gauge");
        sb.Append("krevu_run_cost_dollars_total ").AppendLine(runsByPhase.Sum(x => x.Cost).ToString("F6", CultureInfo.InvariantCulture));

        var audits = await db.ToolAudit.AsNoTracking()
            .GroupBy(a => a.Decision)
            .Select(g => new { Decision = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        sb.AppendLine("# HELP krevu_tool_audit_total Total tool gate decisions recorded.");
        sb.AppendLine("# TYPE krevu_tool_audit_total counter");
        foreach (var row in audits)
            sb.Append("krevu_tool_audit_total{decision=\"").Append(Escape(row.Decision)).Append("\"} ").AppendLine(row.Count.ToString(CultureInfo.InvariantCulture));

        var projects = await db.Projects.AsNoTracking().CountAsync(ct);
        var chats = await db.Chats.AsNoTracking().CountAsync(ct);

        sb.AppendLine("# HELP krevu_projects_total Total number of projects.");
        sb.AppendLine("# TYPE krevu_projects_total gauge");
        sb.Append("krevu_projects_total ").AppendLine(projects.ToString(CultureInfo.InvariantCulture));

        sb.AppendLine("# HELP krevu_chats_total Total number of chats.");
        sb.AppendLine("# TYPE krevu_chats_total gauge");
        sb.Append("krevu_chats_total ").AppendLine(chats.ToString(CultureInfo.InvariantCulture));

        sb.AppendLine("# HELP krevu_http_requests_total Total HTTP requests handled by Krevu.Api.");
        sb.AppendLine("# TYPE krevu_http_requests_total counter");
        foreach (var ((method, status), count) in _counts.OrderBy(k => k.Key.Method).ThenBy(k => k.Key.Status))
        {
            sb.Append("krevu_http_requests_total{method=\"").Append(Escape(method))
              .Append("\",status=\"").Append(status.ToString(CultureInfo.InvariantCulture)).Append("\"} ")
              .AppendLine(count.ToString(CultureInfo.InvariantCulture));
        }

        double totalDur;
        lock (_durationGate) totalDur = _totalDurationSeconds;
        sb.AppendLine("# HELP krevu_http_request_duration_seconds_sum Total HTTP request duration in seconds.");
        sb.AppendLine("# TYPE krevu_http_request_duration_seconds_sum counter");
        sb.Append("krevu_http_request_duration_seconds_sum ").AppendLine(totalDur.ToString("F6", CultureInfo.InvariantCulture));

        sb.AppendLine("# HELP krevu_http_request_duration_seconds_count Total HTTP requests timed.");
        sb.AppendLine("# TYPE krevu_http_request_duration_seconds_count counter");
        sb.Append("krevu_http_request_duration_seconds_count ").AppendLine(Interlocked.Read(ref _totalCount).ToString(CultureInfo.InvariantCulture));

        using var proc = Process.GetCurrentProcess();
        sb.AppendLine("# HELP krevu_process_working_set_bytes Process working set memory in bytes.");
        sb.AppendLine("# TYPE krevu_process_working_set_bytes gauge");
        sb.Append("krevu_process_working_set_bytes ").AppendLine(proc.WorkingSet64.ToString(CultureInfo.InvariantCulture));

        sb.AppendLine("# HELP krevu_process_cpu_seconds_total Total user and system CPU time spent in seconds.");
        sb.AppendLine("# TYPE krevu_process_cpu_seconds_total counter");
        sb.Append("krevu_process_cpu_seconds_total ").AppendLine(proc.TotalProcessorTime.TotalSeconds.ToString("F3", CultureInfo.InvariantCulture));

        sb.AppendLine("# HELP krevu_gc_heap_bytes Managed GC heap size in bytes.");
        sb.AppendLine("# TYPE krevu_gc_heap_bytes gauge");
        sb.Append("krevu_gc_heap_bytes ").AppendLine(GC.GetTotalMemory(false).ToString(CultureInfo.InvariantCulture));

        sb.AppendLine("# HELP krevu_threadpool_threads Current ThreadPool thread count.");
        sb.AppendLine("# TYPE krevu_threadpool_threads gauge");
        sb.Append("krevu_threadpool_threads ").AppendLine(ThreadPool.ThreadCount.ToString(CultureInfo.InvariantCulture));

        return sb.ToString();
    }

    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n");
}
