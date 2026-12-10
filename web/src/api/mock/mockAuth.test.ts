import { describe, expect, it } from 'vitest';
import { createMockAuth, MOCK_USER, SECOND_USER } from './mockAuth.ts';
import { memoryStore } from './storage.ts';

describe('mockAuth multiple logins & signUp', () => {
  it('supports both built-in logins and creating a new account', async () => {
    const auth = createMockAuth(memoryStore(), { delayMs: 0 });

    const r1 = await auth.signIn({ email: MOCK_USER.email, password: MOCK_USER.password, remember: true });
    expect(r1.ok).toBe(true);
    expect(auth.current()?.email).toBe(MOCK_USER.email);

    auth.signOut();
    expect(auth.current()).toBeNull();

    const r2 = await auth.signIn({ email: SECOND_USER.email, password: SECOND_USER.password, remember: true });
    expect(r2.ok).toBe(true);
    expect(auth.current()?.email).toBe(SECOND_USER.email);

    auth.signOut();
    const r3 = await auth.signUp!({ name: 'Tester', email: 'tester@krevu.ai', password: 'pw123', remember: true });
    expect(r3.ok).toBe(true);
    expect(auth.current()?.name).toBe('Tester');

    auth.signOut();
    const r4 = await auth.signIn({ email: 'tester@krevu.ai', password: 'pw123', remember: true });
    expect(r4.ok).toBe(true);
    expect(auth.current()?.role).toBe('developer');

    const dup = await auth.signUp!({ email: 'tester@krevu.ai', password: 'pw123', remember: true });
    expect(dup.ok).toBe(false);

    // Admin role listing and RBAC role updates
    await auth.signIn({ email: MOCK_USER.email, password: MOCK_USER.password, remember: true });
    expect(auth.current()?.role).toBe('admin');
    const users = await auth.listUsers!();
    const tester = users.find((u) => u.email === 'tester@krevu.ai');
    expect(tester).toBeDefined();
    expect(tester?.role).toBe('developer');

    const updated = await auth.updateUserRole!(tester!.userId, { role: 'viewer' });
    expect(updated?.role).toBe('viewer');

    for (const email of ['dev1@krevu.ai', 'dev2@krevu.ai', 'dev3@krevu.ai']) {
      auth.signOut();
      const login = await auth.signIn({ email, password: 'secret123', remember: false });
      expect(login.ok).toBe(true);
    }
  });
});
