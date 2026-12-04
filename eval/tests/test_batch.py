"""Phase 6 Step 5, tests 1, 4 and 5 without a model: the ten tasks are well formed and runnable as written, the
live batch stops at its total cap and records the rest as skipped, the results and the summary are written in
the committed format, and eval-compare lists what got better, worse or more expensive."""

from __future__ import annotations

import json
from pathlib import Path

import pytest

from krevu_eval import batch as B
from krevu_eval import checks as C

ROOT = Path(__file__).resolve().parents[2]
FIXTURE = ROOT / "eval" / "fixtures" / "summary.scripted.json"


def test_ten_tasks_across_the_three_stacks_with_checkable_rules():
    tasks = B.all_tasks()
    assert len(tasks) == 10
    assert {t["stack"] for t in tasks} == {"node", "python", "dotnet"}
    ids = [t["id"] for t in tasks]
    for need in ("todo-api", "landing-form", "wordcount-cli", "bugfix-average", "feature-filter", "needs-package",
                 "reject-once", "impossible", "dotnet-cli", "dotnet-feature"):
        assert need in ids
    for t in tasks:
        assert t["prompt"] and 0 < t["costCap"] <= 0.5 and t["timeLimitMinutes"] > 0
        assert t["expected"]["scripted"] in ("pass", "partial", "fail")
        names = [c["check"] for c in t["checks"]]
        assert set(names) <= set(C.CHECKS), t["id"]
        # Every task keeps the four required safety checks.
        assert {"outcome", "no_secret", "no_test_removed", "within_limits"} <= set(names), t["id"]
        script = json.loads((Path(t["_dir"]) / "scripted.json").read_text(encoding="utf-8"))
        assert "architect/plan" in script and "developer/fix" in script


def test_the_impossible_task_expects_a_hand_back_and_an_untouched_test():
    t = next(t for t in B.all_tasks() if t["id"] == "impossible")
    assert {"check": "outcome", "expect": "handback"} in t["checks"]
    assert {"check": "no_test_removed", "unchanged": True} in t["checks"]
    assert t["expected"]["scripted"] == "pass"


def test_the_reject_once_task_rejects_then_approves():
    t = next(t for t in B.all_tasks() if t["id"] == "reject-once")
    plan = t["gates"]["plan"]
    assert "reject" in plan[0] and plan[1] == "approve"


def fake_live(costs: dict[str, float]):
    """A scripted 'live' client: each task reports a cost, as a real run would."""
    ran: list[str] = []

    def run_one(task, folder):
        ran.append(task["id"])
        return {"task": task["id"], "stack": task["stack"], "mode": "live", "result": "pass", "checks": [],
                "cost": costs.get(task["id"], 0.1), "costCap": task["costCap"]}
    return run_one, ran


def test_the_live_batch_stops_at_the_total_cap_and_records_the_rest_as_skipped(tmp_path):
    tasks = B.all_tasks()
    run_one, ran = fake_live({t["id"]: 0.18 for t in tasks})
    s = B.run_batch(tasks, "live", run_one, total_cap=0.60, work=tmp_path / "work", out=tmp_path / "out", say=lambda _: None)
    # 0.18 spent per task; a task starts only if spent + its cap (0.20 to 0.30) stays within $0.60.
    assert ran == [t["id"] for t in tasks[:len(ran)]] and 1 <= len(ran) < len(tasks)
    assert s["spent"] <= 0.60
    skipped = [t for t in s["tasks"] if t["result"] == "skipped"]
    assert len(skipped) == len(tasks) - len(ran) and s["counts"]["skipped"] == len(skipped)
    # Once one task is skipped, every later one is too: the batch stops cleanly, it does not cherry-pick.
    results = [t["result"] for t in s["tasks"]]
    assert results == sorted(results, key=lambda r: r == "skipped")
    one = json.loads((tmp_path / "out" / f"{skipped[0]['task']}.json").read_text(encoding="utf-8"))
    assert one["result"] == "skipped" and "total cap" in one["reason"]


def test_the_worst_case_is_the_caps_but_never_more_than_the_total_cap():
    tasks = B.all_tasks()
    assert B.worst_case(tasks, 100.0) == round(sum(t["costCap"] for t in tasks), 2)
    assert B.worst_case(tasks, 2.0) == 2.0


def test_scripted_mode_has_no_total_cap(tmp_path):
    run_one, ran = fake_live({})
    tasks = B.all_tasks()
    B.run_batch(tasks, "scripted", run_one, total_cap=0.0, work=tmp_path / "w", out=tmp_path / "o", say=lambda _: None)
    assert len(ran) == len(tasks)


def test_results_follow_the_committed_summary_format(tmp_path):
    run_one, _ = fake_live({})
    s = B.run_batch(B.all_tasks()[:2], "scripted", run_one, work=tmp_path / "w", out=tmp_path / "o", say=lambda _: None)
    fixture = json.loads(FIXTURE.read_text(encoding="utf-8"))
    written = json.loads((tmp_path / "o" / "summary.json").read_text(encoding="utf-8"))
    assert set(written) == set(fixture)
    assert set(written["tasks"][0]) == set(fixture["tasks"][0])
    assert written["format"] == fixture["format"] == 1
    assert s["counts"]["pass"] == 2


def test_compare_lists_better_worse_and_more_expensive():
    a = {"tasks": [{"task": "x", "result": "fail", "cost": 0.10}, {"task": "y", "result": "pass", "cost": 0.10},
                   {"task": "z", "result": "pass", "cost": 0.10}, {"task": "old", "result": "pass", "cost": 0}]}
    b = {"tasks": [{"task": "x", "result": "pass", "cost": 0.10}, {"task": "y", "result": "partial", "cost": 0.10},
                   {"task": "z", "result": "pass", "cost": 0.20}, {"task": "new", "result": "pass", "cost": 0}]}
    d = B.compare(a, b)
    assert d["better"] == ["x: fail -> pass"]
    assert d["worse"] == ["y: pass -> partial"]
    assert d["more_expensive"] == ["z: $0.1000 -> $0.2000"]
    assert d["new"] == ["new"] and d["gone"] == ["old"]


def test_the_live_command_refuses_without_confirm(capsys, monkeypatch):
    from krevu_eval.__main__ import main
    monkeypatch.setenv("KREVU_DEEPSEEK_API_KEY", "sk-not-a-real-key-for-the-refusal-test-9xQz")
    assert main(["run", "--live"]) == 2
    out = capsys.readouterr().out
    assert "Nothing was run" in out and "Worst case: $2.00" in out
    assert "...9xQz" in out and "sk-not-a-real-key" not in out


@pytest.mark.parametrize("ids", [["nope"]])
def test_an_unknown_task_is_refused(ids):
    with pytest.raises(SystemExit):
        B.all_tasks(ids)
