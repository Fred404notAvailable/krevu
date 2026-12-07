import type { AuthApi, SignInResult } from '../interfaces.ts';
import type { Session } from '../types.ts';
import { Emitter, type KeyValueStore } from './storage.ts';

/** Built-in mock accounts (shown on the sign-in page's README). */
export const MOCK_USER = { email: 'dev@krevu.ai', password: 'secret123', name: 'Dev Krevu' };
export const SECOND_USER = { email: 'coauthor@krevu.ai', password: 'krevu123', name: 'Co-Author' };

interface StoredUser {
  userId: string;
  email: string;
  password: string;
  name: string;
}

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

  const allUsers = (): StoredUser[] => [
    { userId: 'u_dev', ...MOCK_USER },
    { userId: 'u_coauthor', ...SECOND_USER },
    ...store.get<StoredUser[]>('users', []),
  ];

  const persistSession = (session: Session, remember: boolean) => {
    current = session;
    if (remember) store.set('session', current);
    else {
      try { window.sessionStorage.setItem('krevu.session', JSON.stringify(current)); } catch { /* blocked */ }
    }
    changed.emit();
  };

  return {
    current: () => current,
    async signIn({ email, password, remember }): Promise<SignInResult> {
      await new Promise((r) => setTimeout(r, delay));
      const norm = email.trim().toLowerCase();
      const match = allUsers().find((u) => u.email.toLowerCase() === norm && u.password === password);
      if (!match) return { ok: false, error: 'Incorrect email or password.' };
      persistSession({ userId: match.userId, email: match.email, name: match.name }, remember);
      return { ok: true, user: { email: match.email, name: match.name } };
    },
    async signUp({ name, email, password, remember }): Promise<SignInResult> {
      await new Promise((r) => setTimeout(r, delay));
      const cleanEmail = email.trim();
      const norm = cleanEmail.toLowerCase();
      if (allUsers().some((u) => u.email.toLowerCase() === norm)) {
        return { ok: false, error: 'An account with this email already exists.' };
      }
      const displayName = name?.trim() || cleanEmail.split('@')[0] || 'Krevu User';
      const created: StoredUser = {
        userId: `u_${Date.now().toString(36)}`,
        email: cleanEmail,
        password,
        name: displayName,
      };
      const existing = store.get<StoredUser[]>('users', []);
      store.set('users', [...existing, created]);
      persistSession({ userId: created.userId, email: created.email, name: created.name }, remember);
      return { ok: true, user: { email: created.email, name: created.name } };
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
