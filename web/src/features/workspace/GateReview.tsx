import type { AcceptanceResult, ReviewComment, RunCounters, SecurityFinding } from '../../api/generated/contracts';
import type { RunView } from '../runs/runView';

const SEVERITY_TONE: Record<string, string> = {
  critical: 'text-fail', high: 'text-fail', medium: 'text-caution', low: 'text-mute', info: 'text-mute',
};

/** The critical findings that keep Approve disabled: open, in a kept file (or none), not acknowledged. */
export function blockingFindings(findings: SecurityFinding[] | null, kept: string[] | undefined, acked: string[]): SecurityFinding[] {
  return (findings ?? []).filter((f) => f.severity === 'critical' && (f.state ?? 'open') === 'open'
    && (!kept || !f.file || kept.includes(f.file)) && !acked.includes(f.id));
}

const where = (f: { file?: string; line?: number }) => (f.file ? `${f.file}${f.line ? `:${f.line}` : ''}` : '');

/** The Security agent's findings with severity and state; open critical ones can be acknowledged one by one. */
export function SecurityFindings({ view, acked, onAck }: { view: RunView; acked?: string[]; onAck?: (id: string, on: boolean) => void }) {
  const findings = view.findings;
  const scan = view.scan;
  if (findings === null) return null;
  return (
    <section aria-label="Security findings" className="mt-2" data-testid="security-findings">
      <p className="m-0 text-[12px] font-semibold text-bone">
        Security: {findings.filter((f) => (f.state ?? 'open') === 'open').length ? `${findings.filter((f) => (f.state ?? 'open') === 'open').length} open` : 'nothing open'}
        {findings.some((f) => f.state === 'fixed') && ` · ${findings.filter((f) => f.state === 'fixed').length} fixed`}
      </p>
      {!!scan?.notRun.length && (
        <p className="m-0 text-[12px] text-caution" role="note">Not run: {scan.notRun.map((n) => `${n.scanner} (${n.reason})`).join('; ')}. A scanner that did not run is not a clean result.</p>
      )}
      {findings.length > 0 && (
        <ul className="m-0 mt-1 list-none space-y-1 p-0">
          {findings.map((f) => {
            const state = f.state ?? 'open';
            const canAck = onAck && f.severity === 'critical' && state === 'open';
            return (
              <li key={f.id} data-finding={f.id} data-state={state} className="text-[12px]">
                <span className={`font-mono uppercase ${SEVERITY_TONE[f.severity] ?? 'text-mute'}`}>{f.severity}</span>{' '}
                <span className="text-mute">{state}</span>{' '}
                <span className="text-bone">{f.title}</span>{' '}
                {where(f) && <span className="font-mono text-mute">{where(f)}</span>}
                {f.fixHint && state !== 'fixed' && <span className="block text-mute">Fix: {f.fixHint}</span>}
                {canAck && (
                  <label className="mt-0.5 flex items-center gap-1.5 text-caution">
                    <input type="checkbox" checked={acked?.includes(f.id) ?? false} onChange={(e) => onAck(f.id, e.target.checked)} aria-label={`Acknowledge ${f.title}`} />
                    I have read this and accept the risk
                  </label>
                )}
              </li>
            );
          })}
        </ul>
      )}
    </section>
  );
}

/** The Review agent's verdict: each acceptance check with the line that shows it, and the comments. */
export function ReviewVerdict({ view, onCite }: { view: RunView; onCite?: (file: string) => void }) {
  const v = view.verdict;
  if (!v) return null;
  const cite = (x: AcceptanceResult | ReviewComment) => x.file && (
    onCite ? <button type="button" className="rounded font-mono text-mute underline underline-offset-4" onClick={() => onCite(x.file!)}>{where(x)}</button>
      : <span className="font-mono text-mute">{where(x)}</span>);
  return (
    <section aria-label="Review verdict" className="mt-2" data-testid="review-verdict">
      <p className="m-0 text-[12px] text-bone">
        <span className={v.verdict === 'approve' ? 'text-pass' : 'text-caution'}>{v.verdict === 'approve' ? 'Review approves' : 'Review asks for changes'}</span>: {v.summary}
      </p>
      {!!v.acceptance?.length && (
        <ul className="m-0 mt-1 list-none space-y-0.5 p-0" aria-label="Acceptance checks">
          {v.acceptance.map((a, i) => (
            <li key={i} data-status={a.status} className="text-[12px]">
              <span className={a.status === 'met' ? 'text-pass' : a.status === 'not_met' ? 'text-fail' : 'text-caution'}>{a.status === 'met' ? 'Met' : a.status === 'not_met' ? 'Not met' : 'Unclear'}</span>{' '}
              <span className="text-bone">{a.check}</span> {cite(a)}
              {a.note && <span className="block text-mute">{a.note}</span>}
            </li>
          ))}
        </ul>
      )}
      {v.comments.length > 0 && (
        <ul className="m-0 mt-1 list-disc pl-4" aria-label="Review comments">
          {v.comments.map((c, i) => <li key={i} className="text-[12px]">{c.severity && <span className="font-mono text-mute">{c.severity} </span>}{c.text} {cite(c)}</li>)}
        </ul>
      )}
    </section>
  );
}

/** The four loop counters and the Developer rounds used. */
export function Counters({ counters }: { counters?: RunCounters }) {
  if (!counters) return null;
  return (
    <p className="m-0 mt-1 text-[12px] text-mute" data-testid="run-counters">
      Heal attempts {counters.heal} · security rounds {counters.security} · review rounds {counters.review} · changes asked {counters.changes} · Developer rounds {counters.developer} of {counters.developerCap}
    </p>
  );
}
