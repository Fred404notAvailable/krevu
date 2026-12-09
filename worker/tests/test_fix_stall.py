"""After the first real run (2026-12-06): Review's verdict rule, the fix tasks' larger call budget, and a fix task
that runs out of calls handing back instead of failing the run. All on the scripted model."""

from __future__ import annotations

from graph_harness import Harness, failing_report, passing_report
from krevu_worker.agents import developer as developer_agent
from krevu_worker.fake import demo
from test_graph import finish
from test_review import ALL_MET, FINISH, answer, to_gate2, verdicts

READ_FOREVER = {"tool_calls": [{"name": "fs_read", "arguments": {"path": "src/db.ts"}}]}


def edit_then_read_forever(path: str, content: str) -> list[dict]:
    """A fix that edits one file and then keeps reading, never calling finish (the last answer repeats)."""
    return [{"tool_calls": [{"name": "fs_write", "arguments": {"path": path, "content": content}}]}, READ_FOREVER]


def calls(h: Harness, step: str) -> int:
    return sum(c["step"] == step for c in h.model_calls("developer"))


# ------------------------------------------------------------------ Review: unclear and minor never start a fix round

def test_unclear_checks_and_minor_comments_alone_approve_whatever_the_model_says(tmp_path):
    unclear = [dict(a) for a in ALL_MET]
    unclear[1] = {"id": "c2", "status": "unclear", "note": "package.json is not in the diff."}
    minor = [{"severity": "minor", "text": "PATCH ignores the body.", "file": "src/db.ts", "line": 1},
             {"severity": "nit", "text": "Rename the test.", "file": "src/db.ts", "line": 1}]
    h = Harness(tmp_path, {"review/review": [answer(unclear, minor, verdict="changes_requested")]})
    gate = to_gate2(h)
    [v] = verdicts(h)
    assert v["verdict"] == "approve"
    assert v["summary"].startswith("No check is unmet and no comment is above minor, so no fix round; 1 check is unclear")
    assert calls(h, "revfix") == 0 and h.run.state().review_rounds == 0
    assert gate["kind"] == "review"                                   # the person judges the unclear check
    assert [a["status"] for a in v["acceptance"]].count("unclear") == 1


def test_a_major_comment_still_asks_for_changes(tmp_path):
    major = [{"severity": "major", "text": "Deleting a user skips the auth check.", "file": "src/db.ts", "line": 1}]
    h = Harness(tmp_path, {"review/review": [answer(comments=major), answer()], "developer/revfix": FINISH})
    to_gate2(h)
    assert [v["verdict"] for v in verdicts(h)] == ["request_changes", "approve"]
    assert h.run.state().review_rounds == 1


# ------------------------------------------------------------------ the call budgets

def test_fix_tasks_get_more_calls_than_plan_tasks():
    assert developer_agent.turns_for("db") == developer_agent.MAX_TURNS == 16
    for tid in ("fix-1", "fix-sec-2", "changes-rev-1", "changes-3"):
        assert developer_agent.turns_for(tid) == developer_agent.FIX_MAX_TURNS == 20


def test_a_plan_task_that_runs_out_of_calls_still_fails_the_run(tmp_path):
    h = Harness(tmp_path, {"developer/task:db": [READ_FOREVER]})
    h.start()
    assert h.answer("approve")
    finish(h, "run.failed")
    assert "did not finish task db within 16 model calls" in h.events[-1]["payload"]["message"]


# ------------------------------------------------------------------ a stalled fix hands back, its edits undone

def test_a_review_fix_that_runs_out_of_calls_goes_back_to_gate_2_with_its_edits_undone(tmp_path):
    not_met = [dict(a) for a in ALL_MET]
    not_met[0] = {"id": "c1", "status": "not_met", "note": "findUser crashes on an unknown id."}
    h = Harness(tmp_path, {"review/review": [answer(not_met)],
                           "developer/revfix": edit_then_read_forever("src/db.ts", "export const broken = true;\n")})
    h.start()
    assert h.answer("approve")
    before = None
    h.wait_type("review.verdict")
    before = dict(h.tools.sandbox or {}).get("src/db.ts")
    gate = h.gate(2)
    assert calls(h, "revfix") == 20
    assert h.tools.sandbox["src/db.ts"] == before                    # the unfinished edit was undone
    assert "could not finish the Review agent's changes within 20 model calls" in gate["detail"]
    assert "run.failed" not in h.types()
    assert h.types().count("tests.started") == 1                      # straight to Gate 2: nothing new to test
    assert h.run.state().review_rounds == 1 and h.run.state().fix_stalled is None
    # The person can still approve what was tested.
    assert h.answer("approve", n=2, commit="skip")
    finish(h)


def test_a_heal_attempt_that_runs_out_of_calls_hands_back_like_healing_out_of_attempts(tmp_path):
    h = Harness(tmp_path, {"developer/fix": edit_then_read_forever("src/users.ts", demo.USERS_V1 + "// half done\n")})
    h.tools.test_reports = [failing_report(), passing_report()]
    h.start()
    assert h.answer("approve")
    ex = h.wait_type("heal.exhausted")["payload"]
    assert ex["reason"] == "limit" and "used its 20 model calls without finishing" in ex["detail"]
    h.wait(lambda ev: h.run.waiting())
    assert "// half done" not in h.tools.sandbox["src/users.ts"]
    assert "run.failed" not in h.types()
    assert h.run.state().status == "handback"


def test_the_persons_changes_that_run_out_of_calls_go_back_to_gate_2(tmp_path):
    h = Harness(tmp_path, {"developer/changes": edit_then_read_forever("src/db.ts", "export const half = 1;\n")})
    to_gate2(h)
    before = h.tools.sandbox["src/db.ts"]
    assert h.answer("edit", comment="Add paging to the users list.", n=2)
    gate = h.gate(3)
    assert calls(h, "changes") == 20
    assert h.tools.sandbox["src/db.ts"] == before
    assert "could not finish the changes you asked for within 20 model calls" in gate["detail"]
    assert "run.failed" not in h.types()
