import { useEffect, useMemo, useState } from 'react';
import { agentLabel, useApi, useLive, useSettings, type AgentId, type RunSummary } from '../../api';
import type { RunTrace } from '../../api/generated/contracts';
import { moneyWithInr } from '../../lib/format';
import { ParticleRim } from '../../particles/ParticleSurface';
import { TopBarContent } from '../shell/TopBar';
import { buildCostDashboard } from './costDashboard';

const BAR_TONE: Partial<Record<AgentId, string>> = {
  prompt_optimizer: 'bg-mute',
  architect: 'bg-caution',
  developer: 'bg-pass',
  qa: 'bg-bone',
  security: 'bg-fail',
  review: 'bg-caution',
  devops: 'bg-mute',
};

/** Pure view component for tests and CostsPage. */
export function CostDashboardView({
  entries,
  inrRate,
  loading,
}: {
  entries: ReadonlyArray<{ run: RunSummary; trace: RunTrace }>;
  inrRate?: number;
  loading?: boolean;
}) {
  const data = useMemo(() => buildCostDashboard(entries), [entries]);
  const fmtMoney = (usd: number) => moneyWithInr(usd, inrRate);
  const fmtNum = (n: number) => n.toLocaleString('en-US');

  return (
    <div className="h-full overflow-y-auto px-4 py-6 min-[900px]:px-8" data-testid="cost-dashboard">
      <TopBarContent>
        <span className="truncate font-mono text-[13px] text-mute">
          Runs & Spend · {data.runCount} run{data.runCount === 1 ? '' : 's'} · {fmtMoney(data.totalCost)}
        </span>
      </TopBarContent>

      <div className="mx-auto max-w-4xl space-y-6">
        <header>
          <h1 className="m-0 text-xl font-medium">Runs & Cost Dashboard</h1>
          <p className="mt-1 text-sm text-mute">
            Built directly from stored run cost records and traces. Money shows in USD{inrRate && inrRate > 0 ? ` and INR (₹${inrRate}/USD)` : ''}.
          </p>
        </header>

        {loading && entries.length === 0 ? (
          <p className="text-sm text-mute">Loading run traces…</p>
        ) : data.runCount === 0 ? (
          <ParticleRim radius={14} className="bg-ink p-6">
            <p className="m-0 text-sm text-mute">No stored runs yet. Start a run in the Workspace to inspect costs, tokens, and agent share.</p>
          </ParticleRim>
        ) : (
          <>
            <div className="grid gap-4 sm:grid-cols-3">
              <ParticleRim radius={14} className="bg-ink p-4">
                <div className="font-mono text-[11px] uppercase text-mute">Total spend</div>
                <div className="mt-1 font-mono text-lg text-bone" data-testid="total-spend">{fmtMoney(data.totalCost)}</div>
                <div className="mt-1 text-xs text-mute">{data.runCount} stored run{data.runCount === 1 ? '' : 's'}</div>
              </ParticleRim>
              <ParticleRim radius={14} className="bg-ink p-4">
                <div className="font-mono text-[11px] uppercase text-mute">Total tokens</div>
                <div className="mt-1 font-mono text-lg text-bone" data-testid="total-tokens">{fmtNum(data.totalTokens)}</div>
                <div className="mt-1 text-xs text-mute">
                  {data.legacyRunCount > 0
                    ? `${data.splitRunCount} with split · ${data.legacyRunCount} pre-split total-only`
                    : `${data.splitRunCount} with token split`}
                </div>
              </ParticleRim>
              <ParticleRim radius={14} className="bg-ink p-4">
                <div className="font-mono text-[11px] uppercase text-mute">Tokens by kind (split runs)</div>
                {data.splitRunCount === 0 ? (
                  <div className="mt-1 text-xs text-mute" data-testid="tokens-by-kind-none">Total only (all runs pre-split)</div>
                ) : (
                  <dl className="m-0 mt-1 space-y-0.5 font-mono text-xs text-bone" data-testid="tokens-by-kind">
                    <div className="flex justify-between gap-2"><dt className="text-mute">Input</dt><dd className="m-0">{fmtNum(data.tokensByKind.inputTokens)}</dd></div>
                    <div className="flex justify-between gap-2"><dt className="text-mute">Cached</dt><dd className="m-0">{fmtNum(data.tokensByKind.cachedTokens)}</dd></div>
                    <div className="flex justify-between gap-2"><dt className="text-mute">Output</dt><dd className="m-0">{fmtNum(data.tokensByKind.outputTokens)}</dd></div>
                  </dl>
                )}
              </ParticleRim>
            </div>

            <ParticleRim radius={14} as="section" className="bg-ink p-5" aria-labelledby="agent-spend-title">
              <h2 id="agent-spend-title" className="m-0 text-[16px]">Spend & share by agent</h2>
              {data.byAgent.length === 0 ? (
                <p className="mt-2 text-sm text-mute">No agent model calls recorded yet.</p>
              ) : (
                <ul className="m-0 mt-3 list-none space-y-2 p-0" data-testid="agent-share-list">
                  {data.byAgent.map((a) => (
                    <li key={a.agent} data-agent={a.agent} className="grid grid-cols-[120px_1fr_auto] items-center gap-3 text-xs">
                      <span className="truncate text-bone">{agentLabel(a.agent)}</span>
                      <span className="h-2 overflow-hidden rounded-full bg-graphite" aria-hidden="true">
                        <span className={`block h-full rounded-full ${BAR_TONE[a.agent] ?? 'bg-mute'}`} style={{ width: `${Math.max(1.5, a.sharePct)}%` }} />
                      </span>
                      <span className="font-mono text-mute tabular-nums">
                        {fmtMoney(a.cost)} ({a.sharePct.toFixed(1)}%) · {a.modelCalls} call{a.modelCalls === 1 ? '' : 's'}
                      </span>
                    </li>
                  ))}
                </ul>
              )}
            </ParticleRim>

            <ParticleRim radius={14} as="section" className="bg-ink p-5" aria-labelledby="weekly-spend-title">
              <h2 id="weekly-spend-title" className="m-0 text-[16px]">Spend per week (UTC)</h2>
              <div className="mt-3 overflow-x-auto">
                <table className="w-full border-collapse text-left text-xs" data-testid="weekly-spend-table">
                  <thead>
                    <tr className="border-b border-line/60 font-mono text-[11px] uppercase text-mute">
                      <th className="py-1.5 pr-4 font-normal">Week starting</th>
                      <th className="py-1.5 pr-4 font-normal">Runs</th>
                      <th className="py-1.5 pr-4 font-normal">Tokens</th>
                      <th className="py-1.5 font-normal">Spend</th>
                    </tr>
                  </thead>
                  <tbody>
                    {data.byWeek.map((w) => (
                      <tr key={w.weekStart} className="border-b border-line/30 font-mono">
                        <td className="py-2 pr-4 text-bone">{w.weekStart}</td>
                        <td className="py-2 pr-4 text-mute">{w.runCount}</td>
                        <td className="py-2 pr-4 text-mute">{fmtNum(w.tokens)}</td>
                        <td className="py-2 text-bone">{fmtMoney(w.cost)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </ParticleRim>

            <ParticleRim radius={14} as="section" className="bg-ink p-5" aria-labelledby="last-runs-title">
              <h2 id="last-runs-title" className="m-0 text-[16px]">Last 10 runs</h2>
              <div className="mt-3 overflow-x-auto">
                <table className="w-full border-collapse text-left text-xs" data-testid="last-runs-table">
                  <thead>
                    <tr className="border-b border-line/60 font-mono text-[11px] uppercase text-mute">
                      <th className="py-1.5 pr-4 font-normal">Prompt</th>
                      <th className="py-1.5 pr-4 font-normal">Phase</th>
                      <th className="py-1.5 pr-4 font-normal">Tokens</th>
                      <th className="py-1.5 font-normal">Spend</th>
                    </tr>
                  </thead>
                  <tbody>
                    {data.last10Runs.map((r) => (
                      <tr key={r.runId} data-run-id={r.runId} className="border-b border-line/30">
                        <td className="max-w-xs truncate py-2 pr-4 text-bone" title={r.prompt}>{r.prompt}</td>
                        <td className="py-2 pr-4 font-mono text-mute">{r.phase}</td>
                        <td className="py-2 pr-4 font-mono text-mute">
                          {r.hasSplit
                            ? `${fmtNum(r.tokens)} (${fmtNum(r.inputTokens ?? 0)} in / ${fmtNum(r.cachedTokens ?? 0)} cached / ${fmtNum(r.outputTokens ?? 0)} out)`
                            : `${fmtNum(r.tokens)} total only`}
                        </td>
                        <td className="py-2 font-mono text-bone">{fmtMoney(r.cost)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </ParticleRim>
          </>
        )}
      </div>
    </div>
  );
}

export function CostsPage() {
  const api = useApi();
  const settings = useSettings();
  const runs = useLive(api.runs.subscribeAll, () => api.runs.list(), [api]);
  const [entries, setEntries] = useState<Array<{ run: RunSummary; trace: RunTrace }>>([]);
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    document.title = 'Runs & Costs – Krevu';
  }, []);

  useEffect(() => {
    let alive = true;
    Promise.all(
      runs.map(async (run) => {
        const trace = await api.runs.trace(run.id);
        return { run, trace };
      }),
    )
      .then((res) => {
        if (alive) {
          setEntries(res);
          setLoading(false);
        }
      })
      .catch(() => {
        if (alive) setLoading(false);
      });
    return () => { alive = false; };
  }, [api, runs]);

  return <CostDashboardView entries={entries} inrRate={settings.inrRate} loading={loading} />;
}
