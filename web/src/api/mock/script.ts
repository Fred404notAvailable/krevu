/**
 * The content of the simulated run: the demo project's files, the plan, what
 * each agent writes, the tests, the failing test and the two heal patches.
 * Deterministic: the same prompt always produces the same run.
 */

import type { AgentId, DeveloperSubagent, Plan, ProjectFile } from '../types.ts';

export const DEMO_PROJECT = { name: 'krevu-demo', folder: '~/code/krevu-demo', branch: 'main' };

const SERVER_BEFORE = `import express from 'express';

const app = express();
app.use(express.json());

app.get('/health', (_req, res) => res.json({ ok: true }));

app.listen(3000, () => console.log('Listening on :3000'));
`;

export const DEMO_FILES: ProjectFile[] = [
  {
    path: 'package.json',
    content: `{
  "name": "krevu-demo",
  "private": true,
  "type": "module",
  "scripts": {
    "dev": "tsx watch src/server.ts",
    "test": "vitest run"
  },
  "dependencies": {
    "express": "^5.1.0",
    "jsonwebtoken": "^9.0.2",
    "pg": "^8.13.0"
  }
}
`,
  },
  { path: 'README.md', content: '# krevu-demo\n\nA small Express service used to try Krevu.\n\n```\nnpm run dev\n```\n' },
  { path: 'src/server.ts', content: SERVER_BEFORE },
];

export const SERVER_AFTER = `import express from 'express';
import { requireAuth } from './auth';
import { usersRouter } from './users';

const app = express();
app.use(express.json());

app.get('/health', (_req, res) => res.json({ ok: true }));
app.use('/users', requireAuth, usersRouter);

app.listen(3000, () => console.log('Listening on :3000'));
`;

const DB = `import { Pool } from 'pg';

export const db = new Pool({ connectionString: process.env.DATABASE_URL });

export interface User {
  id: string;
  email: string;
  passwordHash: string;
}

export async function findUser(id: string): Promise<User | undefined> {
  const { rows } = await db.query('select * from users where id = $1', [id]);
  return rows[0];
}

export async function deleteUserRow(id: string): Promise<void> {
  await db.query('delete from users where id = $1', [id]);
}
`;

const AUTH = `import jwt from 'jsonwebtoken';
import type { Request, Response, NextFunction } from 'express';

const SECRET = process.env.JWT_SECRET ?? 'dev-only-secret';

export interface AuthedRequest extends Request {
  user?: { id: string; email: string };
}

export function requireAuth(req: AuthedRequest, res: Response, next: NextFunction) {
  const token = req.headers.authorization?.replace('Bearer ', '');
  if (!token) return res.status(401).json({ error: 'Sign in first.' });
  try {
    req.user = jwt.verify(token, SECRET) as AuthedRequest['user'];
    next();
  } catch {
    res.status(401).json({ error: 'Your session has expired.' });
  }
}

export function signToken(user: { id: string; email: string }) {
  return jwt.sign(user, SECRET, { expiresIn: '15m' });
}
`;

const USERS_HEAD = `import { Router } from 'express';
import type { AuthedRequest } from './auth';
import { findUser, deleteUserRow } from './db';

export const usersRouter = Router();

usersRouter.get('/:id', async (req, res) => {
  const user = await findUser(req.params.id);
  if (!user) return res.status(404).json({ error: 'No such user.' });
  res.json({ id: user.id, email: user.email });
});

usersRouter.delete('/:id', async (req: AuthedRequest, res) => {
  const target = await findUser(req.params.id);
`;
const USERS_TAIL = `  if (target.id !== req.user?.id) return res.status(403).json({ error: 'You can only delete yourself.' });
  await deleteUserRow(req.params.id);
  res.status(204).end();
});
`;

/** As the API developer first writes it: reads target.id before checking the user exists. */
export const USERS_V1 = USERS_HEAD + USERS_TAIL;
/** Heal attempt 1: guards the wrong thing (the session, not the target). */
export const USERS_V2 = USERS_HEAD + `  if (!req.user) return res.status(401).json({ error: 'Sign in first.' });\n` + USERS_TAIL;
/** Heal attempt 2: checks the target exists first. Tests pass. */
export const USERS_V3 = USERS_HEAD + `  if (!target) return res.status(404).json({ error: 'No such user.' });\n` + USERS_TAIL;

const TESTS_FILE = `import { describe, it, expect } from 'vitest';
import request from 'supertest';
import { app } from '../src/server';
import { signToken } from '../src/auth';

const token = signToken({ id: 'u1', email: 'ada@example.com' });
const auth = { Authorization: \`Bearer \${token}\` };

describe('users', () => {
  it('auth.login rejects a missing token', async () => {
    expect((await request(app).get('/users/u1')).status).toBe(401);
  });
  it('auth.refresh accepts a fresh token', async () => {
    expect((await request(app).get('/users/u1').set(auth)).status).toBe(200);
  });
  it('users.create stores a user', async () => {
    expect((await request(app).get('/users/u1').set(auth)).body.email).toBe('ada@example.com');
  });
  it('users.delete returns 404 for an unknown user', async () => {
    expect((await request(app).delete('/users/nobody').set(auth)).status).toBe(404);
  });
  it('users.list hides password hashes', async () => {
    expect((await request(app).get('/users/u1').set(auth)).body.passwordHash).toBeUndefined();
  });
});
`;

export const TEST_NAMES = ['auth.login', 'auth.refresh', 'users.create', 'users.delete', 'users.list'];

export const FAILING_TEST = {
  name: 'users.delete',
  message: 'users.delete expected 404 for an unknown user but got 500. The handler reads target.id before checking that the user exists.',
  quote: "TypeError: Cannot read properties of undefined (reading 'id')\n    at src/users.ts:15:14",
};

export const HEAL_PATH = 'src/users.ts';

/** What each build step writes. Order is the order the Developer's subagents finish, interleaved. */
export interface BuildWrite {
  agent: AgentId;
  subagent?: DeveloperSubagent;
  path: string;
  before: string | null;
  after: string;
  tool: string;
}

export const BUILD_WRITES: Record<string, BuildWrite> = {
  db: { agent: 'developer', subagent: 'db', path: 'src/db.ts', before: null, after: DB, tool: 'write_file src/db.ts' },
  users: { agent: 'developer', subagent: 'api_backend', path: 'src/users.ts', before: null, after: USERS_V1, tool: 'write_file src/users.ts' },
  auth: { agent: 'developer', subagent: 'api_backend', path: 'src/auth.ts', before: null, after: AUTH, tool: 'write_file src/auth.ts' },
  server: { agent: 'developer', subagent: 'api_backend', path: 'src/server.ts', before: SERVER_BEFORE, after: SERVER_AFTER, tool: 'edit_file src/server.ts' },
  tests: { agent: 'developer', subagent: 'test_engineer', path: 'tests/users.test.ts', before: null, after: TESTS_FILE, tool: 'write_file tests/users.test.ts' },
};

export const PLAN_FILES = ['src/server.ts', 'src/db.ts', 'src/auth.ts', 'src/users.ts', 'tests/users.test.ts'];

export const ESTIMATED_COST = 0.38;

/** The vault skills the Prompt optimizer picks for the demo prompt. */
export const SKILLS = [
  { name: 'api-design-principles', reason: 'The prompt asks for a REST API: routes, status codes and errors.' },
  { name: 'owasp-audit', reason: 'The prompt adds auth, so the crew checks it against the OWASP list.' },
];

/**
 * The same plan in its strict form (contracts/schema/plan.schema.json). The DB
 * and auth tasks run in parallel; their files do not overlap.
 */
export const PLAN: Plan = {
  summary: 'A users API guarded by JWT auth, on a Postgres users table, with tests.',
  risks: ['Deleting a user who does not exist must answer 404, not crash.', 'Tokens are signed with a development secret until JWT_SECRET is set.'],
  tasks: [
    { id: 'db', title: 'Users table and queries', description: 'A Postgres pool and two queries: find a user, delete a user row.',
      subagent: 'db', files_allowed: ['src/db.ts'], depends_on: [], acceptance: ['findUser returns undefined for an unknown id'] },
    { id: 'auth', title: 'JWT middleware', description: 'requireAuth checks the bearer token; signToken issues one for 15 minutes.',
      subagent: 'api_backend', files_allowed: ['src/auth.ts'], depends_on: [], acceptance: ['A missing token gets 401'] },
    { id: 'routes', title: 'Users routes', description: 'GET and DELETE /users/:id behind requireAuth, wired into the server.',
      subagent: 'api_backend', files_allowed: ['src/users.ts', 'src/server.ts'], depends_on: ['db', 'auth'],
      acceptance: ['DELETE /users/:id answers 404 for an unknown user', 'Users can only delete themselves'] },
    { id: 'tests', title: 'Tests for users and auth', description: 'Five tests covering sign-in, reading and deleting users.',
      subagent: 'test_engineer', files_allowed: ['tests/users.test.ts'], depends_on: ['routes'], acceptance: ['All five tests pass'] },
  ],
};

/** A short chat title from the first prompt. */
export function titleFromPrompt(prompt: string): string {
  const t = prompt.trim().replace(/\s+/g, ' ').replace(/[.?!]+$/, '');
  const short = t.length > 48 ? `${t.slice(0, 45).replace(/\s+\S*$/, '')}…` : t;
  return short ? short[0].toUpperCase() + short.slice(1) : 'New chat';
}

export function planMarkdown(prompt: string, version: number, cap: number, reason?: string): string {
  const lines = [
    `# Plan: ${titleFromPrompt(prompt)}`,
    '',
    `Version ${version} · Architect`,
    '',
    '## What will be built',
    '- REST routes for users: `GET /users/:id` and `DELETE /users/:id`',
    '- JWT auth middleware that guards `/users`',
    '- A Postgres `users` table and two queries',
  ];
  if (reason) {
    lines.push('', '## Changed after your note', `> ${reason}`, '', '- Revised the routes and checks to follow your note.', '- Kept the same files, so the estimate is unchanged.');
  }
  lines.push(
    '',
    '## Files',
    '- `src/server.ts` (change)',
    '- `src/db.ts` (new)',
    '- `src/auth.ts` (new)',
    '- `src/users.ts` (new)',
    '- `tests/users.test.ts` (new)',
    '',
    '## Crew',
    '- API developer: auth in `src/auth.ts`, routes in `src/users.ts` and `src/server.ts`',
    '- DB developer: `src/db.ts`',
    '- Test engineer: 5 tests in `tests/users.test.ts`',
    '- QA runs the tests; Security checks the change; Review and you approve it; DevOps commits it',
    '',
    '## Estimate',
    `About 42,000 tokens, $${ESTIMATED_COST.toFixed(2)}. Your cap is $${cap.toFixed(2)} per run.`,
    '',
  );
  return lines.join('\n');
}
