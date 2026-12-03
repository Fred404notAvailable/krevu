"""Phase 5, Step 3: the four loop counters and the overall cap on Developer rounds."""

from __future__ import annotations

from graph_harness import Harness, failing_report
from test_graph import finish


def exhausted(h: Harness) -> dict:
    return h.wait_type("rounds.exhausted")["payload"]


def test_gate_2_shows_all_four_counters_and_the_rounds_used(tmp_path):
    h = Harness(tmp_path)
    h.start()
    assert h.answer("approve")
    h.gate(2)
    c = h.wait_type("review.opened")["payload"]["counters"]
    assert {k: c[k] for k in ("heal", "security", "review", "changes")} == {"heal": 0, "security": 0, "review": 0, "changes": 0}
    assert c["developerCap"] == 12
    waves = h.run.state().waves
    assert c["developer"] == waves == len(h.run.state().dev_history)
    assert [r["kind"] for r in h.run.state().dev_history] == ["plan"] * waves
    assert "rounds.exhausted" not in h.types()


def test_a_heal_loop_that_never_passes_hits_the_cap_and_hands_back_with_the_history(tmp_path):
    h = Harness(tmp_path)
    h.settings = {"maxDeveloperRounds": 4, "maxHealAttempts": 5}
    h.tools.test_reports = [failing_report()]
    h.start()
    assert h.answer("approve")
    p = exhausted(h)
    assert p["counters"]["developer"] == 4 == p["counters"]["developerCap"]
    assert [r["round"] for r in p["history"]] == [1, 2, 3, 4]
    kinds = [r["kind"] for r in p["history"]]
    assert "heal" in kinds and kinds[0] == "plan"
    assert p["counters"]["heal"] == kinds.count("heal") < 5        # the cap came before the heal limit
    assert "4 Developer rounds" in p["detail"]
    h.wait(lambda ev: h.run.waiting())
    assert not h.run.retry_with_hint("try once more")              # no retry past the cap
    assert "heal.exhausted" not in h.types()
    h.run.stop()
    finish(h, "run.stopped")
    # No Developer round ran after the hand-back.
    after = h.types()[h.types().index("rounds.exhausted"):]
    assert "heal.attempt" not in after and "agent.started" not in after


def test_the_cap_counts_every_kind_of_round(tmp_path):
    h = Harness(tmp_path)
    h.settings = {"maxDeveloperRounds": 1}
    h.tools.test_reports = [failing_report()]
    h.start()
    assert h.answer("approve")
    p = exhausted(h)
    # One wave of the plan used the only round; the rest of the plan never ran.
    assert p["counters"]["developer"] == 1 and [r["kind"] for r in p["history"]] == ["plan"]
    h.run.stop()
    finish(h, "run.stopped")
