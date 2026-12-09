import { useEffect, useState } from 'react';
import { useApi } from '../../api';
import type { PreviewSessionInfo } from '../../api/types';
import { Button } from '../../components/Button';
import { Loading } from '../../components/Loading';
import type { Current } from './useCurrent';

const PREVIEW_WIDTHS: ReadonlyArray<{ id: 'desktop' | 'tablet' | 'mobile'; label: string; px: number }> = [
  { id: 'desktop', label: 'Desktop (1280)', px: 1280 },
  { id: 'tablet', label: 'Tablet (768)', px: 768 },
  { id: 'mobile', label: 'Mobile (390)', px: 390 },
];

/**
 * Authenticated same-origin preview of the app running inside the run's sandbox at three widths.
 */
export function PreviewPanel({ cur }: { cur: Current }) {
  const api = useApi();
  const runId = cur.runId ?? undefined;
  const finished = cur.view?.status === 'done' || cur.view?.status === 'failed';
  const [widthId, setWidthId] = useState<'desktop' | 'tablet' | 'mobile'>('desktop');
  const [session, setSession] = useState<{ runId: string; info: PreviewSessionInfo } | null>(null);
  const [err, setErr] = useState<{ runId: string; msg: string } | null>(null);
  const [attempt, setAttempt] = useState(0);

  const canLaunch = !!runId && !finished && !!api.runs.startPreviewSession;
  const activeSession = session && session.runId === runId ? session.info : null;
  const activeErr = err && err.runId === runId ? err.msg : null;
  const widthPx = PREVIEW_WIDTHS.find((w) => w.id === widthId)?.px ?? 1280;

  useEffect(() => {
    if (!canLaunch || !runId || !api.runs.startPreviewSession) return;
    let alive = true;
    api.runs.startPreviewSession(runId)
      .then((info) => {
        if (!alive) return;
        setErr(null);
        setSession({ runId, info });
      })
      .catch((e: unknown) => {
        if (!alive) return;
        setErr({ runId, msg: e instanceof Error ? e.message : 'Preview server did not start.' });
      });
    return () => { alive = false; };
  }, [api, canLaunch, runId, attempt]);

  return (
    <div role="tabpanel" aria-labelledby="tab-preview" className="flex min-h-0 flex-1 flex-col">
      <div className="flex shrink-0 flex-wrap items-center gap-2 border-b border-line px-3 py-1.5 text-[12px] text-mute">
        <span>Sandbox preview (authenticated proxy, no host port).</span>
        <div role="group" aria-label="Preview width" className="ml-auto flex items-center gap-1">
          {PREVIEW_WIDTHS.map((w) => (
            <button
              key={w.id}
              type="button"
              aria-pressed={widthId === w.id}
              onClick={() => setWidthId(w.id)}
              className={`h-7 rounded-[7px] px-2 text-[11px] ${widthId === w.id ? 'bg-graphite text-bone' : 'text-mute hover:text-bone'}`}
            >
              {w.label}
            </button>
          ))}
        </div>
        {activeErr && canLaunch && (
          <Button size="sm" onClick={() => { setErr(null); setAttempt((n) => n + 1); }}>Retry</Button>
        )}
      </div>

      {!runId && (
        <p className="m-auto p-6 text-center text-sm text-mute">Start a run to preview its sandbox web server.</p>
      )}

      {runId && finished && (
        <p className="m-auto p-6 text-center text-sm text-mute">This run has ended and its sandbox preview is closed.</p>
      )}

      {runId && !finished && !api.runs.startPreviewSession && (
        <p className="m-auto p-6 text-center text-sm text-mute">The live sandbox preview serves the running web app with the real API and Docker.</p>
      )}

      {canLaunch && !activeSession && !activeErr && (
        <div className="m-auto p-6">
          <Loading label="Starting sandbox preview" />
        </div>
      )}

      {canLaunch && activeErr && (
        <p role="alert" className="m-auto max-w-md p-6 text-center text-sm text-bone">{activeErr}</p>
      )}

      {canLaunch && activeSession && (
        <div className="flex min-h-0 flex-1 justify-center overflow-auto bg-graphite/40 p-3">
          <iframe
            key={`${runId}:${activeSession.previewToken}`}
            data-testid="sandbox-preview-frame"
            title="Sandboxed app live preview"
            src={activeSession.url}
            style={{ width: `${widthPx}px`, maxWidth: '100%' }}
            className="h-full shrink-0 rounded-[8px] border border-line bg-ink"
          />
        </div>
      )}
    </div>
  );
}
