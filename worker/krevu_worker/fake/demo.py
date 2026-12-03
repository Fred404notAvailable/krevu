"""The demo project the real API creates, and the code the scripted Developer writes into it.

Phase 4 runs the demo in the Docker sandbox, offline, so it has no dependencies: Node 24 runs
TypeScript directly (type stripping) and node:test runs the tests (TAP). The scripted run tells
the mock's story: the plan's four tasks, the first users.ts answers 200 for an unknown user,
QA's users.delete test fails ("expected 404"), one heal attempt fixes it, 5 of 5 pass.

The demo's files live in contracts/demo-project.json (the API's ProjectService reads it too), and the
story's code in contracts/demo-story.json (the web mock keeps a checked copy).
"""

from __future__ import annotations

import json
from pathlib import Path

DEMO_FILES: dict[str, str] = json.loads((Path(__file__).resolve().parents[3] / "contracts" / "demo-project.json").read_text(encoding="utf-8"))
SERVER_BEFORE = DEMO_FILES["src/server.ts"]

_STORY = json.loads((Path(__file__).resolve().parents[3] / "contracts" / "demo-story.json").read_text(encoding="utf-8"))

DB: str = _STORY["files"]["src/db.ts"]
AUTH: str = _STORY["files"]["src/auth.ts"]
USERS_V1: str = _STORY["users"]["v1"]
#: A heal attempt that still fails (the 404 check after the 403 check): the mock's second attempt.
USERS_PARTIAL: str = _STORY["users"]["partial"]
USERS_FIXED: str = _STORY["users"]["fixed"]
SERVER_AFTER: str = _STORY["files"]["src/server.ts"]
TESTS: str = _STORY["files"]["tests/users.test.ts"]
#: The heal's patch: the one change from USERS_V1 to USERS_FIXED.
HEAL_FIND: str = _STORY["heal"]["find"]
HEAL_REPLACE: str = _STORY["heal"]["replace"]
TEST_NAMES: list[str] = list(_STORY["tests"])
FAILING_TEST: dict[str, str] = dict(_STORY["failingTest"])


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
