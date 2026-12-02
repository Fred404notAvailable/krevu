"""The simulated run's content, ported from web/src/api/mock/script.ts (and diff.ts).

Keep the two in step: contracts/golden/*.json holds the mock's events, and the
worker tests check that the fake worker sends the same ones.
"""

from __future__ import annotations

import math
import re

SERVER_BEFORE = """import express from 'express';

const app = express();
app.use(express.json());

app.get('/health', (_req, res) => res.json({ ok: true }));

app.listen(3000, () => console.log('Listening on :3000'));
"""

SERVER_AFTER = """import express from 'express';
import { requireAuth } from './auth';
import { usersRouter } from './users';

const app = express();
app.use(express.json());

app.get('/health', (_req, res) => res.json({ ok: true }));
app.use('/users', requireAuth, usersRouter);

app.listen(3000, () => console.log('Listening on :3000'));
"""

DB = """import { Pool } from 'pg';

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
"""

AUTH = """import jwt from 'jsonwebtoken';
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
"""

USERS_HEAD = """import { Router } from 'express';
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
"""
USERS_TAIL = """  if (target.id !== req.user?.id) return res.status(403).json({ error: 'You can only delete yourself.' });
  await deleteUserRow(req.params.id);
  res.status(204).end();
});
"""

USERS_V1 = USERS_HEAD + USERS_TAIL
USERS_V2 = USERS_HEAD + "  if (!req.user) return res.status(401).json({ error: 'Sign in first.' });\n" + USERS_TAIL
USERS_V3 = USERS_HEAD + "  if (!target) return res.status(404).json({ error: 'No such user.' });\n" + USERS_TAIL

TESTS_FILE = """import { describe, it, expect } from 'vitest';
import request from 'supertest';
import { app } from '../src/server';
import { signToken } from '../src/auth';

const token = signToken({ id: 'u1', email: 'ada@example.com' });
const auth = { Authorization: `Bearer ${token}` };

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
"""

TEST_NAMES = ["auth.login", "auth.refresh", "users.create", "users.delete", "users.list"]

FAILING_TEST = {
    "name": "users.delete",
    "message": "users.delete expected 404 for an unknown user but got 500. The handler reads target.id before checking that the user exists.",
    "quote": "TypeError: Cannot read properties of undefined (reading 'id')\n    at src/users.ts:15:14",
}

HEAL_PATH = "src/users.ts"

#: What each build step writes (script.ts BUILD_WRITES), in order.
BUILD_WRITES = {
    "db": {"agent": "developer", "subagent": "db", "path": "src/db.ts", "before": None, "after": DB, "tool": "write_file src/db.ts"},
    "users": {"agent": "developer", "subagent": "api_backend", "path": "src/users.ts", "before": None, "after": USERS_V1, "tool": "write_file src/users.ts"},
    "auth": {"agent": "developer", "subagent": "api_backend", "path": "src/auth.ts", "before": None, "after": AUTH, "tool": "write_file src/auth.ts"},
    "server": {"agent": "developer", "subagent": "api_backend", "path": "src/server.ts", "before": SERVER_BEFORE, "after": SERVER_AFTER, "tool": "edit_file src/server.ts"},
    "tests": {"agent": "developer", "subagent": "test_engineer", "path": "tests/users.test.ts", "before": None, "after": TESTS_FILE, "tool": "write_file tests/users.test.ts"},
}

#: The demo project's files as they were before the run (script.ts DEMO_FILES).
BASE_FILES = {"src/server.ts": SERVER_BEFORE}

PLAN_FILES = ["src/server.ts", "src/db.ts", "src/auth.ts", "src/users.ts", "tests/users.test.ts"]

ESTIMATED_COST = 0.38

SKILLS = [
    {"name": "api-design-principles", "reason": "The prompt asks for a REST API: routes, status codes and errors."},
    {"name": "owasp-audit", "reason": "The prompt adds auth, so the crew checks it against the OWASP list."},
]

PLAN = {
    "summary": "A users API guarded by JWT auth, on a Postgres users table, with tests.",
    "risks": ["Deleting a user who does not exist must answer 404, not crash.",
              "Tokens are signed with a development secret until JWT_SECRET is set."],
    "tasks": [
        {"id": "db", "title": "Users table and queries", "description": "A Postgres pool and two queries: find a user, delete a user row.",
         "subagent": "db", "filesAllowed": ["src/db.ts"], "dependsOn": [], "acceptance": ["findUser returns undefined for an unknown id"]},
        {"id": "auth", "title": "JWT middleware", "description": "requireAuth checks the bearer token; signToken issues one for 15 minutes.",
         "subagent": "api_backend", "filesAllowed": ["src/auth.ts"], "dependsOn": [], "acceptance": ["A missing token gets 401"]},
        {"id": "routes", "title": "Users routes", "description": "GET and DELETE /users/:id behind requireAuth, wired into the server.",
         "subagent": "api_backend", "filesAllowed": ["src/users.ts", "src/server.ts"], "dependsOn": ["db", "auth"],
         "acceptance": ["DELETE /users/:id answers 404 for an unknown user", "Users can only delete themselves"]},
        {"id": "tests", "title": "Tests for users and auth", "description": "Five tests covering sign-in, reading and deleting users.",
         "subagent": "test_engineer", "filesAllowed": ["tests/users.test.ts"], "dependsOn": ["routes"], "acceptance": ["All five tests pass"]},
    ],
}


def title_from_prompt(prompt: str) -> str:
    t = re.sub(r"[.?!]+$", "", re.sub(r"\s+", " ", prompt.strip()))
    short = re.sub(r"\s+\S*$", "", t[:45]) + "…" if len(t) > 48 else t
    return short[0].upper() + short[1:] if short else "New chat"


def money(x: float) -> str:
    """JavaScript's toFixed(2) for the amounts the script uses."""
    return f"{math.floor(x * 100 + 0.5) / 100:.2f}"


def plan_markdown(prompt: str, version: int, cap: float, reason: str | None = None) -> str:
    lines = [
        f"# Plan: {title_from_prompt(prompt)}",
        "",
        f"Version {version} · Architect",
        "",
        "## What will be built",
        "- REST routes for users: `GET /users/:id` and `DELETE /users/:id`",
        "- JWT auth middleware that guards `/users`",
        "- A Postgres `users` table and two queries",
    ]
    if reason:
        lines += ["", "## Changed after your note", f"> {reason}", "",
                  "- Revised the routes and checks to follow your note.", "- Kept the same files, so the estimate is unchanged."]
    lines += [
        "",
        "## Files",
        "- `src/server.ts` (change)",
        "- `src/db.ts` (new)",
        "- `src/auth.ts` (new)",
        "- `src/users.ts` (new)",
        "- `tests/users.test.ts` (new)",
        "",
        "## Crew",
        "- API developer: auth in `src/auth.ts`, routes in `src/users.ts` and `src/server.ts`",
        "- DB developer: `src/db.ts`",
        "- Test engineer: 5 tests in `tests/users.test.ts`",
        "- QA runs the tests; Security checks the change; Review and you approve it; DevOps commits it",
        "",
        "## Estimate",
        f"About 42,000 tokens, ${money(ESTIMATED_COST)}. Your cap is ${money(cap)} per run.",
        "",
    ]
    return "\n".join(lines)


def _diff_lines(before: str, after: str) -> list[tuple[str, str, int | None, int | None]]:
    a = [] if before == "" else before.split("\n")
    b = [] if after == "" else after.split("\n")
    n, m = len(a), len(b)
    L = [[0] * (m + 1) for _ in range(n + 1)]
    for i in range(n - 1, -1, -1):
        for j in range(m - 1, -1, -1):
            L[i][j] = L[i + 1][j + 1] + 1 if a[i] == b[j] else max(L[i + 1][j], L[i][j + 1])
    ops = []
    i = j = 0
    while i < n or j < m:
        if i < n and j < m and a[i] == b[j]:
            ops.append(("same", a[i], i + 1, j + 1)); i += 1; j += 1
        elif j < m and (i >= n or L[i][j + 1] >= L[i + 1][j]):
            ops.append(("add", b[j], None, j + 1)); j += 1
        else:
            ops.append(("del", a[i], i + 1, None)); i += 1
    return ops


def unified_diff(path: str, before: str | None, after: str, context: int = 2) -> str:
    """web/src/lib/diff.ts unifiedDiff, line for line."""
    ops = _diff_lines(before or "", after)
    changed = [kind != "same" for kind, *_ in ops]

    def keep(k: int) -> bool:
        return any(0 <= k + d < len(ops) and changed[k + d] for d in range(-context, context + 1))

    out = ["--- /dev/null" if before is None else f"--- a/{path}", f"+++ b/{path}"]
    last = -2
    for k, (kind, text, old, new) in enumerate(ops):
        if not keep(k):
            continue
        if k != last + 1:
            out.append(f"@@ line {new or old or 1} @@")
        out.append(("+" if kind == "add" else "-" if kind == "del" else " ") + text)
        last = k
    return "\n".join(out)


def commit_sha(run_id: str) -> str:
    """mockRunEngine.ts commitSha: FNV-1a over the run ID's characters (IDs are ASCII)."""
    h = 2166136261
    for ch in run_id:
        h = ((h ^ ord(ch)) * 16777619) & 0xFFFFFFFF
    return f"{h:08x}"[:7]


def round2(x: float) -> float:
    """Math.round(x * 100) / 100."""
    return math.floor(x * 100 + 0.5) / 100
