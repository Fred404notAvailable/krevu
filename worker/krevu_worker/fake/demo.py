"""The demo project the real API creates, and the code the scripted Developer writes into it.

Phase 4 runs the demo in the Docker sandbox, offline, so it has no dependencies: Node 24 runs
TypeScript directly (type stripping) and node:test runs the tests (TAP). The scripted run tells
the mock's story: the plan's four tasks, the first users.ts answers 200 for an unknown user,
QA's users.delete test fails ("expected 404"), one heal attempt fixes it, 5 of 5 pass.

The demo's files live in contracts/demo-project.json, which the API's ProjectService reads too.
"""

from __future__ import annotations

import json
from pathlib import Path

DEMO_FILES: dict[str, str] = json.loads((Path(__file__).resolve().parents[3] / "contracts" / "demo-project.json").read_text(encoding="utf-8"))
SERVER_BEFORE = DEMO_FILES["src/server.ts"]

DB = """export interface User {
  id: string;
  email: string;
}

/** The users table (in memory in the demo; a Postgres pool in production). */
const users = new Map<string, User>();

export function addUser(user: User): User {
  users.set(user.id, user);
  return user;
}

export function findUser(id: string): User | undefined {
  return users.get(id);
}

export function listUsers(): User[] {
  return [...users.values()];
}

export function deleteUser(id: string): boolean {
  return users.delete(id);
}

export function resetUsers(): void {
  users.clear();
}
"""

AUTH = """import { createHmac, timingSafeEqual } from 'node:crypto';
import type { IncomingMessage } from 'node:http';

const SECRET = process.env.JWT_SECRET ?? 'dev-secret-change-me';
const FIFTEEN_MINUTES = 15 * 60 * 1000;

function sign(payload: string): string {
  return createHmac('sha256', SECRET).update(payload).digest('base64url');
}

/** A token for the user, valid for 15 minutes. */
export function signToken(userId: string, now = Date.now()): string {
  const payload = Buffer.from(JSON.stringify({ sub: userId, exp: now + FIFTEEN_MINUTES })).toString('base64url');
  return `${payload}.${sign(payload)}`;
}

/** The user id in a valid bearer token, or null. */
export function requireAuth(req: IncomingMessage, now = Date.now()): string | null {
  const header = req.headers.authorization ?? '';
  const token = header.startsWith('Bearer ') ? header.slice(7) : '';
  const [payload, signature] = token.split('.');
  if (!payload || !signature) return null;
  const expected = Buffer.from(sign(payload));
  const given = Buffer.from(signature);
  if (expected.length !== given.length || !timingSafeEqual(expected, given)) return null;
  const { sub, exp } = JSON.parse(Buffer.from(payload, 'base64url').toString());
  return exp > now ? sub : null;
}
"""

USERS_HEAD = """import type { IncomingMessage, ServerResponse } from 'node:http';
import { requireAuth } from './auth.ts';
import { deleteUser, findUser, listUsers } from './db.ts';
import { json } from './server.ts';

/** GET /users, GET /users/:id and DELETE /users/:id, behind requireAuth. True when it answered. */
export function usersRoutes(req: IncomingMessage, res: ServerResponse): boolean {
  const match = /^\\/users(?:\\/([^/]+))?$/.exec(req.url ?? '');
  if (!match) return false;
  const me = requireAuth(req);
  if (!me) {
    json(res, 401, { error: 'Sign in first.' });
    return true;
  }
  const id = match[1];
  if (req.method === 'GET' && !id) {
    json(res, 200, listUsers());
    return true;
  }
  if (req.method === 'GET' && id) {
    const user = findUser(id);
    json(res, user ? 200 : 404, user ?? { error: 'No such user.' });
    return true;
  }
  if (req.method === 'DELETE' && id) {
"""

USERS_V1 = USERS_HEAD + """    if (id !== me) {
      json(res, 403, { error: 'You can only delete yourself.' });
      return true;
    }
    deleteUser(id);
    json(res, 200, { deleted: id });
    return true;
  }
  json(res, 405, { error: 'Method not allowed.' });
  return true;
}
"""

USERS_FIXED = USERS_HEAD + """    if (!findUser(id)) {
      json(res, 404, { error: 'No such user.' });
      return true;
    }
    if (id !== me) {
      json(res, 403, { error: 'You can only delete yourself.' });
      return true;
    }
    deleteUser(id);
    json(res, 200, { deleted: id });
    return true;
  }
  json(res, 405, { error: 'Method not allowed.' });
  return true;
}
"""

#: The heal's patch: the one change from USERS_V1 to USERS_FIXED.
HEAL_FIND = "    if (id !== me) {\n      json(res, 403"
HEAL_REPLACE = "    if (!findUser(id)) {\n      json(res, 404, { error: 'No such user.' });\n      return true;\n    }\n    if (id !== me) {\n      json(res, 403"

SERVER_AFTER = SERVER_BEFORE.replace(
    "import { createServer, type IncomingMessage, type ServerResponse } from 'node:http';\n",
    "import { createServer, type IncomingMessage, type ServerResponse } from 'node:http';\nimport { usersRoutes } from './users.ts';\n",
).replace(
    "    if (req.url === '/health') return json(res, 200, { ok: true });\n",
    "    if (req.url === '/health') return json(res, 200, { ok: true });\n    if (usersRoutes(req, res)) return;\n",
)

TESTS = """import { test, before, after, beforeEach } from 'node:test';
import assert from 'node:assert/strict';
import { createServer, type Server } from 'node:http';
import { app } from '../src/server.ts';
import { signToken, requireAuth } from '../src/auth.ts';
import { addUser, resetUsers } from '../src/db.ts';

let server: Server;
let base = '';

before(async () => {
  server = createServer(app());
  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
  const address = server.address();
  base = `http://127.0.0.1:${typeof address === 'object' && address ? address.port : 0}`;
});
after(() => server.close());
beforeEach(() => {
  resetUsers();
  addUser({ id: 'u1', email: 'ada@example.com' });
  addUser({ id: 'u2', email: 'grace@example.com' });
});

const as = (id: string) => ({ authorization: `Bearer ${signToken(id)}` });

test('auth.login', async () => {
  const res = await fetch(`${base}/users`);
  assert.equal(res.status, 401, 'expected 401 without a token');
});

test('auth.refresh', () => {
  const token = signToken('u1', 0);
  const req = { headers: { authorization: `Bearer ${token}` } };
  assert.equal(requireAuth(req as never, 1000), 'u1');
  assert.equal(requireAuth(req as never, 16 * 60 * 1000), null, 'expected the token to expire after 15 minutes');
});

test('users.create', async () => {
  addUser({ id: 'u3', email: 'linus@example.com' });
  const res = await fetch(`${base}/users/u3`, { headers: as('u1') });
  assert.equal(res.status, 200);
  assert.equal((await res.json()).email, 'linus@example.com');
});

test('users.delete', async () => {
  const res = await fetch(`${base}/users/nobody`, { method: 'DELETE', headers: as('u1') });
  assert.equal(res.status, 404, 'expected 404 for an unknown user');
});

test('users.list', async () => {
  const res = await fetch(`${base}/users`, { headers: as('u1') });
  assert.equal(res.status, 200);
  assert.equal((await res.json()).length, 2);
});
"""


def writes(path: str, content: str) -> dict:
    return {"tool_calls": [{"name": "fs_write", "arguments": {"path": path, "content": content}}]}


def finish(summary: str) -> dict:
    return {"tool_calls": [{"name": "finish", "arguments": {"summary": summary}}]}


#: The scripted Developer for the demo plan (fake/script.py PLAN): agent/step -> answers.
DEVELOPER_SCRIPT: dict[str, list[dict]] = {
    "developer/task:db": [writes("src/db.ts", DB), finish("Users table and queries written.")],
    "developer/task:auth": [writes("src/auth.ts", AUTH), finish("Token signing and requireAuth written.")],
    "developer/task:routes": [
        {"tool_calls": [{"name": "fs_read", "arguments": {"path": "src/server.ts"}},
                        {"name": "fs_write", "arguments": {"path": "src/users.ts", "content": USERS_V1}}]},
        writes("src/server.ts", SERVER_AFTER),
        finish("Users routes written and wired into the server."),
    ],
    "developer/task:tests": [writes("tests/users.test.ts", TESTS), finish("5 tests written.")],
    # Heal attempts: read the failing file, patch it.
    "developer/fix": [
        {"tool_calls": [{"name": "fs_read", "arguments": {"path": "src/users.ts"}}]},
        {"tool_calls": [{"name": "fs_patch", "arguments": {"path": "src/users.ts", "edits": [{"find": HEAL_FIND, "replace": HEAL_REPLACE}]}}]},
        finish("DELETE /users/:id answers 404 for an unknown user."),
    ],
    # Changes asked for at Gate 2: the scripted Developer reads the file and changes nothing.
    "developer/changes": [
        {"tool_calls": [{"name": "fs_read", "arguments": {"path": "src/users.ts"}}]},
        finish("Looked at your request; the code already does it."),
    ],
}
