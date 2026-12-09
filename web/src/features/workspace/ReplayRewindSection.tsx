import { useEffect, useState } from 'react';
import { useApi } from '../../api';
import type { RunEvent } from '../../api/events';
import type { SnapshotSummary } from '../../api/types';
import { Button } from '../../components/Button';
import { toast } from '../../components/toast';
import { when } from '../../lib/format';
import type { Current } from './useCurrent';

function describeEvent(ev: RunEvent): string {
  const p = ev.payload as Record<string, unknown>;
  if (typeof p.message === 'string' && p.message) return p.message;
  if (typeof p.summary === 'string' && p.summary) return p.summary;
  if (typeof p.detail === 'string' && p.detail) return p.detail;
  if (typeof p.path === 'string' && p.path) return p.path;
  if (typeof p.title === 'string' && p.title) return p.title;
  return ev.type;
}

/**
 * Chronological replay of stored run events and sandbox rewind to saved per-step snapshots.
 */
export function ReplayRewindSection({ cur }: { cur: Current }) {
  const { runs } = useApi();
  const runId = cur.runId ?? undefined;
  const events = runId ? runs.events(runId) : [];
  const finished = cur.view?.status === 'done' || cur.view?.status === 'failed';
  const [replayOpen, setReplayOpen] = useState(false);
  const [cursor, setCursor] = useState(0);
  const [playing, setPlaying] = useState(false);
  const [snapsState, setSnapsState] = useState<{ runId: string; list: SnapshotSummary[] } | null>(null);
  const [busyId, setBusyId] = useState<string | null>(null);

  const snaps = !finished && snapsState && snapsState.runId === runId ? snapsState.list : [];

  useEffect(() => {
    if (!runId || finished || !runs.snapshots) return;
    let alive = true;
    runs.snapshots(runId).then((list) => { if (alive) setSnapsState({ runId, list }); }).catch(() => {});
    return () => { alive = false; };
  }, [runId, finished, runs, events.length]);

  useEffect(() => {
    if (!playing || !replayOpen || events.length === 0) return;
    const t = setInterval(() => {
      setCursor((c) => {
        if (c + 1 >= events.length) {
          setPlaying(false);
          return c;
        }
        return c + 1;
      });
    }, 600);
    return () => clearInterval(t);
  }, [playing, replayOpen, events.length]);

  if (!runId || (events.length === 0 && snaps.length === 0)) return null;
  const clamped = Math.min(cursor, Math.max(0, events.length - 1));
  const current = events[clamped];

  return (
    <section aria-label="Replay and rewind" className="shrink-0 rounded-[10px] bg-graphite px-3 py-2 text-[12px]" data-testid="replay-rewind">
      <div className="flex flex-wrap items-center gap-2">
        <span className="font-semibold text-bone">Replay &amp; rewind</span>
        {events.length > 0 && (
          <Button size="sm" onClick={() => { setReplayOpen((o) => !o); setCursor(0); setPlaying(false); }}>
            {replayOpen ? 'Close replay' : `Replay (${events.length})`}
          </Button>
        )}
      </div>

      {replayOpen && current && (
        <div className="mt-2 space-y-1.5 border-t border-line pt-2" data-testid="replay-scrubber">
          <div className="flex items-center gap-2">
            <Button size="sm" onClick={() => setPlaying((p) => !p)}>{playing ? 'Pause' : 'Play'}</Button>
            <input
              type="range"
              aria-label="Replay event step"
              min={0}
              max={Math.max(0, events.length - 1)}
              value={clamped}
              onChange={(e) => { setPlaying(false); setCursor(Number(e.target.value)); }}
              className="flex-1"
            />
            <span className="font-mono text-[11px] text-mute">{clamped + 1}/{events.length}</span>
          </div>
          <p className="m-0 font-mono text-[11px] text-mute">{current.type} · {when(Date.parse(current.at) || 0)}</p>
          <p className="m-0 text-[12px] text-bone">{describeEvent(current)}</p>
        </div>
      )}

      {snaps.length > 0 && runs.rewind && !finished && (
        <div className="mt-2 border-t border-line pt-2" data-testid="snapshot-rewind-list">
          <p className="m-0 text-[11px] text-mute">Step snapshots in sandbox ({snaps.length}):</p>
          <ul className="m-0 mt-1 list-none space-y-1 p-0">
            {snaps.slice(-5).map((s) => (
              <li key={s.id} className="flex items-center gap-2 text-[11px]">
                <span className="font-mono text-bone">{s.step}</span>
                <span className="text-mute">#{s.seq} · {s.fileCount} files</span>
                <Button
                  size="sm"
                  disabled={busyId === s.id}
                  onClick={() => {
                    setBusyId(s.id);
                    runs.rewind!(runId, s.id)
                      .then(() => toast({ tone: 'pass', text: `Rewound sandbox to ${s.step}.`, detail: 'Paused for you — Continue or Stop.' }))
                      .catch((e: unknown) => toast({ tone: 'fail', text: e instanceof Error ? e.message : 'Rewind failed.' }))
                      .finally(() => setBusyId(null));
                  }}
                >
                  Rewind
                </Button>
              </li>
            ))}
          </ul>
        </div>
      )}
    </section>
  );
}
