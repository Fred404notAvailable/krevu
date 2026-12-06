import type { AgentId, RunCounters, RunTrace, TraceAgent, TraceAttachment, TraceSpan, TraceTool } from '../../api/generated/contracts';
import type { RunEvent } from '../../api';
import type { RunView } from './runView';

/** A run is over: its trace no longer changes, and the Trace tab shows. */
export const traceable = (view: RunView | null | undefined) => !!view && (view.status === 'done' || view.status === 'failed' || view.stopped !== null);

/**
 * A run's trace from its events, for the mock backend: the same rules as the API's TraceService
 * (docs/tracing.md). Steps come from each event's origin; events without one (the mock's) start a new
 * step at every agent.started. Only types, times, numbers, tool names and decisions are read, never text.
 */

const AGENTS: AgentId[] = ['prompt_optimizer', 'architect', 'developer', 'security', 'qa', 'review', 'devops'];

interface Acc { calls: number; tokens: number; cost: number; inp: number; cached: number; out: number; tools: number; ms: number; mcp: Map<string, number>; start?: string; end?: string; subs: Map<string, { tools: number; tasks: number; start?: string; end?: string }> }

export function buildTrace(runId: string, phase: RunTrace['phase'], events: RunEvent[]): RunTrace {
  type Span = { node: string; step: number; attempt: number; attempts: Set<number>; agents: AgentId[]; start: number; end: number; calls: number; tokens: number; cost: number; inp: number; cached: number; out: number; heal: number; skipped?: string; tools: Map<string, number> };
  const spans: Span[] = [];
  const byKey = new Map<string, Span>();
  const agents = new Map<AgentId, Acc>();
  const acc = (a: AgentId) => agents.get(a) ?? agents.set(a, { calls: 0, tokens: 0, cost: 0, inp: 0, cached: 0, out: 0, tools: 0, ms: 0, mcp: new Map(), subs: new Map() }).get(a)!;
  const requests = new Map<string, { tool: string; span?: Span }>();
  let lastCost = 0;
  let lastTokens = 0;
  let calls = 0;
  let toolCalls = 0;
  let denied = 0;
  // The split shows only when every cost record carries it (runs from Phase 6 on).
  let split = true;
  const all = { inp: 0, cached: 0, out: 0 };
  const traceAttachments: TraceAttachment[] = [];
  const seenAttachments = new Set<string>();
  let counters: RunCounters | undefined;
  let current: Span | undefined;
  let auto = 0;

  for (const e of events) {
    const at = Date.parse(e.at);
    const origin = (e as { origin?: { node: string; step: number; attempt: number } }).origin;
    const p = e.payload as Record<string, unknown>;
    if (origin) {
      const key = `${origin.node}#${origin.step}`;
      let s = byKey.get(key);
      if (!s) {
        s = { node: origin.node, step: origin.step, attempt: 0, attempts: new Set(), agents: [], start: Infinity, end: -Infinity, calls: 0, tokens: 0, cost: 0, inp: 0, cached: 0, out: 0, heal: 0, tools: new Map() };
        byKey.set(key, s);
        spans.push(s);
      }
      s.attempts.add(origin.attempt);
      if (origin.attempt > s.attempt) { s.attempt = origin.attempt; s.start = Infinity; s.end = -Infinity; }
      if (origin.attempt === s.attempt) { s.start = Math.min(s.start, at); s.end = Math.max(s.end, at); }
      current = s;
    } else if (e.type === 'agent.started' && (!current || !current.agents.includes(p.agent as AgentId) || !p.subagent)) {
      current = { node: String(p.agent), step: auto++, attempt: 1, attempts: new Set([1]), agents: [], start: at, end: at, calls: 0, tokens: 0, cost: 0, inp: 0, cached: 0, out: 0, heal: 0, tools: new Map() };
      spans.push(current);
    } else if (current && !origin) {
      current.end = Math.max(current.end, at);
    }
    const span = current;
    switch (e.type) {
      case 'attachment.added': {
        const a = e.payload.attachment;
        if (!seenAttachments.has(a.id)) {
          seenAttachments.add(a.id);
          traceAttachments.push({ name: a.name, sizeBytes: a.sizeBytes });
        }
        break;
      }
      case 'agent.started': {
        const a = p.agent as AgentId;
        if (span && !span.agents.includes(a)) span.agents.push(a);
        const x = acc(a);
        x.start ??= e.at;
        if (typeof p.subagent === 'string') {
          const sub = x.subs.get(p.subagent) ?? x.subs.set(p.subagent, { tools: 0, tasks: 0 }).get(p.subagent)!;
          sub.start ??= e.at;
          sub.tasks += 1;
        }
        break;
      }
      case 'agent.finished': {
        const x = acc(p.agent as AgentId);
        x.end = e.at;
        if (typeof p.subagent === 'string' && x.subs.has(p.subagent)) x.subs.get(p.subagent)!.end = e.at;
        break;
      }
      case 'cost.updated': {
        const cost = Number(p.cost) || 0;
        const tokens = Number(p.tokens) || 0;
        const dc = Math.max(0, cost - lastCost);
        const dt = Math.max(0, tokens - lastTokens);
        lastCost = Math.max(lastCost, cost);
        lastTokens = Math.max(lastTokens, tokens);
        calls += 1;
        const c = p.call as { input: number; cached: number; output: number } | undefined;
        if (!c) split = false;
        const ci = c?.input ?? 0; const cc = c?.cached ?? 0; const co = c?.output ?? 0;
        all.inp += ci; all.cached += cc; all.out += co;
        if (span) {
          span.calls += 1; span.cost += dc; span.tokens += dt; span.inp += ci; span.cached += cc; span.out += co;
          const who = span.agents[span.agents.length - 1] ?? 'developer';
          if (!span.agents.includes(who)) span.agents.push(who);
          const x = acc(who);
          x.calls += 1; x.cost += dc; x.tokens += dt; x.inp += ci; x.cached += cc; x.out += co;
        }
        break;
      }
      case 'tool.requested': {
        toolCalls += 1;
        requests.set(String(p.requestId), { tool: String(p.tool), span });
        const x = acc(p.agent as AgentId);
        x.tools += 1;
        const args = p.arguments as { server?: unknown; tool?: unknown } | undefined;
        if (p.tool === 'mcp.call' && typeof args?.server === 'string' && typeof args.tool === 'string' && MCP_NAME.test(args.server) && MCP_NAME.test(args.tool)) {
          const k = `${args.server}\u0000${args.tool}`;
          x.mcp.set(k, (x.mcp.get(k) ?? 0) + 1);
        }
        if (typeof p.subagent === 'string') (x.subs.get(p.subagent) ?? x.subs.set(p.subagent, { tools: 0, tasks: 0 }).get(p.subagent)!).tools += 1;
        break;
      }
      case 'tool.decided': {
        const d = ['allowed', 'denied', 'needs_approval'].includes(String(p.decision)) ? String(p.decision) : 'unknown';
        if (d === 'denied') denied += 1;
        const r = requests.get(String(p.requestId));
        requests.delete(String(p.requestId));
        const s = r?.span ?? span;
        if (r && s) s.tools.set(`${r.tool}\u0000${d}`, (s.tools.get(`${r.tool}\u0000${d}`) ?? 0) + 1);
        break;
      }
      case 'heal.attempt':
        if (span) span.heal += 1;
        break;
      case 'visual.finished':
        // Krevu's own reason for doing nothing; a page's text never gets here.
        if (span && typeof p.skipped === 'string') span.skipped = p.skipped.slice(0, 200);
        break;
      case 'review.opened':
      case 'rounds.exhausted':
        if (p.counters) counters = p.counters as RunCounters;
        break;
      default:
        break;
    }
  }
  for (const r of requests.values()) if (r.span) r.span.tools.set(`${r.tool}\u0000unknown`, (r.span.tools.get(`${r.tool}\u0000unknown`) ?? 0) + 1);

  const iso = (t: number) => new Date(Number.isFinite(t) ? t : 0).toISOString();
  const outSpans: TraceSpan[] = spans.map((s) => {
    const ms = s.end >= s.start ? s.end - s.start : 0;
    for (const a of s.agents) acc(a).ms += ms;
    const tools: TraceTool[] = [...s.tools.entries()].sort(([a], [b]) => a.localeCompare(b)).map(([k, count]) => {
      const [tool, decision] = k.split('\u0000');
      return { tool, decision: decision as TraceTool['decision'], count };
    });
    return {
      node: s.node, step: s.step, attempt: Math.max(1, s.attempt), attempts: Math.max(1, s.attempts.size), agents: s.agents,
      startedAt: iso(s.start), endedAt: iso(s.end), durationMs: ms, modelCalls: s.calls, tokens: s.tokens, cost: round(s.cost),
      ...(split ? { inputTokens: s.inp, cachedTokens: s.cached, outputTokens: s.out } : {}),
      ...(s.heal ? { heal: s.heal } : {}), ...(s.skipped ? { skipped: s.skipped } : {}), tools,
    };
  });
  const outAgents: TraceAgent[] = AGENTS.filter((a) => agents.has(a)).map((a) => {
    const x = agents.get(a)!;
    return {
      agent: a, ...(x.start ? { startedAt: x.start } : {}), ...(x.end ? { endedAt: x.end } : {}), durationMs: x.ms,
      modelCalls: x.calls, tokens: x.tokens, cost: round(x.cost), toolCalls: x.tools,
      ...(split ? { inputTokens: x.inp, cachedTokens: x.cached, outputTokens: x.out } : {}),
      ...(x.mcp.size ? { mcpTools: [...x.mcp.entries()].sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0)).map(([k, count]) => {
        const [server, tool] = k.split('\u0000');
        return { server, tool, count };
      }) } : {}),
      subagents: [...x.subs.entries()].map(([subagent, v]) => ({
        subagent: subagent as TraceAgent['subagents'][number]['subagent'], ...(v.start ? { startedAt: v.start } : {}), ...(v.end ? { endedAt: v.end } : {}),
        durationMs: v.start && v.end ? Math.max(0, Date.parse(v.end) - Date.parse(v.start)) : 0, toolCalls: v.tools, tasks: v.tasks,
      })),
    };
  });
  const first = events[0] ? Date.parse(events[0].at) : 0;
  const last = events.length ? Date.parse(events[events.length - 1].at) : first;
  return {
    runId, phase, startedAt: iso(first), ...(['done', 'failed', 'completed_with_errors'].includes(phase) ? { endedAt: iso(last) } : {}),
    durationMs: Math.max(0, last - first),
    totals: {
      modelCalls: calls, tokens: lastTokens, cost: round(lastCost), toolCalls, denied,
      ...(split && calls > 0 ? { inputTokens: all.inp, cachedTokens: all.cached, outputTokens: all.out } : {}),
    },
    ...(counters ? { counters } : {}),
    ...(traceAttachments.length > 0 ? { attachments: traceAttachments } : {}),
    agents: outAgents, spans: outSpans,
  };
}

/** Krevu's catalog names only; anything else a server might claim is not shown. */
const MCP_NAME = /^[a-z0-9_-]{1,64}$/;

const round = (n: number) => Math.round(n * 1e6) / 1e6;
