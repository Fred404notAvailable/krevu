"""Phase 5, Step A: packages the plan declares, shown at Gate 1, installed only through deps.add."""

from __future__ import annotations

import copy

from graph_harness import Harness
from krevu_worker.fake import script as S

ZOD = {"name": "zod", "version": "3.23.8", "manager": "npm", "reason": "Validates request bodies."}


def plan_with_packages() -> dict:
    plan = copy.deepcopy(S.PLAN)
    plan["tasks"][2]["packages"] = [ZOD]           # routes
    return plan


def test_gate_1_lists_the_packages_so_the_person_approves_them(tmp_path):
    h = Harness(tmp_path, {"architect/plan": [{"json": plan_with_packages()}]})
    h.start()
    h.gate()
    md = next(e for e in h.events if e["type"] == "plan.proposed")["payload"]["markdown"]
    assert "## Packages to install" in md
    assert "- `zod@3.23.8` (npm, task routes): Validates request bodies." in md


def test_the_developer_can_install_a_listed_package_and_nothing_else(tmp_path):
    script = {"architect/plan": [{"json": plan_with_packages()}],
              "developer/task:routes": [
                  {"tool_calls": [{"name": "deps_add", "arguments": {"name": "zod", "version": "3.23.8", "manager": "npm"}},
                                  {"name": "deps_add", "arguments": {"name": "zodd", "version": "3.23.8", "manager": "npm"}},
                                  {"name": "deps_add", "arguments": {"name": "left-pad", "version": "1.3.0", "manager": "npm"}}]},
                  {"tool_calls": [{"name": "finish", "arguments": {"summary": "routes"}}]}]}
    h = Harness(tmp_path, script)
    h.start()
    assert h.answer("approve")
    h.gate(2)
    assert h.tools.installed == ["zod@3.23.8"]
    calls = [c for c in h.model_calls("developer") if c["step"] == "task:routes"]
    # Only this task, which lists a package, gets the tool; its brief names the package.
    assert any(t["function"]["name"] == "deps_add" for t in calls[0]["tools"])
    assert "Packages you may install with deps_add (exactly these):\n- zod 3.23.8 (npm)" in calls[0]["messages"][1]["content"]
    db_calls = [c for c in h.model_calls("developer") if c["step"] == "task:db"]
    assert not any(t["function"]["name"] == "deps_add" for t in db_calls[0]["tools"])
    refusals = [m["content"] for m in calls[1]["messages"] if m["role"] == "tool" and "refused" in m["content"]]
    assert len(refusals) == 2
    progress = [e["payload"]["message"] for e in h.events if e["type"] == "agent.progress" and e["payload"]["agent"] == "developer"]
    assert "Installed zod@3.23.8" in progress
    assert any(p.startswith("Refused: install zodd@3.23.8") for p in progress)
