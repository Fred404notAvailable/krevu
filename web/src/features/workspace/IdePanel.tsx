import { useEffect, useState } from 'react';
import { useApi } from '../../api';
import type { IdeSessionInfo } from '../../api/types';
import { Button } from '../../components/Button';
import { Loading } from '../../components/Loading';
import type { Current } from './useCurrent';

/**
 * Proxied VS Code server running inside the current run's isolated sandbox.
 * Same-origin iframe authenticated with a per-run session token; never mounts host files.
 */
export function IdePanel({ cur }: { cur: Current }) {
  const api = useApi();
  const runId = cur.runId ?? undefined;
  const finished = cur.view?.status === 'done' || cur.view?.status === 'failed';
  const [session, setSession] = useState<{ runId: string; info: IdeSessionInfo } | null>(null);
  const [err, setErr] = useState<{ runId: string; msg: string } | null>(null);
  const [attempt, setAttempt] = useState(0);

  const canLaunch = !!runId && !finished && !!api.runs.startIdeSession;
  const activeSession = session && session.runId === runId ? session.info : null;
  const activeErr = err && err.runId === runId ? err.msg : null;

  useEffect(() => {
    if (!canLaunch || !runId || !api.runs.startIdeSession) return;
    let alive = true;
    api.runs.startIdeSession(runId)
      .then((info) => {
        if (!alive) return;
        setErr(null);
        setSession({ runId, info });
      })
      .catch((e: unknown) => {
        if (!alive) return;
        const msg = e instanceof Error ? e.message : 'Could not start the sandboxed IDE.';
        setErr({ runId, msg });
      });
    return () => { alive = false; };
  }, [api, canLaunch, runId, attempt]);

  return (
    <div role="tabpanel" aria-labelledby="tab-ide" className="flex min-h-0 flex-1 flex-col">
      <div className="flex shrink-0 items-center justify-between border-b border-line px-3 py-1.5 text-[12px] text-mute">
        <span>VS Code, running in the sandbox. Edits the sandbox copy.</span>
        {activeErr && canLaunch && (
          <Button size="sm" onClick={() => { setErr(null); setAttempt((n) => n + 1); }}>Retry</Button>
        )}
      </div>

      {!runId && (
        <p className="m-auto p-6 text-center text-sm text-mute">Start a run to open VS Code inside its sandbox.</p>
      )}

      {runId && finished && (
        <p className="m-auto p-6 text-center text-sm text-mute">This run has ended and its sandbox container was removed.</p>
      )}

      {runId && !finished && !api.runs.startIdeSession && (
        <p className="m-auto p-6 text-center text-sm text-mute">The sandboxed VS Code server runs with the real API and Docker.</p>
      )}

      {canLaunch && !activeSession && !activeErr && (
        <div className="m-auto p-6">
          <Loading label="Starting sandboxed VS Code" />
        </div>
      )}

      {canLaunch && activeErr && (
        <p role="alert" className="m-auto max-w-md p-6 text-center text-sm text-bone">{activeErr}</p>
      )}

      {canLaunch && activeSession && (
        <iframe
          key={`${runId}:${activeSession.sessionToken}`}
          data-testid="workspace-ide-frame"
          title="Sandboxed VS Code IDE"
          src={activeSession.url}
          className="min-h-0 w-full flex-1 border-0 bg-ink"
        />
      )}
    </div>
  );
}
