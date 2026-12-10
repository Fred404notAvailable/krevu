import type { AuthApi, SignInResult } from '../interfaces.ts';
import type { Session, UserRole, UserSummary } from '../types.ts';
import { Emitter, type KeyValueStore } from './storage.ts';

/** Built-in mock accounts (shown on the sign-in page's README). */
export const MOCK_USER = { email: 'dev@krevu.ai', password: 'secret123', name: 'Dev Krevu', role: 'admin' as UserRole };
export const SECOND_USER = { email: 'coauthor@krevu.ai', password: 'krevu123', name: 'Co-Author', role: 'developer' as UserRole };

const BUILTIN_USERS: ReadonlyArray<StoredUser> = [
  { userId: 'u_dev', ...MOCK_USER },
  { userId: 'u_coauthor', ...SECOND_USER },
  { userId: 'u_dev1', email: 'dev1@krevu.ai', password: 'secret123', name: 'Dev 1', role: 'admin' },
  { userId: 'u_dev2', email: 'dev2@krevu.ai', password: 'secret123', name: 'Dev 2', role: 'developer' },
  { userId: 'u_dev3', email: 'dev3@krevu.ai', password: 'secret123', name: 'Dev 3', role: 'developer' },
];

interface StoredUser {
  userId: string;
  email: string;
  password: string;
  name: string;
  role: UserRole;
  disabled?: boolean;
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
    ...BUILTIN_USERS,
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
      if (match.disabled) return { ok: false, error: 'This account has been disabled.' };
      const role = match.role ?? 'admin';
      persistSession({ userId: match.userId, email: match.email, name: match.name, role }, remember);
      return { ok: true, user: { email: match.email, name: match.name, role } };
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
        role: 'developer',
      };
      const existing = store.get<StoredUser[]>('users', []);
      store.set('users', [...existing, created]);
      persistSession({ userId: created.userId, email: created.email, name: created.name, role: created.role }, remember);
      return { ok: true, user: { email: created.email, name: created.name, role: created.role } };
    },
    async listUsers(): Promise<UserSummary[]> {
      return allUsers().map((u) => ({
        userId: u.userId,
        email: u.email,
        name: u.name,
        role: u.role ?? 'developer',
        disabled: !!u.disabled,
        createdAt: new Date(0).toISOString(),
      }));
    },
    async updateUserRole(userId, patch): Promise<UserSummary> {
      const existing = store.get<StoredUser[]>('users', []);
      const idx = existing.findIndex((u) => u.userId === userId);
      if (idx < 0) {
        const built = BUILTIN_USERS.find((u) => u.userId === userId);
        if (!built) throw new Error('User not found.');
        return {
          userId: built.userId,
          email: built.email,
          name: built.name,
          role: patch.role ?? built.role,
          disabled: patch.disabled ?? false,
          createdAt: new Date(0).toISOString(),
        };
      }
      const next = { ...existing[idx], ...(patch.role ? { role: patch.role } : {}), ...(patch.disabled !== undefined ? { disabled: patch.disabled } : {}) };
      existing[idx] = next;
      store.set('users', existing);
      return { userId: next.userId, email: next.email, name: next.name, role: next.role, disabled: !!next.disabled, createdAt: new Date(0).toISOString() };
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
