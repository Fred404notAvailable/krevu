/**
 * The one door from the screens to the backend. Screens call useApi() and the
 * hooks below; they never import from src/api/mock.
 */

import { createContext, useContext, useEffect, useMemo, useState, useSyncExternalStore } from 'react';
import type { Api, Unsubscribe } from './interfaces.ts';
import type { Session, Settings } from './types.ts';

export type * from './interfaces.ts';
export type * from './types.ts';
export type * from './events.ts';
export { AGENTS, SUBAGENTS, agentLabel, STATUS_WORD, MODEL_CHOICES } from './types.ts';

export const ApiContext = createContext<Api | null>(null);

export function useApi(): Api {
  const api = useContext(ApiContext);
  if (!api) throw new Error('useApi() outside <ApiProvider>');
  return api;
}

export function useSession(): Session | null {
  const { auth } = useApi();
  return useSyncExternalStore(auth.subscribe, auth.current, auth.current);
}

export function useSettings(): Settings {
  const { settings } = useApi();
  return useSyncExternalStore(settings.subscribe, settings.get, settings.get);
}

/** Re-render on every change a subscribe function reports. Returns a counter. */
export function useVersion(subscribe: (cb: () => void) => Unsubscribe): number {
  const [v, setV] = useState(0);
  useEffect(() => subscribe(() => setV((x) => x + 1)), [subscribe]);
  return v;
}

/** A derived read that refreshes when `subscribe` fires. */
export function useLive<T>(subscribe: (cb: () => void) => Unsubscribe, read: () => T, deps: ReadonlyArray<unknown> = []): T {
  const v = useVersion(subscribe);
  // eslint-disable-next-line react-hooks/exhaustive-deps
  return useMemo(read, [v, ...deps]);
}
