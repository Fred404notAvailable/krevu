import type { AuthApi, SignInResult } from '../interfaces.ts';
import type { Session } from '../types.ts';
import { Emitter, type KeyValueStore } from './storage.ts';

/** The one mock account (shown on the sign-in page's README). */
export const MOCK_USER = { email: 'dev@krevu.ai', password: 'secret123', name: 'Dev Krevu' };

export function createMockAuth(store: KeyValueStore, opts: { delayMs?: number } = {}): AuthApi {
  const changed = new Emitter();
  const delay = opts.delayMs ?? 800;
  // "Remember me" keeps the session in localStorage; otherwise only for this tab.
  const tabSession = (): Session | null => {
    try {
      const raw = window.sessionStorage.getItem('krevu.session');
      return raw ? (JSON.parse(raw) as Session) : null;
    } catch {
      return null;
    }
  };
  let current: Session | null = store.get<Session | null>('session', null) ?? (typeof window !== 'undefined' ? tabSession() : null);

  return {
    current: () => current,
    async signIn({ email, password, remember }): Promise<SignInResult> {
      await new Promise((r) => setTimeout(r, delay));
      if (email !== MOCK_USER.email || password !== MOCK_USER.password) return { ok: false, error: 'Incorrect email or password.' };
      current = { userId: 'u_dev', email, name: MOCK_USER.name };
      if (remember) store.set('session', current);
      else {
        try { window.sessionStorage.setItem('krevu.session', JSON.stringify(current)); } catch { /* blocked */ }
      }
      changed.emit();
      return { ok: true, user: { email, name: MOCK_USER.name } };
    },
    signOut() {
      current = null;
      store.remove('session');
      try { window.sessionStorage.removeItem('krevu.session'); } catch { /* blocked */ }
      changed.emit();
    },
    oauthRedirect(provider) {
      // No real OAuth in the mock; the sign-in page says so in a notice.
      window.dispatchEvent(new CustomEvent('krevu:oauth-mock', { detail: provider }));
    },
    subscribe: (cb) => changed.on(cb),
  };
}
