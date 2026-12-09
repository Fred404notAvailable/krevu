import { useEffect, useId, useMemo, useState, type FormEvent } from 'react';
import { useApi, type PreviewSessionInfo, type RunExecResult } from '../../api';
import { Button } from '../../components/Button';
import { StatusDot } from '../../particles/ParticleSurface';
import type { RunView } from '../runs/runView';
import { buildShowcaseHtml, type ShowcaseFile } from './showcase';
import { VisualCheck } from './VisualCheck';

interface ConsoleEntry {
  id: number;
  level: 'log' | 'info' | 'warn' | 'error';
  text: string;
}

const WIDTHS: ReadonlyArray<{ id: 'full' | 'tablet' | 'mobile'; label: string; width: string }> = [
  { id: 'full', label: 'Full', width: '100%' },
  { id: 'tablet', label: '768 px', width: '768px' },
  { id: 'mobile', label: '390 px', width: '390px' },
];

/**
 * Console Output showcase: renders the generated web output + browser console logs,
 * displays Visual Check screenshots, and lets the user run/re-run sandbox commands.
 */
export function OutputPanel({ view, files }: { view: RunView | null; files: ReadonlyArray<ShowcaseFile> }) {
  const api = useApi();
  const token = useId();
  const runId = view?.runId ?? null;
  const finished = view?.status === 'done' || view?.status === 'failed';
  const showcase = useMemo(() => buildShowcaseHtml(files, token), [files, token]);
  const hasShots = (view?.visual?.shots.length ?? 0) > 0;
  const canExec = !!runId && !finished && !!api.runs.exec;
  const canLive = !!runId && !finished && !!api.runs.startPreviewSession;

  const [mode, setMode] = useState<'preview' | 'console' | 'visuals'>('preview');
  const [liveMode, setLiveMode] = useState(false);
  const [liveSession, setLiveSession] = useState<{ runId: string; info: PreviewSessionInfo } | null>(null);
  const [liveErr, setLiveErr] = useState<string | null>(null);
  const [widthId, setWidthId] = useState<'full' | 'tablet' | 'mobile'>('full');
  const [reloadKey, setReloadKey] = useState(0);
  const [logs, setLogs] = useState<ConsoleEntry[]>([]);
  const [cmdInput, setCmdInput] = useState('');
  const [running, setRunning] = useState(false);
  const [execErr, setExecErr] = useState<string | null>(null);
  const [lastExec, setLastExec] = useState<RunExecResult | null>(null);

  const activeMode = mode === 'visuals' && !hasShots ? (showcase.html ? 'preview' : 'console') : mode;
  const widthCss = WIDTHS.find((w) => w.id === widthId)?.width ?? '100%';

  useEffect(() => {
    const onMsg = (ev: MessageEvent) => {
      const d = ev.data as { source?: string; token?: string; level?: ConsoleEntry['level']; text?: string } | null;
      if (!d || d.source !== 'krevu-showcase' || d.token !== token || typeof d.text !== 'string') return;
      const lvl = d.level && ['log', 'info', 'warn', 'error'].includes(d.level) ? d.level : 'log';
      setLogs((prev) => [...prev.slice(-99), { id: prev.length + 1, level: lvl, text: d.text! }]);
    };
    window.addEventListener('message', onMsg);
    return () => window.removeEventListener('message', onMsg);
  }, [token]);

  useEffect(() => {
    if (!liveMode || !canLive || !runId || !api.runs.startPreviewSession) return;
    let alive = true;
    api.runs.startPreviewSession(runId)
      .then((info) => {
        if (!alive) return;
        setLiveErr(null);
        setLiveSession({ runId, info });
      })
      .catch((e: unknown) => {
        if (!alive) return;
        setLiveErr(e instanceof Error ? e.message : 'Live preview server did not start.');
      });
    return () => { alive = false; };
  }, [api, canLive, liveMode, runId]);

  const execute = async (action: 'test' | 'check' | 'custom', command?: string) => {
    if (!runId || !api.runs.exec || running) return;
    setRunning(true);
    setExecErr(null);
    try {
      const res = await api.runs.exec(runId, { action, command });
      setLastExec(res);
      setMode('console');
    } catch (e: unknown) {
      setExecErr(e instanceof Error ? e.message : 'Command failed.');
      setMode('console');
    } finally {
      setRunning(false);
    }
  };

  const onCustomSubmit = (e: FormEvent) => {
    e.preventDefault();
    const cmd = cmdInput.trim();
    if (!cmd) return;
    void execute('custom', cmd);
  };

  return (
    <div className="flex min-h-0 flex-1 flex-col" data-testid="console-output-panel">
      <div className="flex shrink-0 flex-wrap items-center gap-2 border-b border-line px-3 py-1.5">
        <div role="group" aria-label="Output view" className="flex items-center gap-1">
          <button
            type="button"
            aria-pressed={activeMode === 'preview'}
            onClick={() => setMode('preview')}
            className={`h-7 rounded-[7px] px-2.5 text-[12px] ${activeMode === 'preview' ? 'bg-graphite text-bone' : 'text-mute hover:text-bone'}`}
          >
            Showcase
          </button>
          <button
            type="button"
            aria-pressed={activeMode === 'console'}
            onClick={() => setMode('console')}
            className={`h-7 rounded-[7px] px-2.5 text-[12px] ${activeMode === 'console' ? 'bg-graphite text-bone' : 'text-mute hover:text-bone'}`}
          >
            Console{logs.length ? ` (${logs.length})` : ''}
          </button>
          {hasShots && (
            <button
              type="button"
              aria-pressed={activeMode === 'visuals'}
              onClick={() => setMode('visuals')}
              className={`h-7 rounded-[7px] px-2.5 text-[12px] ${activeMode === 'visuals' ? 'bg-graphite text-bone' : 'text-mute hover:text-bone'}`}
            >
              Screenshots ({view?.visual?.shots.length})
            </button>
          )}
        </div>

        {activeMode === 'preview' && (
          <div className="flex items-center gap-1">
            {WIDTHS.map((w) => (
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
            {canLive && (
              <button
                type="button"
                aria-pressed={liveMode}
                onClick={() => setLiveMode((v) => !v)}
                className={`h-7 rounded-[7px] px-2 text-[11px] ${liveMode ? 'bg-bone text-ink' : 'text-mute hover:text-bone'}`}
              >
                Live server
              </button>
            )}
            <Button size="sm" onClick={() => { setLogs([]); setReloadKey((k) => k + 1); }}>Reload</Button>
          </div>
        )}

        <div className="ml-auto flex flex-wrap items-center gap-1.5">
          {canExec && (
            <>
              <Button size="sm" variant="primary" disabled={running} onClick={() => void execute('test')}>
                {running ? 'Running…' : lastExec ? 'Re-run tests' : 'Run tests'}
              </Button>
              <Button size="sm" disabled={running} onClick={() => void execute('check')}>
                Run check
              </Button>
              <form onSubmit={onCustomSubmit} className="flex items-center gap-1">
                <input
                  type="text"
                  value={cmdInput}
                  onChange={(e) => setCmdInput(e.target.value)}
                  placeholder="Run command…"
                  aria-label="Sandbox command"
                  className="h-7 w-40 rounded-[7px] bg-graphite px-2 font-mono text-[11.5px] text-bone placeholder:text-mute"
                />
                <Button size="sm" type="submit" disabled={running || !cmdInput.trim()}>Run</Button>
              </form>
            </>
          )}
          {!canExec && runId && finished && (
            <span className="text-[11px] text-mute">Run ended · static showcase active</span>
          )}
        </div>
      </div>

      {activeMode === 'preview' && (
        <div className="flex min-h-0 flex-1 flex-col">
          {liveMode && canLive ? (
            liveErr ? (
              <p role="alert" className="m-auto p-4 text-sm text-fail">{liveErr}</p>
            ) : liveSession && liveSession.runId === runId ? (
              <div className="flex min-h-0 flex-1 justify-center overflow-auto bg-graphite/40 p-2">
                <iframe
                  key={`live:${runId}:${reloadKey}`}
                  data-testid="console-live-frame"
                  title="Live sandbox output"
                  src={liveSession.info.url}
                  style={{ width: widthCss, maxWidth: '100%' }}
                  className="h-full shrink-0 rounded-[8px] border border-line bg-ink"
                />
              </div>
            ) : (
              <p className="m-auto p-4 text-sm text-mute">Starting live sandbox preview…</p>
            )
          ) : showcase.html ? (
            <>
              <div className="flex min-h-0 flex-1 justify-center overflow-auto bg-graphite/40 p-2">
                <iframe
                  key={`srcdoc:${showcase.entry}:${reloadKey}`}
                  data-testid="console-showcase-frame"
                  title="Console output showcase"
                  sandbox="allow-scripts"
                  srcDoc={showcase.html}
                  style={{ width: widthCss, maxWidth: '100%' }}
                  className="h-full min-h-[140px] shrink-0 rounded-[8px] border border-line bg-white"
                />
              </div>
              {logs.length > 0 && (
                <div className="max-h-24 shrink-0 overflow-y-auto border-t border-line bg-ink px-3 py-1.5 font-mono text-[11.5px]">
                  {logs.map((l) => (
                    <p key={l.id} className={`m-0 whitespace-pre-wrap ${l.level === 'error' ? 'text-fail' : l.level === 'warn' ? 'text-caution' : 'text-mute'}`}>
                      [{l.level}] {l.text}
                    </p>
                  ))}
                </div>
              )}
            </>
          ) : (
            <div className="m-auto max-w-md p-6 text-center text-sm text-mute">
              <p className="m-0">No HTML entrypoint (`index.html`) found in workspace files yet.</p>
              <p className="m-0 mt-1">Switch to <strong className="text-bone">Console</strong> or use <strong className="text-bone">Run tests</strong> above to inspect command output.</p>
            </div>
          )}
        </div>
      )}

      {activeMode === 'console' && (
        <div className="min-h-0 flex-1 overflow-y-auto px-4 py-3 font-mono text-[12.5px] leading-[19px]">
          {execErr && <p role="alert" className="m-0 mb-2 text-fail">{execErr}</p>}
          {lastExec ? (
            <div className="mb-3 rounded-[10px] bg-graphite p-3" data-testid="console-exec-result">
              <div className="flex items-center gap-2 text-[12px]">
                <StatusDot tone={lastExec.ok ? 'pass' : 'fail'} />
                <span className="text-bone">$ {lastExec.command}</span>
                <span className="ml-auto text-mute">
                  exit {lastExec.exitCode} · {lastExec.durationMs} ms{lastExec.timedOut ? ' · timed out' : ''}
                </span>
              </div>
              {lastExec.stdout && <pre className="m-0 mt-2 whitespace-pre-wrap text-bone">{lastExec.stdout}</pre>}
              {lastExec.stderr && <pre className="m-0 mt-2 whitespace-pre-wrap text-fail">{lastExec.stderr}</pre>}
            </div>
          ) : (
            <p className="m-0 text-mute">
              {canExec ? 'Use Run tests, Run check, or enter a sandbox command above.' : 'Run output and captured console logs appear here.'}
            </p>
          )}
          {logs.length > 0 && (
            <div className="mt-2 border-t border-line pt-2">
              <p className="m-0 mb-1 text-[11px] uppercase text-mute">Showcase browser console</p>
              {logs.map((l) => (
                <p key={l.id} className={`m-0 whitespace-pre-wrap ${l.level === 'error' ? 'text-fail' : 'text-mute'}`}>
                  [{l.level}] {l.text}
                </p>
              ))}
            </div>
          )}
        </div>
      )}

      {activeMode === 'visuals' && view && (
        <div className="min-h-0 flex-1 overflow-y-auto px-4 py-2">
          <VisualCheck view={view} />
        </div>
      )}
    </div>
  );
}
