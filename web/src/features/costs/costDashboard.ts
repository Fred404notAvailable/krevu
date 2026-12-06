import type { AgentId, RunSummary } from '../../api';
import type { RunTrace } from '../../api/generated/contracts';

export interface AgentSpendRow {
  agent: AgentId;
  cost: number;
  sharePct: number;
  tokens: number;
  modelCalls: number;
  inputTokens?: number;
  cachedTokens?: number;
  outputTokens?: number;
}

export interface WeekSpendRow {
  weekStart: string;
  runCount: number;
  cost: number;
  tokens: number;
}

export interface RunSpendRow {
  runId: string;
  prompt: string;
  phase: RunSummary['phase'];
  startedAt: string;
  cost: number;
  tokens: number;
  modelCalls: number;
  hasSplit: boolean;
  inputTokens?: number;
  cachedTokens?: number;
  outputTokens?: number;
}

export interface TokensByKind {
  /** Sum of non-cached input + cached + output across runs that recorded a token split. */
  splitTotal: number;
  inputTokens: number;
  cachedTokens: number;
  outputTokens: number;
  /** Total tokens across ALL stored runs (including pre-split runs). */
  total: number;
}

export interface CostDashboardData {
  totalCost: number;
  totalTokens: number;
  runCount: number;
  splitRunCount: number;
  legacyRunCount: number;
  tokensByKind: TokensByKind;
  byAgent: AgentSpendRow[];
  byWeek: WeekSpendRow[];
  last10Runs: RunSpendRow[];
}

const roundCost = (n: number) => Math.round(n * 1e6) / 1e6;

/** UTC Monday (`YYYY-MM-DD`) of the ISO week containing `isoDate`. */
export function weekStartIso(isoDate: string): string {
  const ms = Date.parse(isoDate);
  if (!Number.isFinite(ms)) return 'unknown';
  const d = new Date(ms);
  const utcDay = d.getUTCDay(); // 0=Sun..6=Sat
  const offset = (utcDay + 6) % 7; // Mon -> 0, Sun -> 6
  const monday = new Date(Date.UTC(d.getUTCFullYear(), d.getUTCMonth(), d.getUTCDate() - offset));
  return monday.toISOString().slice(0, 10);
}

/** Build the Cost dashboard strictly from existing RunSummary + RunTrace records (no new data collected). */
export function buildCostDashboard(entries: ReadonlyArray<{ run: RunSummary; trace: RunTrace }>): CostDashboardData {
  const sorted = [...entries].sort((a, b) => Date.parse(b.run.startedAt) - Date.parse(a.run.startedAt));

  let totalCost = 0;
  let totalTokens = 0;
  let splitRunCount = 0;
  let legacyRunCount = 0;
  let inSplit = 0;
  let cachedSplit = 0;
  let outSplit = 0;

  const agents = new Map<AgentId, {
    cost: number; tokens: number; modelCalls: number;
    hasSplit: boolean; inputTokens: number; cachedTokens: number; outputTokens: number;
  }>();
  const weeks = new Map<string, { runCount: number; cost: number; tokens: number }>();
  const runRows: RunSpendRow[] = [];

  for (const { run, trace } of sorted) {
    const cost = trace.totals.cost;
    const tokens = trace.totals.tokens;
    const hasSplit = trace.totals.inputTokens !== undefined;
    totalCost += cost;
    totalTokens += tokens;

    if (hasSplit) {
      splitRunCount += 1;
      inSplit += trace.totals.inputTokens ?? 0;
      cachedSplit += trace.totals.cachedTokens ?? 0;
      outSplit += trace.totals.outputTokens ?? 0;
    } else {
      legacyRunCount += 1;
    }

    const wk = weekStartIso(run.startedAt || trace.startedAt);
    const wAcc = weeks.get(wk) ?? { runCount: 0, cost: 0, tokens: 0 };
    wAcc.runCount += 1;
    wAcc.cost += cost;
    wAcc.tokens += tokens;
    weeks.set(wk, wAcc);

    for (const a of trace.agents) {
      const acc = agents.get(a.agent) ?? {
        cost: 0, tokens: 0, modelCalls: 0, hasSplit: a.inputTokens !== undefined, inputTokens: 0, cachedTokens: 0, outputTokens: 0,
      };
      acc.cost += a.cost;
      acc.tokens += a.tokens;
      acc.modelCalls += a.modelCalls;
      if (a.inputTokens === undefined) {
        acc.hasSplit = false;
      } else {
        acc.inputTokens += a.inputTokens;
        acc.cachedTokens += a.cachedTokens ?? 0;
        acc.outputTokens += a.outputTokens ?? 0;
      }
      agents.set(a.agent, acc);
    }

    runRows.push({
      runId: run.id,
      prompt: run.prompt,
      phase: run.phase,
      startedAt: run.startedAt || trace.startedAt,
      cost: roundCost(cost),
      tokens,
      modelCalls: trace.totals.modelCalls,
      hasSplit,
      ...(hasSplit ? {
        inputTokens: trace.totals.inputTokens,
        cachedTokens: trace.totals.cachedTokens ?? 0,
        outputTokens: trace.totals.outputTokens ?? 0,
      } : {}),
    });
  }

  const roundedTotal = roundCost(totalCost);
  const byAgent: AgentSpendRow[] = [...agents.entries()]
    .map(([agent, a]) => ({
      agent,
      cost: roundCost(a.cost),
      sharePct: totalCost > 0 ? Math.round((a.cost / totalCost) * 1000) / 10 : 0,
      tokens: a.tokens,
      modelCalls: a.modelCalls,
      ...(a.hasSplit && a.tokens > 0 ? {
        inputTokens: a.inputTokens,
        cachedTokens: a.cachedTokens,
        outputTokens: a.outputTokens,
      } : {}),
    }))
    .sort((a, b) => b.cost - a.cost);

  const byWeek: WeekSpendRow[] = [...weeks.entries()]
    .map(([weekStart, w]) => ({
      weekStart,
      runCount: w.runCount,
      cost: roundCost(w.cost),
      tokens: w.tokens,
    }))
    .sort((a, b) => b.weekStart.localeCompare(a.weekStart));

  return {
    totalCost: roundedTotal,
    totalTokens,
    runCount: sorted.length,
    splitRunCount,
    legacyRunCount,
    tokensByKind: {
      inputTokens: inSplit,
      cachedTokens: cachedSplit,
      outputTokens: outSplit,
      splitTotal: inSplit + outSplit,
      total: totalTokens,
    },
    byAgent,
    byWeek,
    last10Runs: runRows.slice(0, 10),
  };
}
