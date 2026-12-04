import type { RunView } from '../runs/runView';
import { Counters, ReviewVerdict, SecurityFindings } from './GateReview';
import { useWorkspace } from './store';

/** The Security tab: every finding with its severity and state, what was scanned, and what could not be. */
export function SecurityPanel({ view }: { view: RunView | null }) {
  if (!view || view.findings === null) {
    return <p className="m-auto p-6 text-center text-sm text-mute">The Security agent scans the change once the tests pass.</p>;
  }
  const scan = view.scan;
  const open = view.findings.filter((f) => (f.state ?? 'open') === 'open');
  return (
    <div role="tabpanel" aria-labelledby="tab-security" className="min-h-0 flex-1 overflow-y-auto p-4" data-testid="security-panel">
      <h3 className="m-0 font-sans text-[15px] font-semibold">Security</h3>
      <p className="m-0 mt-1 text-[13px] text-mute">
        {view.findings.length === 0 ? 'No findings: Semgrep, gitleaks and OSV-Scanner found nothing in the change.' : `${open.length} open, ${view.findings.length - open.length} fixed or acknowledged.`}
        {scan?.scanned !== undefined && ` ${scan.scanned} file${scan.scanned === 1 ? '' : 's'} scanned`}
        {scan && scan.round > 0 && `, after ${scan.round} security round${scan.round === 1 ? '' : 's'}`}.
        {scan?.osvDbDate && ` Vulnerability database from ${scan.osvDbDate.slice(0, 10)}.`}
      </p>
      <SecurityFindings view={view} />
      <p className="m-0 mt-3 text-[12px] text-mute">Critical findings must be acknowledged at Gate 2 before you can approve; high ones are shown but do not block.</p>
    </div>
  );
}

/** The Review tab: the acceptance checklist with the lines that show each check, the comments, and the loop counters. */
export function ReviewPanel({ view }: { view: RunView | null }) {
  const ws = useWorkspace();
  if (!view || !view.verdict) {
    return <p className="m-auto p-6 text-center text-sm text-mute">The Review agent checks the change against the plan after Security.</p>;
  }
  return (
    <div role="tabpanel" aria-labelledby="tab-review" className="min-h-0 flex-1 overflow-y-auto p-4" data-testid="review-panel">
      <h3 className="m-0 font-sans text-[15px] font-semibold">Review{view.verdict.round ? ` (round ${view.verdict.round + 1})` : ''}</h3>
      <ReviewVerdict view={view} onCite={(f) => ws.openFile(f, 'diff')} />
      <Counters counters={view.counters ?? undefined} />
      {view.commit && (
        <p className="m-0 mt-3 text-[13px]" data-testid="review-commit">
          Committed <span className="font-mono">{view.commit.sha.slice(0, 7)}</span> to <span className="font-mono">{view.commit.branch}</span>
          {view.commit.merge && <>: <code className="font-mono">{view.commit.merge}</code></>}
        </p>
      )}
    </div>
  );
}
