import type { ReactNode } from 'react';
import { ApiContext } from './index.ts';
import type { Api } from './interfaces.ts';

export function ApiProvider({ api, children }: { api: Api; children: ReactNode }) {
  return <ApiContext.Provider value={api}>{children}</ApiContext.Provider>;
}
