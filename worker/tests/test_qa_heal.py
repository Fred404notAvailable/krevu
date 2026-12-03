"""Step 4: QA as a node and the real heal loop, on the scripted model and the in-memory sandbox
(graph_harness.FakeTools answers test.run from test_reports)."""

from __future__ import annotations

from graph_harness import Harness, failing_report, passing_report
from krevu_worker.fake import demo
from krevu_worker.fake import script as S
from test_graph import finish


def to_qa(h: Harness) -> None:
    h.start()
    assert h.answer("approve")


def heal_events(h: Harness, type_: str = "heal.attempt") -> list[dict]:
    return [e["payload"] for e in h.events if e["type"] == type_]


def variant(i: int) -> list[dict]:
    """A fix attempt that writes a different users.ts each time (no stuck loop)."""
    return [{"tool_calls": [{"name": "fs_write", "arguments": {"path": "src/users.ts", "content": demo.USERS_V1 + f"// attempt {i}\n"}}]},
            {"tool_calls": [{"name": "finish", "arguments": {"summary": f"attempt {i}"}}]}]


def test_qa_fails_once_then_passes_after_one_heal_attempt(tmp_path):
    h = Harness(tmp_path)
    h.tools.test_reports = [failing_report(), passing_report()]
    to_qa(h)
    h.answer("approve", n=2)
    finish(h)
    attempts = heal_events(h)
    assert len(attempts) == 1
    a = attempts[0]
    assert (a["attempt"], a["max"], a["path"]) == (1, 5, "src/users.ts")
    assert "+    if (!findUser(id)) {" in a["diff"]
    assert h.tools.sandbox["src/users.ts"] == demo.USERS_FIXED          # the one fix was applied
    types = h.types()
    assert types.index("tests.failed") < types.index("heal.attempt") < types.index("tests.passed")
    failed = next(e["payload"] for e in h.events if e["type"] == "tests.failed")
    assert failed["failed"]["name"] == "users.delete" and "expected 404" in failed["failed"]["message"]
    # The fix task got the failure as data, and could write the failing test's file and the plan's files.
    fix = [c for c in h.model_calls("developer") if c["step"] == "fix"][0]
    brief = fix["messages"][1]["content"]
    assert f"<<<KREVU_DATA {h.run.nonce}" in brief and "expected 404 for an unknown user" in brief
    assert "- tests/users.test.ts" in brief and "- src/users.ts" in brief
    patch = next(r for r in h.tools.requests if r["tool"] == "fs.patch")
    assert patch["arguments"]["taskId"] == "fix-1" and patch["subagent"] == "api_backend"
    assert next(e["payload"] for e in h.events if e["type"] == "run.finished")["stats"]["testsPassing"] == 5


def test_qa_fails_every_time_and_the_loop_stops_at_five_and_hands_back(tmp_path):
    h = Harness(tmp_path, {"developer/fix": [a for i in range(1, 7) for a in variant(i)]})
    h.tools.test_reports = [failing_report()]
    to_qa(h)
    h.wait_type("heal.exhausted")
    h.wait(lambda ev: h.run.waiting())
    assert [a["attempt"] for a in heal_events(h)] == [1, 2, 3, 4, 5]
    ex = heal_events(h, "heal.exhausted")[0]
    assert (ex["attempts"], ex["reason"]) == (5, "limit")
    assert ex["failing"] == ["users.delete"] and "expected 404" in ex["log"]
    assert "// attempt 5" in ex["lastDiff"]
    assert h.run.state().status == "handback"
    assert sum(e["type"] == "tests.started" for e in h.events) == 6        # the first run and one after each attempt
    h.run.stop()
    finish(h, "run.stopped")


def test_a_stuck_loop_stops_early_and_says_so(tmp_path):
    # The default fix patches users.ts once; after that its patch finds nothing to change, so attempts
    # 2 and 3 make no change and the same failure repeats: stuck at 3, before the limit.
    h = Harness(tmp_path)
    h.tools.test_reports = [failing_report()]
    to_qa(h)
    h.wait_type("heal.exhausted")
    ex = heal_events(h, "heal.exhausted")[0]
    assert ex["reason"] == "stuck" and ex["attempts"] == 3
    assert "gave the same failure and made the same change" in ex["detail"]
    assert [a["attempt"] for a in heal_events(h)] == [1, 2, 3]
    assert heal_events(h)[2]["diff"] == "(no change)"
    h.run.stop()
    finish(h, "run.stopped")


def test_stop_healing_hands_back_and_retry_with_a_hint_goes_on_counting(tmp_path):
    h = Harness(tmp_path, {"developer/fix": [a for i in range(1, 9) for a in variant(i)]})
    h.tools.test_reports = [failing_report()]
    to_qa(h)
    h.wait_type("heal.attempt")
    h.run.stop_healing()
    h.wait_type("heal.stopped")
    h.wait(lambda ev: h.run.waiting())
    stopped = heal_events(h, "heal.stopped")[0]
    assert stopped["failing"] == ["users.delete"]
    n = len(heal_events(h))
    assert stopped["attempt"] == n and n <= 2                      # the attempt in progress finished, no more began
    # Retry with a hint: one more attempt, numbered after the others, carrying the hint.
    assert h.run.retry_with_hint("Answer 404 before checking who asks.")
    h.wait(lambda ev: len(heal_events(h)) == n + 1)
    retry = heal_events(h)[-1]
    assert retry["attempt"] == n + 1 and retry["hint"] == "Answer 404 before checking who asks."
    progress = [e["payload"]["message"] for e in h.events if e["type"] == "agent.progress" and e["payload"]["agent"] == "qa"]
    assert 'Retrying with your hint: "Answer 404 before checking who asks."' in progress
    fix = [c for c in h.model_calls("developer") if c["step"] == "fix"]
    briefs = [c["messages"][1]["content"] for c in fix if "hint from the person" in c["messages"][1]["content"]]
    assert briefs and f"<<<KREVU_DATA {h.run.nonce}" in briefs[0] and "Answer 404 before checking who asks." in briefs[0]
    assert not h.run.retry_with_hint("again")                      # not at a hand-back now
    h.run.stop()
    finish(h, "run.stopped")


def test_retry_after_the_limit_is_attempt_six(tmp_path):
    h = Harness(tmp_path, {"developer/fix": [a for i in range(1, 9) for a in variant(i)]})
    h.tools.test_reports = [failing_report()] * 6 + [passing_report()]
    to_qa(h)
    h.wait_type("heal.exhausted")
    h.wait(lambda ev: h.run.waiting())
    assert h.run.retry_with_hint("Try harder.")
    h.gate(2)
    assert [a["attempt"] for a in heal_events(h)] == [1, 2, 3, 4, 5, 6]
    assert h.types().count("tests.passed") == 1


def test_a_fix_that_deletes_or_skips_a_test_is_flagged(tmp_path):
    names = list(S.TEST_NAMES)
    h = Harness(tmp_path, {"developer/fix": [
        {"tool_calls": [{"name": "fs_patch", "arguments": {"path": "tests/users.test.ts", "edits": [
            {"find": "test('users.delete'", "replace": "test.skip('users.delete'"}]}}]},
        {"tool_calls": [{"name": "finish", "arguments": {"summary": "skipped the failing test"}}]}]})
    h.tools.test_reports = [failing_report(), passing_report([n for n in names if n != "users.list"]) | {"skipped": ["users.delete"]}]
    to_qa(h)
    h.gate(2)
    flagged = h.run.state().flagged_tests
    assert "users.delete: skipped" in flagged
    assert "users.list: removed (it was in the first test run)" in flagged


def test_deleting_a_test_the_plan_asks_to_remove_is_not_flagged(tmp_path):
    plan = {**S.PLAN, "tasks": [dict(t) for t in S.PLAN["tasks"]]}
    plan["tasks"][3] = {**plan["tasks"][3], "description": "Rewrite the tests; remove users.list, which tests nothing."}
    h = Harness(tmp_path, {"architect/plan": [{"json": plan}]})
    names = [n for n in S.TEST_NAMES if n != "users.list"]
    h.tools.test_reports = [passing_report(list(S.TEST_NAMES)), passing_report(names)]
    to_qa(h)
    h.gate(2)
    assert h.run.state().flagged_tests == []


def test_qa_reports_the_tests_by_name_for_the_screens(tmp_path):
    h = Harness(tmp_path)
    h.tools.test_reports = [failing_report(), passing_report()]
    to_qa(h)
    h.gate(2)
    failed = next(e["payload"] for e in h.events if e["type"] == "tests.failed")
    assert {r["name"]: r["status"] for r in failed["results"]}["users.delete"] == "fail"
    passed = next(e["payload"] for e in h.events if e["type"] == "tests.passed")
    assert [r["status"] for r in passed["results"]] == ["pass"] * 5
    assert any(e["type"] == "log.line" and e["payload"].get("agent") == "qa" and e["payload"]["text"].startswith("$ npm test") for e in h.events)
    assert not h.model_calls("qa")                                   # QA reads the result; it calls no model
