import { useEffect, useMemo, useState } from 'react';
import { useApi } from '../../api';
import type { PreviewSessionInfo } from '../../api/types';
import { Button } from '../../components/Button';
import { Loading } from '../../components/Loading';
import { OutputPanel } from './OutputPanel';
import { buildShowcaseHtml } from './showcase';
import { useWorkspace } from './store';
import type { Current } from './useCurrent';
import { VisualCheck } from './VisualCheck';

const PREVIEW_WIDTHS: ReadonlyArray<{ id: 'desktop' | 'tablet' | 'mobile'; label: string; px: number }> = [
  { id: 'desktop', label: 'Desktop (1280)', px: 1280 },
  { id: 'tablet', label: 'Tablet (768)', px: 768 },
  { id: 'mobile', label: 'Mobile (390)', px: 390 },
];

/**
 * Authenticated same-origin preview of the app running inside the run's sandbox at three widths,
 * with automatic fallback to the static HTML showcase, Visual Check screenshots, or Console/Output runner.
 */
export function PreviewPanel({ cur }: { cur: Current }) {
  const api = useApi();
  const ws = useWorkspace();
  const runId = cur.runId ?? undefined;
  const finished = cur.view?.status === 'done' || cur.view?.status === 'failed';
  const [widthId, setWidthId] = useState<'desktop' | 'tablet' | 'mobile'>('desktop');
  const [session, setSession] = useState<{ runId: string; info: PreviewSessionInfo } | null>(null);
  const [err, setErr] = useState<{ runId: string; msg: string } | null>(null);
  const [attempt, setAttempt] = useState(0);

  const canAutoLaunch = !!runId && !finished && !!api.runs.startPreviewSession;
  const [manualRun, setManualRun] = useState<{ runId: string; seq: number } | null>(null);
  const manualWanted = !!runId && finished && !!api.runs.startPreviewSession && manualRun?.runId === runId;
  const activeSession = session && session.runId === runId ? session.info : null;
  const activeErr = err && err.runId === runId ? err.msg : null;
  const widthPx = PREVIEW_WIDTHS.find((w) => w.id === widthId)?.px ?? 1280;
  const shouldRun = canAutoLaunch || manualWanted;

  const showcase = useMemo(() => buildShowcaseHtml(cur.files), [cur.files]);
  const shots = cur.view?.visual?.shots ?? [];
  const showFallback = !!runId && !activeSession && (!shouldRun || !!activeErr);

  useEffect(() => {
    if (!shouldRun || !runId || !api.runs.startPreviewSession) return;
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
  }, [api, shouldRun, runId, attempt, manualRun?.seq]);

  const stopPreview = () => {
    if (!runId) return;
    setManualRun(null);
    setSession((s) => (s?.runId === runId ? null : s));
    setErr((e) => (e?.runId === runId ? null : e));
    api.runs.stopPreviewSession?.(runId).catch(() => {});
  };

  const modeBadge = (shouldRun && !activeErr) || activeSession
    ? null
    : showcase.html
      ? `Static showcase (${showcase.entry}) · ${finished ? 'sandbox closed' : 'local preview'}`
      : shots.length > 0
        ? `Visual check (${shots.length} viewports) · ${finished ? 'sandbox closed' : 'local preview'}`
        : `Output runner · ${finished ? 'sandbox closed' : 'local preview'}`;

  return (
    <div role="tabpanel" aria-labelledby="tab-preview" className="flex min-h-0 flex-1 flex-col">
      <div className="flex shrink-0 flex-wrap items-center gap-2 border-b border-line px-3 py-1.5 text-[12px] text-mute">
        <span>Sandbox preview (authenticated proxy, no host port).</span>
        {modeBadge && (
          <span className="rounded-[6px] border border-line bg-graphite px-2 py-0.5 text-[11px] text-bone">
            {modeBadge}
          </span>
        )}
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
        {runId && (
          <Button
            size="sm"
            variant="ghost"
            onClick={() => { ws.setTermTab('output'); ws.setTerminal('open'); }}
          >
            Output console
          </Button>
        )}
        {runId && finished && !manualWanted && !activeSession && api.runs.startPreviewSession && (
          <Button
            size="sm"
            variant="primary"
            onClick={() => { setErr(null); setManualRun((m) => ({ runId, seq: (m?.seq ?? 0) + 1 })); }}
          >
            Start preview
          </Button>
        )}
        {activeSession?.windowUrl && (
          <Button
            size="sm"
            variant="primary"
            onClick={() => window.open(activeSession.windowUrl, '_blank', 'noopener,noreferrer')}
          >
            Open in browser
          </Button>
        )}
        {activeSession && api.runs.stopPreviewSession && (
          <Button size="sm" variant="ghost" onClick={stopPreview}>Stop preview</Button>
        )}
        {activeErr && (canAutoLaunch || manualWanted) && (
          <Button
            size="sm"
            onClick={() => {
              setErr(null);
              if (finished && runId) setManualRun((m) => ({ runId, seq: (m?.seq ?? 0) + 1 }));
              else setAttempt((n) => n + 1);
            }}
          >
            Retry
          </Button>
        )}
      </div>

      {!runId && (
        <p className="m-auto p-6 text-center text-sm text-mute">Start a run to preview its sandbox web server.</p>
      )}

      {shouldRun && !activeSession && !activeErr && (
        <div className="m-auto p-6">
          <Loading label="Starting sandbox preview" />
        </div>
      )}

      {shouldRun && activeErr && (
        <p role="alert" className="shrink-0 border-b border-line bg-graphite/60 px-3 py-2 text-center text-xs text-bone">{activeErr}</p>
      )}

      {activeSession && (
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

      {showFallback && showcase.html && (
        <div className="flex min-h-0 flex-1 justify-center overflow-auto bg-graphite/40 p-3">
          <iframe
            key={`${runId ?? 'none'}:${showcase.entry}`}
            data-testid="site-showcase-frame"
            title="Static showcase preview"
            sandbox="allow-scripts"
            srcDoc={showcase.html}
            style={{ width: `${widthPx}px`, maxWidth: '100%' }}
            className="h-full min-h-[260px] shrink-0 rounded-[8px] border border-line bg-ink"
          />
        </div>
      )}

      {showFallback && !showcase.html && shots.length > 0 && cur.view && (
        <div className="min-h-0 flex-1 overflow-auto p-3" data-testid="site-visual-fallback">
          <p className="m-0 mb-2 text-[12px] text-mute">
            No static <code className="font-mono text-bone">index.html</code> entrypoint found in this run. Showing Visual Check screenshots; click <strong className="text-bone">Output console</strong> above to run commands.
          </p>
          <VisualCheck view={cur.view} />
        </div>
      )}

      {showFallback && !showcase.html && shots.length === 0 && (
        <div className="flex min-h-0 flex-1 flex-col" data-testid="site-output-fallback">
          <OutputPanel view={cur.view} files={cur.files} />
        </div>
      )}
    </div>
  );
}
