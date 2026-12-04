"""Phase 5, Step 4: Gate 2 complete. A critical finding must be acknowledged before Approve."""

from __future__ import annotations

from graph_harness import Harness
from test_graph import finish
from test_security import CRITICAL, MEDIUM, PATCH, findings_events


def stuck_critical(tmp_path) -> Harness:
    """A critical finding the Developer never fixes: after 3 security rounds Gate 2 opens with it open."""
    h = Harness(tmp_path, {"developer/secfix": PATCH})
    h.tools.scan_results = [{"findings": [CRITICAL, MEDIUM]}]
    h.start()
    assert h.answer("approve")
    h.gate(2)
    return h


def opened(h: Harness) -> list[dict]:
    return [e["payload"] for e in h.events if e["type"] == "review.opened"]


def test_gate_2_carries_the_cost_the_counters_and_the_blocking_findings(tmp_path):
    h = stuck_critical(tmp_path)
    [p] = opened(h)
    assert p["blocking"] == [CRITICAL["id"]]                 # the medium finding never blocks
    assert p["counters"]["security"] == 3 and p["cost"] > 0
    assert p["files"] == [d["path"] for d in p["diff"]]
    # The findings and the verdict are on the screen already: their own events, before the gate.
    assert findings_events(h)[-1]["findings"][0]["state"] == "open"
    assert any(e["type"] == "review.verdict" for e in h.events)


def test_approve_without_acknowledging_reopens_the_gate_and_says_why(tmp_path):
    h = stuck_critical(tmp_path)
    assert h.answer("approve", n=2)
    gate = h.gate(3)
    assert gate["kind"] == "review" and "acknowledged first" in gate["detail"] and "src/users.ts:31" in gate["detail"]
    assert h.tools.project == h.tools.baseline                # nothing was exported
    assert not [e for e in h.events if e["type"] == "gate.resolved" and e["payload"]["kind"] == "review"]


def test_acknowledging_the_critical_finding_lets_approve_through(tmp_path):
    h = stuck_critical(tmp_path)
    assert h.answer("approve", n=2, acknowledged=[CRITICAL["id"]])
    finish(h, "run.finished")
    resolved = [e["payload"] for e in h.events if e["type"] == "gate.resolved" and e["payload"]["kind"] == "review"]
    assert resolved[-1]["decision"] == "approved"
    assert resolved[-1]["acknowledged"] == [{"id": CRITICAL["id"], "reason": "Accepted in a test."}]
    assert {f["id"]: f["state"] for f in h.run.state().security_findings}[CRITICAL["id"]] == "acknowledged"


def test_an_acknowledgement_without_a_reason_does_not_count(tmp_path):
    """Phase 6: the API refuses a missing or short reason (400); the worker ignores one that got through anyway."""
    h = stuck_critical(tmp_path)
    assert h.answer("approve", n=2, acknowledged=[{"id": CRITICAL["id"], "reason": "ok"}])
    assert "acknowledged first" in h.gate(3)["detail"]
    assert h.tools.project == h.tools.baseline


def test_a_phase_5_checkpoint_with_bare_ids_still_loads():
    from krevu_worker.graph.state import RunState
    s = RunState.model_validate({"run_id": "run_x", "prompt": "p", "project_id": "prj_x", "cost_cap": 1.0, "acknowledged": ["sf_1"]})
    assert s.acknowledged == [{"id": "sf_1", "reason": ""}]


def test_leaving_the_file_out_of_the_export_needs_no_acknowledgement(tmp_path):
    h = stuck_critical(tmp_path)
    keep = [p for p in opened(h)[0]["files"] if p != CRITICAL["file"]]
    assert h.answer("approve", n=2, approved_paths=keep)
    finish(h, "run.finished")


def test_request_changes_and_reject_still_work_with_a_critical_open(tmp_path):
    h = stuck_critical(tmp_path)
    assert h.answer("reject", "Not this way.", n=2)
    finish(h, "run.failed")
    assert h.events[-1]["payload"]["reason"] == "rejected"
