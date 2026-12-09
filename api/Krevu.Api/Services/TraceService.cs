using System.Text.Json.Nodes;
using Krevu.Api.Data;
using Krevu.Api.Http;
using Krevu.Api.Logging;
using Krevu.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Krevu.Api.Services;

/// <summary>
/// A run's trace and its audit export (Phase 6 Step 2, docs/tracing.md), built only from what is already
/// stored: the events (with their origin: graph node, step and attempt), ToolAudit and the cost records
/// (cost.updated, one per model call; from Phase 6 on each also carries its call's input, cached and output tokens).
///
/// The trace keeps names, sizes, counts, durations and costs only. It never copies a payload's text: no
/// prompt, model answer, file contents, command output or secret can reach it, because nothing it reads
/// from an event is a free-text field (it takes types, timestamps, numbers, tool names, decisions, and the
/// agent and sub-agent enums). The audit export replaces every argument that could hold content by its size.
/// </summary>
public sealed class TraceService(KrevuDb db, TimeProvider time)
{
    /// <summary>The agent a graph node works for, when the node emitted no agent.started of its own.</summary>
    private static readonly Dictionary<string, AgentId> NodeAgent = new(StringComparer.Ordinal)
    {
        ["prompt_optimizer"] = AgentId.PromptOptimizer, ["architect"] = AgentId.Architect, ["open_gate1"] = AgentId.Architect,
        ["gate1"] = AgentId.Architect, ["develop"] = AgentId.Developer, ["heal"] = AgentId.Developer, ["secfix"] = AgentId.Developer,
        ["revfix"] = AgentId.Developer, ["changes"] = AgentId.Developer, ["handback"] = AgentId.Developer, ["qa"] = AgentId.Qa,
        ["security"] = AgentId.Security, ["review"] = AgentId.Review, ["open_review"] = AgentId.Review, ["review_gate"] = AgentId.Review,
        ["roundcap"] = AgentId.Review, ["export"] = AgentId.Devops, ["commit"] = AgentId.Devops,
        ["visual_check"] = AgentId.Qa, ["visfix"] = AgentId.Developer,
    };

    private sealed record Ev(int Seq, string Type, DateTimeOffset At, JsonObject Payload, string? Node, int Step, int Attempt);

    private sealed class Span
    {
        public required string Node;
        public required int Step;
        public int Attempt, Calls, Tokens, Heal, In, Cached, Out;
        /// <summary>Why the step did nothing, in Krevu's own words (the visual check's "skipped").</summary>
        public string? Skipped;
        public HashSet<int> Attempts = [];
        public double Cost;
        public DateTimeOffset Start = DateTimeOffset.MaxValue, End = DateTimeOffset.MinValue;
        /// <summary>Every attempt's first and last event: where a ToolAudit row in time belongs.</summary>
        public DateTimeOffset AnyStart = DateTimeOffset.MaxValue, AnyEnd = DateTimeOffset.MinValue;
        public List<AgentId> Agents = [];
        public Dictionary<(string Tool, string Decision), int> Tools = [];
        public Dictionary<(string Tool, string Decision), HashSet<string>> ToolRuleIds = [];
    }

    private sealed class AgentAcc
    {
        /// <summary>Phase 7: MCP tools called, by server and tool name.</summary>
        public readonly SortedDictionary<(string Server, string Tool), int> Mcp = new();
        public int Calls, Tokens, ToolCalls, In, Cached, Out;
        public double Cost, Ms;
        public DateTimeOffset? Start, End;
        public Dictionary<DeveloperSubagent, SubAcc> Subs = [];
    }

    private sealed class SubAcc
    {
        public int ToolCalls, Tasks;
        public DateTimeOffset? Start, End;
    }

    private async Task<List<Ev>> EventsAsync(string runId, CancellationToken ct)
    {
        var rows = await db.Events.AsNoTracking().Where(e => e.RunId == runId).OrderBy(e => e.Seq).ToListAsync(ct);
        List<Ev> list = [];
        foreach (var r in rows)
        {
            if (JsonNode.Parse(r.Json) is not JsonObject e) continue;
            var at = DateTimeOffset.TryParse((string?)e["at"], out var t) ? t : DateTimeOffset.TryParse(r.At, out var t2) ? t2 : DateTimeOffset.MinValue;
            var o = e["origin"] as JsonObject;
            list.Add(new Ev(r.Seq, r.Type, at, e["payload"] as JsonObject ?? [], (string?)o?["node"],
                o?["step"] is JsonValue s && s.TryGetValue<int>(out var step) ? step : -1,
                o?["attempt"] is JsonValue a && a.TryGetValue<int>(out var att) ? att : 1));
        }
        return list;
    }

    private static AgentId? Agent(JsonNode? n) =>
        n is JsonValue v && v.TryGetValue<string>(out var s) && TryEnum<AgentId>(s, out var a) ? a : null;

    private static DeveloperSubagent? Sub(JsonNode? n) =>
        n is JsonValue v && v.TryGetValue<string>(out var s) && TryEnum<DeveloperSubagent>(s, out var a) ? a : null;

    private static bool TryEnum<T>(string wire, out T value) where T : struct, Enum
    {
        try { value = Wire.ParseEnum<T>(wire); return true; }
        catch (System.Text.Json.JsonException) { value = default; return false; }
    }

    private static double Num(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) ? d : 0;

    public async Task<RunTrace?> TraceAsync(string runId, CancellationToken ct = default)
    {
        if (await db.Runs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == runId, ct) is not { } run) return null;
        var events = await EventsAsync(runId, ct);

        var spans = new Dictionary<(string, int), Span>();
        var order = new List<(string, int)>();
        var agents = new Dictionary<AgentId, AgentAcc>();
        var requests = new Dictionary<string, (string Tool, Span? Span)>(StringComparer.Ordinal);
        var currentAgent = new Dictionary<(string, int), AgentId>();
        AgentAcc Acc(AgentId a) => agents.TryGetValue(a, out var x) ? x : agents[a] = new AgentAcc();

        double lastCost = 0;
        int lastTokens = 0, calls = 0, toolCalls = 0, denied = 0, totalIn = 0, totalCached = 0, totalOut = 0;
        // The split is shown only when every cost record carries it (runs from Phase 6 on); otherwise it would be partial.
        var split = true;
        RunCounters? counters = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var e in events)
        {
            Span? span = null;
            if (e.Node is { } node && e.Step >= 0)
            {
                var key = (node, e.Step);
                if (!spans.TryGetValue(key, out span))
                {
                    spans[key] = span = new Span { Node = node, Step = e.Step };
                    order.Add(key);
                }
                span.Attempts.Add(e.Attempt);
                if (e.At < span.AnyStart) span.AnyStart = e.At;
                if (e.At > span.AnyEnd) span.AnyEnd = e.At;
                if (e.Attempt > span.Attempt)
                {
                    // A newer attempt of the step: its times replace the older attempt's (the calls and cost add up).
                    span.Attempt = e.Attempt;
                    span.Start = DateTimeOffset.MaxValue;
                    span.End = DateTimeOffset.MinValue;
                }
                if (e.Attempt == span.Attempt)
                {
                    if (e.At < span.Start) span.Start = e.At;
                    if (e.At > span.End) span.End = e.At;
                }
            }

            switch (e.Type)
            {
                case "agent.started":
                    if (Agent(e.Payload["agent"]) is { } begun)
                    {
                        if (span is not null)
                        {
                            currentAgent[(span.Node, span.Step)] = begun;
                            if (!span.Agents.Contains(begun)) span.Agents.Add(begun);
                        }
                        var acc = Acc(begun);
                        acc.Start ??= e.At;
                        if (Sub(e.Payload["subagent"]) is { } sub)
                        {
                            var s = acc.Subs.TryGetValue(sub, out var x) ? x : acc.Subs[sub] = new SubAcc();
                            s.Start ??= e.At;
                            s.Tasks++;
                        }
                    }
                    break;
                case "agent.finished":
                    if (Agent(e.Payload["agent"]) is { } finished)
                    {
                        var acc = Acc(finished);
                        acc.End = e.At;
                        if (Sub(e.Payload["subagent"]) is { } sub && acc.Subs.TryGetValue(sub, out var s)) s.End = e.At;
                    }
                    break;
                case "cost.updated":
                {
                    // One cost record per model call: the running totals, so each call is the difference.
                    var cost = Num(e.Payload["cost"]);
                    var tokens = (int)Num(e.Payload["tokens"]);
                    var dc = Math.Max(0, cost - lastCost);
                    var dt = Math.Max(0, tokens - lastTokens);
                    lastCost = Math.Max(lastCost, cost);
                    lastTokens = Math.Max(lastTokens, tokens);
                    calls++;
                    int ci = 0, cc = 0, co = 0;
                    if (e.Payload["call"] is JsonObject call)
                    {
                        ci = (int)Num(call["input"]);
                        cc = (int)Num(call["cached"]);
                        co = (int)Num(call["output"]);
                        totalIn += ci;
                        totalCached += cc;
                        totalOut += co;
                    }
                    else split = false;
                    if (span is not null)
                    {
                        span.Calls++;
                        span.Cost += dc;
                        span.Tokens += dt;
                        span.In += ci;
                        span.Cached += cc;
                        span.Out += co;
                        var who = currentAgent.TryGetValue((span.Node, span.Step), out var a) ? a : NodeAgent.GetValueOrDefault(span.Node, AgentId.Developer);
                        if (!span.Agents.Contains(who)) span.Agents.Add(who);
                        var acc = Acc(who);
                        acc.Calls++;
                        acc.Cost += dc;
                        acc.Tokens += dt;
                        acc.In += ci;
                        acc.Cached += cc;
                        acc.Out += co;
                    }
                    break;
                }
                case "tool.requested":
                {
                    toolCalls++;
                    var id = (string?)e.Payload["requestId"] ?? "";
                    var tool = (string?)e.Payload["tool"] ?? "?";
                    requests[id] = (tool, span);
                    seen.Add(id);
                    if (Agent(e.Payload["agent"]) is { } a)
                    {
                        var acc = Acc(a);
                        acc.ToolCalls++;
                        if (tool == ToolPolicy.McpCall && McpName(e.Payload["arguments"] as JsonObject) is { } m)
                            acc.Mcp[m] = acc.Mcp.GetValueOrDefault(m) + 1;
                        if (Sub(e.Payload["subagent"]) is { } sub)
                            (acc.Subs.TryGetValue(sub, out var s) ? s : acc.Subs[sub] = new SubAcc()).ToolCalls++;
                    }
                    break;
                }
                case "tool.decided":
                {
                    var id = (string?)e.Payload["requestId"] ?? "";
                    var decision = (string?)e.Payload["decision"] is "allowed" or "denied" or "needs_approval" ? (string)e.Payload["decision"]! : "unknown";
                    if (decision == "denied") denied++;
                    if (requests.Remove(id, out var req) && (req.Span ?? span) is { } sp)
                        sp.Tools[(req.Tool, decision)] = sp.Tools.GetValueOrDefault((req.Tool, decision)) + 1;
                    break;
                }
                case "heal.attempt":
                    if (span is not null) span.Heal++;
                    break;
                case "visual.finished":
                    // Krevu writes this reason itself (agents/visual.py); a server's or a page's text never gets here.
                    if (span is not null && e.Payload["skipped"] is JsonValue sk && sk.TryGetValue<string>(out var why))
                        span.Skipped = why.Length > 200 ? why[..200] : why;
                    break;
                case "review.opened" or "rounds.exhausted":
                    if (e.Payload["counters"] is JsonObject c) counters = KrevuJson.Read<RunCounters>(c.ToJsonString());
                    break;
            }
        }
        // A tool call with no decision recorded (the run stopped in between) still counts, as unknown.
        foreach (var (_, req) in requests)
            if (req.Span is { } sp) sp.Tools[(req.Tool, "unknown")] = sp.Tools.GetValueOrDefault((req.Tool, "unknown")) + 1;

        // In a real run the worker's tool calls go straight to the API's tool gate: they are in ToolAudit, not in the
        // events. Each row the events did not already count goes to the step that was running at its time.
        var audit = await db.ToolAudit.AsNoTracking().Where(a => a.RunId == runId).OrderBy(a => a.Id).ToListAsync(ct);
        var timeline = order.Select(k => spans[k]).Where(s => s.AnyStart <= s.AnyEnd).OrderBy(s => s.AnyStart).ToList();
        Span? SpanAt(DateTimeOffset at) =>
            timeline.LastOrDefault(s => s.AnyStart <= at && at <= s.AnyEnd) ?? timeline.LastOrDefault(s => s.AnyStart <= at);
        foreach (var row in audit)
        {
            if (seen.Contains(row.RequestId)) continue;
            toolCalls++;
            var decision = row.Decision is "allowed" or "denied" or "needs_approval" ? row.Decision : "unknown";
            if (decision == "denied") denied++;
            if (DateTimeOffset.TryParse(row.At, out var at) && SpanAt(at) is { } sp)
            {
                sp.Tools[(row.Tool, decision)] = sp.Tools.GetValueOrDefault((row.Tool, decision)) + 1;
                if (!string.IsNullOrEmpty(row.RuleId))
                {
                    if (!sp.ToolRuleIds.TryGetValue((row.Tool, decision), out var rset))
                        sp.ToolRuleIds[(row.Tool, decision)] = rset = new HashSet<string>(StringComparer.Ordinal);
                    rset.Add(row.RuleId);
                }
            }
            if (TryEnum<AgentId>(row.Agent, out var agent))
            {
                var acc = Acc(agent);
                acc.ToolCalls++;
                if (row.Tool == ToolPolicy.McpCall && McpName(Parse(row.ArgumentsJson)) is { } m)
                    acc.Mcp[m] = acc.Mcp.GetValueOrDefault(m) + 1;
                if (row.Subagent is { } name && TryEnum<DeveloperSubagent>(name, out var subagent))
                    (acc.Subs.TryGetValue(subagent, out var sa) ? sa : acc.Subs[subagent] = new SubAcc()).ToolCalls++;
            }
        }

        var spanList = order.Select(k => spans[k]).Select(s =>
        {
            if (s.Agents.Count == 0 && NodeAgent.TryGetValue(s.Node, out var fallback)) s.Agents.Add(fallback);
            var ms = s.End >= s.Start ? (s.End - s.Start).TotalMilliseconds : 0;
            foreach (var a in s.Agents) Acc(a).Ms += ms;
            return new TraceSpan
            {
                Node = s.Node, Step = s.Step, Attempt = Math.Max(1, s.Attempt), Attempts = Math.Max(1, s.Attempts.Count), Agents = [.. s.Agents],
                StartedAt = Stamp(s.Start), EndedAt = Stamp(s.End), DurationMs = ms, ModelCalls = s.Calls, Tokens = s.Tokens,
                InputTokens = split ? s.In : null, CachedTokens = split ? s.Cached : null, OutputTokens = split ? s.Out : null,
                Cost = Math.Round(s.Cost, 6), Heal = s.Heal > 0 ? s.Heal : null, Skipped = s.Skipped,
                Tools = [.. s.Tools.OrderBy(t => t.Key.Tool, StringComparer.Ordinal).ThenBy(t => t.Key.Decision, StringComparer.Ordinal)
                    .Select(t => new TraceTool
                    {
                        Tool = t.Key.Tool,
                        Decision = Wire.ParseEnum<TraceToolDecision>(t.Key.Decision),
                        Count = t.Value,
                        RuleIds = s.ToolRuleIds.TryGetValue(t.Key, out var rids) && rids.Count > 0 ? [.. rids.Order(StringComparer.Ordinal)] : null,
                    })],
            };
        }).ToList();

        var agentList = Enum.GetValues<AgentId>().Where(agents.ContainsKey).Select(a =>
        {
            var x = agents[a];
            return new TraceAgent
            {
                Agent = a, StartedAt = x.Start is { } s ? Stamp(s) : null, EndedAt = x.End is { } e ? Stamp(e) : null, DurationMs = x.Ms,
                ModelCalls = x.Calls, Tokens = x.Tokens, Cost = Math.Round(x.Cost, 6), ToolCalls = x.ToolCalls,
                InputTokens = split ? x.In : null, CachedTokens = split ? x.Cached : null, OutputTokens = split ? x.Out : null,
                McpTools = x.Mcp.Count == 0 ? null : [.. x.Mcp.Select(m => new TraceMcpTool { Server = m.Key.Server, Tool = m.Key.Tool, Count = m.Value })],
                Subagents = [.. Enum.GetValues<DeveloperSubagent>().Where(x.Subs.ContainsKey).Select(sub =>
                {
                    var v = x.Subs[sub];
                    return new TraceSubagent
                    {
                        Subagent = sub, StartedAt = v.Start is { } st ? Stamp(st) : null, EndedAt = v.End is { } en ? Stamp(en) : null,
                        DurationMs = v.Start is { } a1 && v.End is { } b1 && b1 >= a1 ? (b1 - a1).TotalMilliseconds : 0,
                        ToolCalls = v.ToolCalls, Tasks = v.Tasks,
                    };
                })],
            };
        }).ToList();

        var started = DateTimeOffset.TryParse(run.StartedAt, out var rs) ? rs : events.FirstOrDefault()?.At ?? DateTimeOffset.MinValue;
        DateTimeOffset? ended = DateTimeOffset.TryParse(run.FinishedAt, out var rf) ? rf : null;
        var last = ended ?? (events.Count > 0 ? events[^1].At : started);
        var traceAttachments = await db.Attachments.AsNoTracking()
            .Where(a => a.RunId == runId)
            .OrderBy(a => a.Id)
            .Select(a => new TraceAttachment { Name = SecretMask.Text(Redactor.Text(a.Name)), SizeBytes = (int)a.SizeBytes })
            .ToListAsync(ct);
        return new RunTrace
        {
            RunId = run.Id, Phase = Wire.ParseEnum<RunPhase>(run.Phase), StartedAt = Stamp(started), EndedAt = ended is { } en ? Stamp(en) : null,
            DurationMs = Math.Max(0, (last - started).TotalMilliseconds),
            Totals = new TraceTotals
            {
                ModelCalls = calls, Tokens = lastTokens, Cost = Math.Round(lastCost, 6), ToolCalls = toolCalls, Denied = denied,
                InputTokens = split && calls > 0 ? totalIn : null, CachedTokens = split && calls > 0 ? totalCached : null, OutputTokens = split && calls > 0 ? totalOut : null,
            },
            Counters = counters, Agents = agentList, Spans = spanList,
            Attachments = traceAttachments.Count > 0 ? traceAttachments : null,
        };
    }

    private static string Stamp(DateTimeOffset t) => t.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");

    // ---------------------------------------------------------------- the audit export

    private static readonly System.Text.RegularExpressions.Regex McpNamePattern = new("^[a-z0-9_-]{1,64}$");

    /// <summary>An mcp.call's server and tool, when both are plain catalog-shaped names; anything else is not shown.</summary>
    private static (string, string)? McpName(JsonObject? args) =>
        args?["server"] is JsonValue sv && sv.TryGetValue<string>(out var server) && McpNamePattern.IsMatch(server)
        && args["tool"] is JsonValue tv && tv.TryGetValue<string>(out var tool) && McpNamePattern.IsMatch(tool)
            ? (server, tool) : null;

    private static JsonObject? Parse(string json)
    {
        try { return JsonNode.Parse(json) as JsonObject; } catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>Arguments whose short string values are kept (names, never content); everything else becomes its size.</summary>
    private static readonly HashSet<string> KeepArgs = new(StringComparer.Ordinal)
    {
        "path", "paths", "name", "version", "manager", "taskId", "project", "stack", "files", "branch", "slug", "kind", "scope",
    };

    /// <summary>One argument value as the export shows it: a short name or path (checked for secrets), a number, or a size.</summary>
    public static JsonNode? ExportValue(string key, JsonNode? value)
    {
        if (Redactor.IsSensitiveName(key)) return Redactor.Mask;
        switch (value)
        {
            case null:
                return null;
            case JsonValue v when v.TryGetValue<string>(out var s):
                return KeepArgs.Contains(key) && s.Length <= 300 && !s.Contains('\n') ? Redactor.Text(s) : new JsonObject { ["size"] = s.Length };
            case JsonValue v when v.TryGetValue<bool>(out var b):
                return b;
            case JsonValue v when v.TryGetValue<double>(out var d):
                return d;
            case JsonArray a when KeepArgs.Contains(key) && a.All(x => x is JsonValue xv && xv.TryGetValue<string>(out var xs) && xs.Length <= 300 && !xs.Contains('\n')):
                return new JsonArray([.. a.Take(200).Select(x => (JsonNode)Redactor.Text((string)x!))]);
            case JsonArray a:
                return new JsonObject { ["count"] = a.Count };
            case JsonObject o:
                return new JsonObject { ["size"] = o.ToJsonString().Length };
            default:
                return new JsonObject { ["size"] = value.ToJsonString().Length };
        }
    }

    public async Task<AuditExport?> AuditAsync(string runId, CancellationToken ct = default)
    {
        if (!await db.Runs.AsNoTracking().AnyAsync(r => r.Id == runId, ct)) return null;
        var rows = await db.ToolAudit.AsNoTracking().Where(a => a.RunId == runId).OrderBy(a => a.Id).ToListAsync(ct);
        var events = await EventsAsync(runId, ct);
        var results = new Dictionary<string, (bool Ok, string? Error)>(StringComparer.Ordinal);
        foreach (var e in events.Where(e => e.Type == "tool.result"))
            results[(string?)e.Payload["requestId"] ?? ""] = (e.Payload["ok"] is JsonValue ok && ok.TryGetValue<bool>(out var b) && b, (string?)e.Payload["error"]);
        var acknowledged = events.LastOrDefault(e => e.Type == "gate.resolved" && e.Payload["acknowledged"] is JsonArray { Count: > 0 })?.Payload["acknowledged"] as JsonArray;

        return new AuditExport
        {
            RunId = runId, ExportedAt = Clock.Now(time),
            Entries = [.. rows.Select(r =>
            {
                JsonObject args = [];
                if (JsonNode.Parse(r.ArgumentsJson) is JsonObject raw)
                    foreach (var (k, v) in raw) args[k] = ExportValue(k, v);
                var has = results.TryGetValue(r.RequestId, out var res);
                return new AuditEntry
                {
                    At = r.At, RequestId = r.RequestId, Agent = r.Agent, Subagent = r.Subagent, Tool = r.Tool,
                    Decision = Wire.ParseEnum<AuditEntryDecision>(r.Decision), Reason = Short(r.Reason), Arguments = args,
                    Ok = has ? res.Ok : null, Error = has && res.Error is { Length: > 0 } err ? Short(err) : null,
                    RuleId = r.RuleId,
                };
            })],
            Acknowledged = [.. (acknowledged ?? []).OfType<JsonObject>().Select(a => new Acknowledgement
            {
                Id = Redactor.Text((string?)a["id"] ?? ""), Reason = Redactor.Text((string?)a["reason"] ?? ""),
            })],
        };
    }

    /// <summary>A reason or an error as the export shows it: its first line, at most 200 characters, checked for secrets.</summary>
    private static string Short(string s)
    {
        var line = s.Split('\n', 2)[0].TrimEnd('\r');
        return Redactor.Text(line.Length > 200 ? line[..200] + "..." : line);
    }
}
