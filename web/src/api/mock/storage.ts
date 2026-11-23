/** Where the mock backend keeps its data: localStorage in the app, memory in tests. */

export interface KeyValueStore {
  get<T>(key: string, fallback: T): T;
  set(key: string, value: unknown): void;
  remove(key: string): void;
  keys(prefix: string): string[];
}

export const PREFIX = 'krevu.';

export function localStore(): KeyValueStore {
  const ls = (): Storage | null => {
    try { return window.localStorage; } catch { return null; }
  };
  return {
    get<T>(key: string, fallback: T): T {
      try {
        const raw = ls()?.getItem(PREFIX + key);
        return raw == null ? fallback : (JSON.parse(raw) as T);
      } catch {
        return fallback;
      }
    },
    set(key, value) {
      try { ls()?.setItem(PREFIX + key, JSON.stringify(value)); } catch { /* full or blocked: keep in memory only */ }
    },
    remove(key) {
      try { ls()?.removeItem(PREFIX + key); } catch { /* blocked */ }
    },
    keys(prefix) {
      const s = ls();
      if (!s) return [];
      const out: string[] = [];
      for (let i = 0; i < s.length; i++) {
        const k = s.key(i);
        if (k && k.startsWith(PREFIX + prefix)) out.push(k.slice(PREFIX.length));
      }
      return out;
    },
  };
}

export function memoryStore(seed: Record<string, unknown> = {}): KeyValueStore {
  const m = new Map<string, string>(Object.entries(seed).map(([k, v]) => [k, JSON.stringify(v)]));
  return {
    get<T>(key: string, fallback: T): T {
      const raw = m.get(key);
      return raw == null ? fallback : (JSON.parse(raw) as T);
    },
    set(key, value) { m.set(key, JSON.stringify(value)); },
    remove(key) { m.delete(key); },
    keys(prefix) { return [...m.keys()].filter((k) => k.startsWith(prefix)); },
  };
}

/** A tiny change notifier. */
export class Emitter<A extends unknown[] = []> {
  private fns = new Set<(...a: A) => void>();
  on(fn: (...a: A) => void): () => void {
    this.fns.add(fn);
    return () => { this.fns.delete(fn); };
  }
  emit(...a: A) {
    for (const f of [...this.fns]) f(...a);
  }
}

let idCounter = 0;
/** Short unique ids (time + counter), good enough for a local mock. */
export function uid(prefix: string): string {
  idCounter = (idCounter + 1) % 1e6;
  return `${prefix}_${Date.now().toString(36)}${idCounter.toString(36)}`;
}
