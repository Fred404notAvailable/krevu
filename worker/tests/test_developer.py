"""Step 3: the Developer (a coordinator and four sub-agents) on the scripted model, through an
in-memory sandbox that applies the API's write rules (graph_harness.FakeTools)."""

from __future__ import annotations

import json

from graph_harness import Harness
from test_graph import finish
from krevu_worker.agents import developer
from krevu_worker.fake import demo


def to_review(h: Harness) -> None:
    h.start()
    assert h.answer("approve")
    h.gate(2)


def dev_events(h: Harness, type_: str) -> list[dict]:
    return [e["payload"] for e in h.events if e["type"] == type_ and e["payload"].get("agent") == "developer"]


def test_the_plan_runs_in_waves_with_parallel_tasks_and_every_file_lands_in_the_sandbox(tmp_path):
    h = Harness(tmp_path)
    to_review(h)
    # db and auth have no dependency: one wave, in parallel. routes waits for both; tests for routes.
    waves = [p["message"] for p in dev_events(h, "agent.progress") if p["message"].startswith("Wave ")]
    assert waves == ["Wave 1: db, auth in parallel", "Wave 2: routes", "Wave 3: tests"]
    started = [(p["subagent"], p["step"]) for p in dev_events(h, "agent.started") if p.get("subagent")]
    assert set(started[:2]) == {("db", "Users table and queries"), ("api_backend", "JWT middleware")}    # either order
    assert started[2:] == [("api_backend", "Users routes"), ("test_engineer", "Tests for users and auth")]
    assert h.tools.sandbox["src/db.ts"] == demo.DB
    assert h.tools.sandbox["src/users.ts"] == demo.USERS_V1
    assert h.tools.sandbox["src/server.ts"] == demo.SERVER_AFTER
    assert h.tools.sandbox["tests/users.test.ts"] == demo.TESTS
    assert h.tools.project["src/server.ts"] == demo.SERVER_BEFORE        # the project itself is untouched
    # Every write is a file.changed with the sub-agent, for the screens.
    changed = {e["payload"]["path"]: e["payload"] for e in h.events if e["type"] == "file.changed"}
    assert changed["src/server.ts"]["before"] == demo.SERVER_BEFORE and changed["src/server.ts"]["after"] == demo.SERVER_AFTER
    assert changed["src/db.ts"]["before"] is None and changed["src/db.ts"]["subagent"] == "db"
    # Each sub-agent's writes carried its task and its sub-agent to the gate.
    writes = [r for r in h.tools.requests if r["tool"] == "fs.write"]
    assert {(r["arguments"]["path"], r["arguments"]["taskId"], r["subagent"]) for r in writes} >= {
        ("src/db.ts", "db", "db"), ("src/auth.ts", "auth", "api_backend"), ("src/users.ts", "routes", "api_backend"),
        ("tests/users.test.ts", "tests", "test_engineer")}
    # The quick check ran after each task.
    assert sum(r["tool"] == "check.run" for r in h.tools.requests) == 4


def test_tasks_of_one_wave_run_at_the_same_time(tmp_path):
    h = Harness(tmp_path)
    h.tools.slow_writes = 0.3
    to_review(h)
    db = next(r for r in h.tools.requests if r["tool"] == "fs.write" and r["arguments"]["path"] == "src/db.ts")
    auth = next(r for r in h.tools.requests if r["tool"] == "fs.write" and r["arguments"]["path"] == "src/auth.ts")
    assert abs(db["at"] - auth["at"]) < 0.25           # both were writing while the other slept


def test_a_write_outside_the_tasks_files_is_denied_and_the_denial_is_fed_back(tmp_path):
    script = {"developer/task:db": [
        {"tool_calls": [{"name": "fs_write", "arguments": {"path": "package.json", "content": "{}"}}]},
        {"tool_calls": [{"name": "fs_write", "arguments": {"path": "src/db.ts", "content": demo.DB}}]},
        {"tool_calls": [{"name": "finish", "arguments": {"summary": "db done"}}]}]}
    h = Harness(tmp_path, script)
    to_review(h)
    assert "package.json" not in h.tools.sandbox or h.tools.sandbox["package.json"] == h.tools.project.get("package.json")
    calls = h.model_calls("developer")
    second = [c for c in calls if c["step"] == "task:db"][1]
    fed = second["messages"][-1]
    assert fed["role"] == "tool" and "refused (denied)" in fed["content"] and "not in this task's filesAllowed" in fed["content"]
    assert f"<<<KREVU_DATA {h.run.nonce}" in fed["content"]
    assert any("Refused: fs.write package.json" in p["message"] for p in dev_events(h, "agent.progress"))


def test_two_parallel_tasks_sharing_a_file_stop_the_run_before_any_write(tmp_path, monkeypatch):
    plan = json.loads(json.dumps(demo_plan()))
    plan["tasks"][1]["filesAllowed"] = ["src/auth.ts", "src/db.ts"]         # auth runs with db and lists its file
    # The Architect and Gate 1 refuse such a plan (plan_rules). The run-time check is the second line,
    # for a plan that got past them some other way: switch the first line off for this test.
    from krevu_worker import contract_io
    monkeypatch.setattr(contract_io, "plan_problems", lambda p: [])
    h = Harness(tmp_path, {"architect/plan": [{"json": plan}]})
    h.start()
    assert h.answer("approve")
    finish(h, "run.failed")
    failed = h.events[-1]["payload"]
    assert failed["reason"] == "agent-failed"
    assert "tasks db and auth run in parallel and both list src/db.ts" in failed["message"]
    assert not [r for r in h.tools.requests if r["tool"] in ("fs.write", "fs.patch", "fs.delete")]


def test_a_failing_quick_check_is_fed_back_up_to_two_retries(tmp_path):
    h = Harness(tmp_path, {"developer/task:db": [
        {"tool_calls": [{"name": "fs_write", "arguments": {"path": "src/db.ts", "content": "export const = ;\n"}}]},
        {"tool_calls": [{"name": "finish", "arguments": {"summary": "db"}}]},
        {"tool_calls": [{"name": "fs_write", "arguments": {"path": "src/db.ts", "content": demo.DB}}]},
        {"tool_calls": [{"name": "finish", "arguments": {"summary": "db fixed"}}]}]})
    h.tools.check_results = {"src/db.ts": lambda content: (1, "src/db.ts: SyntaxError: Unexpected token '='") if "const =" in content else (0, "")}
    to_review(h)
    db_calls = [c for c in h.model_calls("developer") if c["step"] == "task:db"]
    assert any("The project's build check failed" in str(m.get("content")) for m in db_calls[2]["messages"])
    assert h.tools.sandbox["src/db.ts"] == demo.DB


def test_the_developer_has_thinking_off_and_small_max_tokens(tmp_path):
    h = Harness(tmp_path)
    to_review(h)
    calls = h.model_calls("developer")
    assert calls and all(c["thinking"] is False and c["max_tokens"] <= 16000 for c in calls)
    assert all(c["tools"] for c in calls)


def demo_plan() -> dict:
    from krevu_worker.fake import script as S
    return S.PLAN
