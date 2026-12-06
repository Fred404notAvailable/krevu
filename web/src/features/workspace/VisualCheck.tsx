import { useEffect, useState } from 'react';
import { useApi } from '../../api';
import type { VisualFacts, VisualShot } from '../../api/generated/contracts';
import { Button } from '../../components/Button';
import { Dialog } from '../../components/Dialog';
import type { RunView } from '../runs/runView';

type Shown = { width: number; url: string | null; failed?: boolean };

/** Each shot as an object URL fetched with the web app's header (the endpoint serves only this run's files). */
function useShots(runId: string, shots: VisualShot[]): Shown[] {
  const { runs } = useApi();
  const [shown, setShown] = useState<Record<string, Shown>>({});
  const key = shots.map((s) => s.fileId).join(',');
  useEffect(() => {
    let live = true;
    const made: string[] = [];
    for (const s of shots) {
      runs.file(runId, s.fileId).then(
        (url) => {
          if (url.startsWith('blob:')) made.push(url);
          if (live) setShown((x) => ({ ...x, [s.fileId]: { width: s.width, url } }));
          else if (url.startsWith('blob:')) URL.revokeObjectURL(url);
        },
        () => { if (live) setShown((x) => ({ ...x, [s.fileId]: { width: s.width, url: null, failed: true } })); },
      );
    }
    return () => { live = false; made.forEach((u) => URL.revokeObjectURL(u)); };
    // The shots are the same while their IDs are.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [runs, runId, key]);
  return shots.map((s) => shown[s.fileId] ?? { width: s.width, url: null });
}

/** The automatic facts, each passing or failing. Images without alt text are shown, never a failure. */
function factRows(f: VisualFacts): { label: string; ok: boolean | null; detail?: string }[] {
  return [
    { label: 'The page loads', ok: f.status > 0 && f.status < 400, detail: f.status ? `HTTP ${f.status}` : 'no answer' },
    { label: 'Something is visible', ok: !f.blank },
    { label: 'No sideways scroll at 390 px', ok: !f.horizontalScroll390 },
    { label: 'No console errors', ok: f.consoleErrors.length === 0, detail: f.consoleErrors.length ? `${f.consoleErrors.length}` : undefined },
    { label: 'No failed requests', ok: f.failedRequests.length === 0, detail: f.failedRequests.length ? `${f.failedRequests.length}` : undefined },
    { label: 'Images with alt text', ok: null, detail: f.missingAlt.length ? `${f.missingAlt.length} without` : 'all' },
  ];
}

/** Gate 2's Visual check: three screenshots, the automatic facts, the open issues, and the model's advisory notes. */
export function VisualCheck({ view }: { view: RunView }) {
  const v = view.visual;
  const [big, setBig] = useState<Shown | null>(null);
  const shots = useShots(view.runId, v?.shots ?? []);
  if (!v) return null;
  return (
    <section aria-labelledby="visual-title" className="mt-2 rounded-[10px] bg-ink px-3 py-2" data-testid="visual-check">
      <h4 id="visual-title" className="m-0 font-mono text-[11px] uppercase text-mute">Visual check{v.round > 0 ? ` · round ${v.round + 1}` : ''}</h4>
      {v.running && <p className="m-0 mt-1 text-[12px] text-mute" role="status">Looking at the page...</p>}
      {v.skipped && <p className="m-0 mt-1 text-[12px] text-mute" data-testid="visual-skipped">Skipped: {v.skipped}</p>}
      {shots.length > 0 && (
        <ul className="m-0 mt-2 grid list-none grid-cols-3 items-start gap-2 p-0" aria-label="Screenshots">
          {shots.map((s) => (
            <li key={s.width} className="min-w-0">
              <button type="button" className="block w-full overflow-hidden rounded-[8px] border border-white/10 bg-graphite text-left disabled:cursor-default"
                disabled={!s.url} onClick={() => setBig(s)} aria-label={`Open the ${s.width} px screenshot larger`} data-testid="visual-shot">
                {s.url
                  ? <img src={s.url} alt={`The page at ${s.width} px`} className="block max-h-40 w-full object-cover object-top" />
                  : <span className="block h-20 p-2 text-[11px] text-mute">{s.failed ? 'Could not load' : 'Loading...'}</span>}
              </button>
              <span className="mt-0.5 block text-center font-mono text-[11px] text-mute">{s.width} px</span>
            </li>
          ))}
        </ul>
      )}
      {v.facts && (
        <ul className="m-0 mt-2 list-none space-y-0.5 p-0 text-[12px]" aria-label="Automatic checks" data-testid="visual-facts">
          {factRows(v.facts).map((r) => (
            <li key={r.label} className="flex items-baseline gap-2" data-ok={r.ok === null ? 'info' : String(r.ok)}>
              <span className={`w-9 shrink-0 font-mono text-[11px] ${r.ok === null ? 'text-mute' : r.ok ? 'text-pass' : 'text-fail'}`}>{r.ok === null ? 'info' : r.ok ? 'pass' : 'fail'}</span>
              <span className="text-bone">{r.label}</span>
              {r.detail && <span className="text-mute">{r.detail}</span>}
            </li>
          ))}
        </ul>
      )}
      {v.open.length > 0 && (
        <div className="mt-2 rounded-[8px] border border-fail/40 px-2 py-1 text-[12px] text-fail" role="note" data-testid="visual-open">
          <p className="m-0 font-semibold">Still open after the visual fix rounds:</p>
          <ul className="m-0 list-disc pl-4">{v.open.map((o) => <li key={o} className="break-words">{o}</li>)}</ul>
        </div>
      )}
      {!!v.observations?.length && (
        <div className="mt-2 text-[12px]" data-testid="visual-observations">
          <p className="m-0 text-mute"><span className="rounded border border-white/15 px-1 font-mono text-[10px] uppercase">Advisory</span> The model's look at the screenshots. Not a check, and never a failure.</p>
          <ul className="m-0 mt-1 list-disc pl-4 text-bone">{v.observations.map((o) => <li key={o} className="break-words">{o}</li>)}</ul>
        </div>
      )}
      <Dialog open={!!big} onClose={() => setBig(null)} title={big ? `Screenshot at ${big.width} px` : 'Screenshot'} width="w-[min(1100px,calc(100vw-32px))]">
        {big?.url && (
          <>
            <div className="flex items-center justify-between gap-2">
              <h2 className="m-0 text-[15px] font-semibold">The page at {big.width} px</h2>
              <Button size="sm" onClick={() => setBig(null)}>Close</Button>
            </div>
            <img src={big.url} alt={`The page at ${big.width} px, full size`} className="mx-auto mt-3 block h-auto max-w-full" style={{ width: big.width }} data-testid="visual-shot-large" />
          </>
        )}
      </Dialog>
    </section>
  );
}
