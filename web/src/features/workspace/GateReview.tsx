import type { AcceptanceResult, ReviewComment, RunCounters } from '../../api/generated/contracts';
import type { RunView } from '../runs/runView';
import { ackReasonProblem, mergeCommand, REBUILD_SCAN_COMMAND, SCAN_DB_MAX_AGE_DAYS, scanDbAgeDays, scanDbIsOld, type AckDraft } from './gateRules';

const SEVERITY_TONE: Record<string, string> = {
  critical: 'text-fail', high: 'text-fail', medium: 'text-caution', low: 'text-mute', info: 'text-mute',
};

const where = (f: { file?: string; line?: number }) => (f.file ? `${f.file}${f.line ? `:${f.line}` : ''}` : '');

/** The scan's vulnerability database: its age, and a warning (not a block) with the rebuild command once it is over 30 days old. */
export function ScanDbAge({ osvDbDate, now }: { osvDbDate?: string; now?: Date }) {
  const age = scanDbAgeDays(osvDbDate, now);
  if (age === null) return null;
  if (!scanDbIsOld(osvDbDate, now)) {
    return <p className="m-0 text-[12px] text-mute" data-testid="scan-db-age">Vulnerability database: {age} day{age === 1 ? '' : 's'} old ({osvDbDate!.slice(0, 10)}).</p>;
  }
  return (
    <div className="m-0 mt-1 rounded-[8px] border border-caution/40 px-2 py-1 text-[12px] text-caution" role="note" data-testid="scan-db-old">
      <p className="m-0">The vulnerability database is {age} days old ({osvDbDate!.slice(0, 10)}), over {SCAN_DB_MAX_AGE_DAYS} days: newer advisories are missing. This does not block Approve. Rebuild the scan image:</p>
      <code className="mt-0.5 block font-mono text-bone">{REBUILD_SCAN_COMMAND}</code>
    </div>
  );
}

/** The Security agent's findings with severity and state; open critical ones can be acknowledged one by one, each with a reason. */
export function SecurityFindings({ view, acked, onAck, now }: {
  view: RunView; acked?: AckDraft; onAck?: (id: string, reason: string | null) => void; now?: Date;
}) {
  const findings = view.findings;
  const scan = view.scan;
  if (findings === null) return null;
  return (
    <section aria-label="Security findings" className="mt-2" data-testid="security-findings">
      <p className="m-0 text-[12px] font-semibold text-bone">
        Security: {findings.filter((f) => (f.state ?? 'open') === 'open').length ? `${findings.filter((f) => (f.state ?? 'open') === 'open').length} open` : 'nothing open'}
        {findings.some((f) => f.state === 'fixed') && ` · ${findings.filter((f) => f.state === 'fixed').length} fixed`}
      </p>
      {onAck && <ScanDbAge osvDbDate={scan?.osvDbDate} now={now} />}
      {!!scan?.notRun.length && (
        <p className="m-0 text-[12px] text-caution" role="note">Not run: {scan.notRun.map((n) => `${n.scanner} (${n.reason})`).join('; ')}. A scanner that did not run is not a clean result.</p>
      )}
      {findings.length > 0 && (
        <ul className="m-0 mt-1 list-none space-y-1 p-0">
          {findings.map((f) => {
            const state = f.state ?? 'open';
            const canAck = onAck && f.severity === 'critical' && state === 'open';
            const reason = acked?.[f.id];
            const problem = reason === undefined ? undefined : ackReasonProblem(reason);
            return (
              <li key={f.id} data-finding={f.id} data-state={state} className="text-[12px]">
                <span className={`font-mono uppercase ${SEVERITY_TONE[f.severity] ?? 'text-mute'}`}>{f.severity}</span>{' '}
                <span className="text-mute">{state}</span>{' '}
                <span className="text-bone">{f.title}</span>{' '}
                {where(f) && <span className="font-mono text-mute">{where(f)}</span>}
                {f.fixHint && state !== 'fixed' && <span className="block text-mute">Fix: {f.fixHint}</span>}
                {canAck && (
                  <>
                    <label className="mt-0.5 flex items-center gap-1.5 text-caution">
                      <input type="checkbox" checked={reason !== undefined} onChange={(e) => onAck(f.id, e.target.checked ? '' : null)} aria-label={`Acknowledge ${f.title}`} />
                      I have read this and accept the risk
                    </label>
                    {reason !== undefined && (
                      <label className="mt-1 block text-mute">
                        Why (one line, 3 to 200 characters)
                        <input type="text" value={reason} maxLength={200} onChange={(e) => onAck(f.id, e.target.value.replace(/[\r\n]+/g, ' '))}
                          aria-label={`Why you accept ${f.title}`} aria-invalid={!!problem} placeholder="For example: the command is a fixed string; no input reaches it."
                          className="mt-0.5 block w-full rounded-[6px] border border-line bg-ink px-2 py-1 text-[12px] text-bone" />
                        {problem && <span className="block text-caution" role="status">{problem}</span>}
                      </label>
                    )}
                  </>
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

/** The finished card's commit line, and the command the person runs to take the changes (Krevu never merges). */
export function CommitResult({ commit }: { commit: NonNullable<RunView['commit']> }) {
  return (
    <p className="m-0 mt-3 text-[13px]" data-testid="commit-result">
      {commit.created === false ? 'Already committed' : 'Committed'} <span className="font-mono">{commit.sha.slice(0, 7)}</span> to <span className="font-mono">{commit.branch}</span>
      {commit.initialized ? ' in the new repository' : ''}.
      {!commit.initialized && (
        <span className="mt-1 block" data-testid="merge-command">
          Your branch and working tree are unchanged. To take the changes, run{' '}
          <code className="font-mono text-bone">{commit.merge ?? mergeCommand(commit.branch)}</code> in your project.
        </span>
      )}
    </p>
  );
}
