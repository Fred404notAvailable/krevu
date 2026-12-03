import { useCallback, useMemo, useSyncExternalStore } from 'react';
import { useApi, useLive, type RunsApi } from '../../api';
import { reduceRun, replay, supersedes, type RunView } from './runView';

/** One cached view per run, advanced by the events that arrived since the last read. */
const caches = new WeakMap<RunsApi, Map<string, { view: RunView; count: number }>>();

export function readRunView(runs: RunsApi, runId: string): RunView {
  let m = caches.get(runs);
  if (!m) { m = new Map(); caches.set(runs, m); }
  const events = runs.events(runId);
  let c = m.get(runId);
  if (!c || c.count !== events.length) {
    const fresh = c && events.length > c.count ? events.slice(c.count) : null;
    // A later attempt of a step drops the earlier attempt's events: build the view again from the history.
    const view = c && fresh && !fresh.some(supersedes) ? fresh.reduce(reduceRun, c.view) : replay(runId, events);
    c = { view, count: events.length };
    m.set(runId, c);
  }
  return c.view;
}

const noop = () => () => {};

/** The live view of one run, built from its events only. */
export function useRunView(runId: string | null | undefined): RunView | null {
  const { runs } = useApi();
  const subscribe = useCallback((cb: () => void) => (runId ? runs.subscribe(runId, cb) : noop()), [runs, runId]);
  return useSyncExternalStore(subscribe, () => (runId ? readRunView(runs, runId) : null));
}

/** Runs waiting for the human (gates, hand-backs): drives the rail badges. */
export function useWaitingCount(): number {
  const { runs } = useApi();
  const list = useLive(runs.subscribeAll, () => runs.list());
  return useMemo(() => list.filter((r) => ['plan-gate', 'write-gate', 'review-gate', 'handback'].includes(r.phase)).length, [list]);
}
