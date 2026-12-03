"""Step 5: Gate 2 shows the real diff; only an approval writes to the project; request changes
(at most 3 rounds); reject leaves the project as it was."""

from __future__ import annotations

import copy

from graph_harness import Harness, failing_report, passing_report
from krevu_worker.fake import demo
from test_graph import finish


def at_gate2(h: Harness) -> dict:
    h.start()
    assert h.answer("approve")
    return h.gate(2)


def opened(h: Harness, n: int = 1) -> dict:
    return [e["payload"] for e in h.events if e["type"] == "review.opened"][n - 1]


def test_gate2_shows_the_real_diff_the_tests_and_the_heal_attempts(tmp_path):
    h = Harness(tmp_path)
    h.tools.test_reports = [failing_report(), passing_report()]
    gate = at_gate2(h)
    r = opened(h)
    assert [d["path"] for d in r["diff"]] == ["src/auth.ts", "src/db.ts", "src/server.ts", "src/users.ts", "tests/users.test.ts"]
    by = {d["path"]: d for d in r["diff"]}
    assert by["src/db.ts"]["status"] == "added" and by["src/db.ts"]["added"] == len(demo.DB.splitlines())
    assert by["src/server.ts"]["status"] == "changed" and (by["src/server.ts"]["added"], by["src/server.ts"]["removed"]) == (2, 0)
    assert "+import { usersRoutes } from './users.ts';" in by["src/server.ts"]["diff"]
    assert r["tests"] == {"passed": True, "total": 5, "failed": 0, "skipped": 0}
    assert r["healAttempts"] == 1 and r["flaggedTests"] == [] and r["round"] == 1
    assert "after 1 heal attempt" in r["summary"]
    assert gate["kind"] == "review" and "Approving copies the changed files into your project" in gate["detail"]


def test_only_an_approval_writes_to_the_project_and_only_the_approved_paths(tmp_path):
    h = Harness(tmp_path)
    at_gate2(h)
    before = dict(h.tools.project)
    assert h.tools.project == before and "src/db.ts" not in h.tools.project
    h.answer("approve", n=2, approved_paths=["src/db.ts", "src/users.ts", "src/server.ts"])
    finish(h)
    assert h.tools.project["src/db.ts"] == demo.DB
    assert h.tools.project["src/server.ts"] == demo.SERVER_AFTER
    assert "src/auth.ts" not in h.tools.project and "tests/users.test.ts" not in h.tools.project
    stats = h.events[-1]["payload"]["stats"]
    assert stats["filesChanged"] == 3
    assert any(e["type"] == "log.line" and e["payload"]["text"] == "Copied 3 files into your project." for e in h.events)


def test_a_file_the_person_changed_during_the_run_is_left_alone(tmp_path):
    h = Harness(tmp_path)
    at_gate2(h)
    h.tools.project["src/server.ts"] = "// the person's own edit\n"
    h.answer("approve", n=2)
    finish(h)
    assert h.tools.project["src/server.ts"] == "// the person's own edit\n"
    assert any(e["type"] == "log.line" and e["payload"]["text"].startswith("src/server.ts: you changed it") for e in h.events)


def test_reject_leaves_the_project_as_it_was(tmp_path):
    h = Harness(tmp_path)
    at_gate2(h)
    before = copy.deepcopy(h.tools.project)
    h.answer("reject", "Not now.", n=2)
    finish(h, "run.failed")
    assert h.events[-1]["payload"]["reason"] == "rejected"
    assert h.tools.project == before
    assert not [r for r in h.tools.requests if r["tool"] == "sandbox.export"]


def test_export_is_refused_by_the_gate_without_an_approval(tmp_path):
    h = Harness(tmp_path)
    at_gate2(h)
    a = h.run.tools.call("devops", "sandbox.export", {})
    assert not a.ok and a.code == "denied" and "before you approve the changes" in a.message


def test_request_changes_goes_back_to_the_developer_up_to_three_rounds(tmp_path):
    change = lambda i: [{"tool_calls": [{"name": "fs_patch", "arguments": {"path": "src/users.ts", "edits": [
        {"find": "{ error: 'No such user.' }", "replace": "{ error: 'No such user.', round: %d }" % i}]}}]},
        {"tool_calls": [{"name": "finish", "arguments": {"summary": f"round {i}"}}]}]
    h = Harness(tmp_path, {"developer/changes": [a for i in (1, 2, 3) for a in change(i)]})
    at_gate2(h)
    for n in (1, 2, 3):
        assert h.answer("edit", f"Say which round it is ({n}).", n=n + 1)
        h.gate(n + 2)
        assert opened(h, n + 1)["round"] == n + 1
    resolved = [e["payload"] for e in h.events if e["type"] == "gate.resolved" and e["payload"]["kind"] == "review"]
    assert [r["decision"] for r in resolved] == ["changes_requested"] * 3
    tasks = [r["arguments"]["taskId"] for r in h.tools.requests if r["tool"] == "fs.patch"]
    assert tasks == ["changes-1", "changes-2", "changes-3"]
    # Each round's request reached the Developer fenced, and QA ran again after it.
    briefs = [c["messages"][1]["content"] for c in h.model_calls("developer") if c["step"] == "changes"]
    assert any(f"<<<KREVU_DATA {h.run.nonce}" in b and "Say which round it is (2)." in b for b in briefs)
    assert h.types().count("tests.started") == 4
    # A fourth round is refused: the gate opens again with approve or reject only.
    assert h.answer("edit", "One more.", n=5)
    h.gate(6)
    assert "You already asked for changes 3 times" in [e["payload"] for e in h.events if e["type"] == "gate.opened"][-1]["detail"]
    assert h.answer("approve", n=6)
    finish(h)


def test_flagged_tests_reach_gate2(tmp_path):
    h = Harness(tmp_path, {"developer/fix": [
        {"tool_calls": [{"name": "fs_patch", "arguments": {"path": "tests/users.test.ts", "edits": [
            {"find": "test('users.delete'", "replace": "test.skip('users.delete'"}]}}]},
        {"tool_calls": [{"name": "finish", "arguments": {"summary": "skipped"}}]}]})
    h.tools.test_reports = [failing_report(), passing_report() | {"skipped": ["users.delete"]}]
    gate = at_gate2(h)
    r = opened(h)
    assert r["flaggedTests"] == ["users.delete: skipped"]
    assert "removed or skipped: check them" in r["summary"] and "check them" in gate["detail"]
