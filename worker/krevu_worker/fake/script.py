"""The simulated run's content, ported from web/src/api/mock/script.ts (and diff.ts). The files'
content comes from contracts/demo-project.json and contracts/demo-story.json, as the mock's does.

Keep the two in step: contracts/golden/*.json holds the mock's events, and the
worker tests check that the fake worker sends the same ones.
"""

from __future__ import annotations

import math
import re

from . import demo

# The story's code: contracts/demo-project.json and contracts/demo-story.json (fake/demo.py reads them).
SERVER_BEFORE = demo.SERVER_BEFORE
SERVER_AFTER = demo.SERVER_AFTER
DB = demo.DB
AUTH = demo.AUTH
USERS_V1 = demo.USERS_V1
#: The first heal attempt, which still fails, and the fix.
USERS_V2 = demo.USERS_PARTIAL
USERS_V3 = demo.USERS_FIXED
TESTS_FILE = demo.TESTS

TEST_NAMES = list(demo.TEST_NAMES)

FAILING_TEST = dict(demo.FAILING_TEST)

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
    "summary": "A users API guarded by signed tokens, on a users table (in memory in the demo), with tests.",
    "risks": ["Deleting a user who does not exist must answer 404, not crash.",
              "Tokens are signed with a development secret until JWT_SECRET is set."],
    "tasks": [
        {"id": "db", "title": "Users table and queries", "description": "A users table and the queries: find, list and delete a user.",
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
        "- A `users` table (in memory) and its queries",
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


def plan_waves(plan: dict) -> int:
    """How many waves the plan runs in: tasks whose dependencies are done run together (the mock's planWaves)."""
    done: set[str] = set()
    tasks = list(plan["tasks"])
    waves = 0
    while len(done) < len(tasks):
        wave = [t["id"] for t in tasks if t["id"] not in done and all(d in done for d in t.get("dependsOn", []))]
        if not wave:
            break
        done.update(wave)
        waves += 1
    return waves
