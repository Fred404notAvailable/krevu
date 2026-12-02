import type { RunEvent } from '../events.ts';

/**
 * A run's events without what differs between two plays of the same run: times,
 * IDs and the run's duration. worker/tests/golden.py applies the same rules.
 */
export function normalizeRun(events: RunEvent[]): { type: string; payload: unknown }[] {
  const ids = new Map<string, string>();
  const counts: Record<string, number> = {};
  const id = (kind: string, v: string) => {
    if (!ids.has(v)) { counts[kind] = (counts[kind] ?? 0) + 1; ids.set(v, `<${kind}${counts[kind]}>`); }
    return ids.get(v)!;
  };
  const walk = (v: unknown, key?: string): unknown => {
    if (Array.isArray(v)) return v.map((x) => walk(x));
    if (v && typeof v === 'object') return Object.fromEntries(Object.entries(v).map(([k, x]) => [k, walk(x, k)]));
    if (typeof v === 'string') {
      if (key === 'gateId') return id('gate', v);
      if (key === 'requestId') return id('req', v);
      if (key === 'chatId') return '<chat>';
      if (key === 'projectId') return '<project>';
      if (key === 'sha') return '<sha>';
      if (key === 'branch' && v.startsWith('krevu/')) return 'krevu/<run>';
    }
    if (key === 'durationMs') return 0;
    return v;
  };
  return events.map((e) => ({ type: e.type, payload: walk(e.payload) }));
}
