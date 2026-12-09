import { useEffect, useState } from 'react';
import { agentLabel, useApi } from '../../api';
import type { AgentId, RunTrace } from '../../api/generated/contracts';
import { Button } from '../../components/Button';
import { duration, money } from '../../lib/format';
import type { RunView } from '../runs/runView';
import { traceable } from '../runs/trace';
import { download } from './report';

/** Shares of a whole, for the bars: never below a sliver, so a cheap agent still shows. */
const share = (part: number, whole: number) => (whole > 0 ? Math.max(1.5, (part / whole) * 100) : 0);

const TONE: Partial<Record<AgentId, string>> = {
  prompt_optimizer: 'bg-mute', architect: 'bg-caution', developer: 'bg-pass', qa: 'bg-bone', security: 'bg-fail', review: 'bg-caution', devops: 'bg-mute',
};

/** The Trace tab of a finished run: a timeline of its steps and the cost by agent (docs/tracing.md). */
export function TracePanel({ view }: { view: RunView | null }) {
  const { runs } = useApi();
  const [trace, setTrace] = useState<RunTrace | null>(null);
  const [error, setError] = useState<string | null>(null);
  const runId = view?.runId;
  const done = traceable(view);

  useEffect(() => {
    if (!runId || !done) return undefined;
    let live = true;
    runs.trace(runId).then((t) => { if (live) { setTrace(t); setError(null); } }, () => { if (live) setError('The trace could not be read. Try again in a moment.'); });
    return () => { live = false; };
  }, [runs, runId, done]);

  if (!view || !done) return <p className="m-auto p-6 text-center text-sm text-mute">The trace appears when the run has finished.</p>;
  if (error) return <p className="m-auto p-6 text-center text-sm text-fail" role="alert">{error}</p>;
  if (!trace) return <p className="m-auto p-6 text-center text-sm text-mute">Reading the trace...</p>;

  const total = trace.spans.reduce((n, s) => n + s.durationMs, 0);
  const costed = trace.agents.filter((a) => a.cost > 0 || a.modelCalls > 0 || !!a.mcpTools?.length);
  const saveAudit = async () => {
    const audit = await runs.audit(trace.runId);
    download(`krevu-audit-${trace.runId}.json`, JSON.stringify(audit, null, 2) + '\n', 'application/json');
  };

  return (
    <div role="tabpanel" aria-labelledby="tab-trace" className="min-h-0 flex-1 overflow-y-auto p-4" data-testid="trace-panel">
      <div className="flex flex-wrap items-start justify-between gap-2">
        <div>
          <h3 className="m-0 font-sans text-[15px] font-semibold">Trace</h3>
          <p className="m-0 mt-1 text-[13px] text-mute" data-testid="trace-totals">
            {trace.totals.modelCalls} model call{trace.totals.modelCalls === 1 ? '' : 's'} · {trace.totals.tokens.toLocaleString('en-US')} tokens ·{' '}
            <span className="text-bone" data-testid="trace-cost">{money(trace.totals.cost)}</span> · {trace.totals.toolCalls} tool call{trace.totals.toolCalls === 1 ? '' : 's'}
            {trace.totals.denied ? `, ${trace.totals.denied} refused` : ''} · {duration(trace.durationMs)}
          </p>
          {trace.totals.inputTokens !== undefined && (
            <p className="m-0 mt-0.5 text-[12px] text-mute" data-testid="trace-token-split">
              {trace.totals.inputTokens.toLocaleString('en-US')} in ({(trace.totals.cachedTokens ?? 0).toLocaleString('en-US')} cached) · {(trace.totals.outputTokens ?? 0).toLocaleString('en-US')} out
            </p>
          )}
        </div>
        <Button size="sm" variant="ghost" onClick={() => { void saveAudit(); }}>Download audit</Button>
      </div>

      <section aria-label="Cost by agent" className="mt-4">
        <h4 className="m-0 font-mono text-[11px] uppercase text-mute">Cost by agent</h4>
        {costed.length === 0 ? <p className="m-0 mt-1 text-[12px] text-mute">No model calls.</p> : (
          <ul className="m-0 mt-2 list-none space-y-1.5 p-0">
            {costed.map((a) => (
              <li key={a.agent} data-agent={a.agent} className="grid grid-cols-[104px_minmax(40px,1fr)_auto] min-[600px]:grid-cols-[148px_1fr_auto] items-center gap-2 text-[12px]">
                <span className="truncate text-bone">{agentLabel(a.agent)}</span>
                <span className="h-2 overflow-hidden rounded-full bg-ink" aria-hidden="true">
                  <span className={`block h-full rounded-full ${TONE[a.agent] ?? 'bg-mute'}`} style={{ width: `${share(a.cost, trace.totals.cost)}%` }} />
                </span>
                <span className="font-mono text-mute" title={a.inputTokens !== undefined ? `${a.inputTokens} in (${a.cachedTokens ?? 0} cached), ${a.outputTokens ?? 0} out` : `${a.tokens} tokens`}>
                  {money(a.cost)} · {a.modelCalls} call{a.modelCalls === 1 ? '' : 's'}
                </span>
                {!!a.mcpTools?.length && (
                  <span className="col-span-3 font-mono text-[11px] text-mute" data-testid="mcp-tools">
                    MCP: {a.mcpTools.map((m) => `${m.server}/${m.tool}${m.count > 1 ? ` ×${m.count}` : ''}`).join(', ')}
                  </span>
                )}
              </li>
            ))}
          </ul>
        )}
      </section>

      <section aria-label="Timeline" className="mt-5">
        <h4 className="m-0 font-mono text-[11px] uppercase text-mute">Timeline</h4>
        <ol className="m-0 mt-2 list-none space-y-1 p-0">
          {trace.spans.map((s) => (
            <li key={`${s.node}-${s.step}`} data-node={s.node} className="grid grid-cols-[104px_minmax(40px,1fr)_auto] min-[600px]:grid-cols-[148px_1fr_auto] items-center gap-2 text-[12px]">
              <span className="truncate font-mono text-bone" title={s.agents.map((a) => agentLabel(a)).join(', ')}>
                {s.node}{s.attempts > 1 ? ` (${s.attempt} of ${s.attempts})` : ''}
              </span>
              <span className="h-2 overflow-hidden rounded-full bg-ink" aria-hidden="true">
                <span className={`block h-full rounded-full ${TONE[s.agents[0] as AgentId] ?? 'bg-mute'}`} style={{ width: `${share(s.durationMs, total)}%` }} />
              </span>
              <span className="font-mono text-mute">
                {duration(s.durationMs)}{s.modelCalls ? ` · ${money(s.cost)}` : ''}{s.tools.length ? ` · ${s.tools.reduce((n, t) => n + t.count, 0)} tools` : ''}
                {(() => {
                  const rids = [...new Set(s.tools.flatMap((t) => t.ruleIds ?? []))];
                  return rids.length > 0 ? <span data-testid="trace-rule-ids"> · rules: {rids.join(', ')}</span> : null;
                })()}
              </span>
            </li>
          ))}
        </ol>
      </section>

      {trace.attachments && trace.attachments.length > 0 && (
        <div className="mt-4" data-testid="trace-attachments">
          <div className="text-[11px] font-medium uppercase tracking-[0.06em] text-mute mb-1.5">Attachments</div>
          <ul className="m-0 pl-4 text-[12px] text-ink space-y-0.5">
            {trace.attachments.map((a, i) => (
              <li key={`${a.name}-${i}`} className="tabular-nums">
                <span className="font-mono">{a.name}</span> ({a.sizeBytes} B)
              </li>
            ))}
          </ul>
        </div>
      )}
      {trace.counters && (
        <p className="m-0 mt-4 text-[12px] text-mute">
          Heal {trace.counters.heal} · security {trace.counters.security} · review {trace.counters.review} · changes {trace.counters.changes} · Developer rounds {trace.counters.developer} of {trace.counters.developerCap}
        </p>
      )}
      <p className="m-0 mt-3 text-[12px] text-mute">Names, counts, times and costs only: the trace never holds a prompt, a model answer, file contents or a secret.</p>
    </div>
  );
}
