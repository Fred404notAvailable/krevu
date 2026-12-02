"""Step 6: the Architect's plan rules and what the plan shows, on their own."""

from __future__ import annotations

import copy
import json

import pytest

from graph_harness import Harness
from krevu_worker.agents.architect import markdown, path_problems, plan_files, system_prompt, validate_plan
from krevu_worker.fake import script as S


def plan(**change):
    p = copy.deepcopy(S.PLAN)
    p.update(change)
    return p


def test_the_mock_plan_is_valid():
    assert validate_plan(json.dumps(S.PLAN)) == (S.PLAN, [])


@pytest.mark.parametrize("make,says", [
    (lambda p: p["tasks"][0].pop("acceptance"), "acceptance"),
    (lambda p: p.update(tasks=[]), "at least 1"),
    (lambda p: p["tasks"][0].update(subagent="infra"), "subagent"),
    (lambda p: p["tasks"][1].update(id="db"), "used twice"),
    (lambda p: p["tasks"][0].update(dependsOn=["tests"]), "cycle"),
    (lambda p: p["tasks"][0].update(dependsOn=["nope"]), "nope"),
    (lambda p: p["tasks"][1].update(filesAllowed=["src/auth.ts", "src/db.ts"]), "src/db.ts"),
    (lambda p: p["tasks"][0].update(filesAllowed=["../escape.ts"]), "relative path"),
    (lambda p: p["tasks"][0].update(filesAllowed=["C:/Windows/x.ts"]), "relative path"),
    (lambda p: p["tasks"][0].update(filesAllowed=["src\\db.ts"]), "forward slashes"),
    (lambda p: p["tasks"][0].update(filesAllowed=["/etc/passwd"]), "relative path"),
])
def test_invalid_plans_are_refused_with_the_exact_problem(make, says):
    p = copy.deepcopy(S.PLAN)
    make(p)
    got, problems = validate_plan(json.dumps(p))
    assert got is None and any(says in x for x in problems), problems


def test_tasks_that_depend_on_each_other_may_share_a_file():
    p = copy.deepcopy(S.PLAN)
    p["tasks"][3]["filesAllowed"] = ["tests/users.test.ts", "src/users.ts"]   # tests depends on routes
    assert validate_plan(json.dumps(p))[1] == []


@pytest.mark.parametrize("text", ["", "not json", "[1, 2]", '{"plan": {}}'])
def test_answers_that_are_not_a_plan(text):
    assert validate_plan(text)[0] is None


def test_files_changed_first_then_new_in_task_order():
    files = plan_files(S.PLAN, lambda f: f == "src/server.ts")
    assert [f for f, _ in files] == S.PLAN_FILES and files[0] == ("src/server.ts", True)


def test_the_markdown_shows_the_plan():
    md = markdown("Build a REST API with auth", S.PLAN, 2, plan_files(S.PLAN, lambda f: f == "src/server.ts"), 48000, 0.06, 2.0, "Use sessions.")
    assert md.startswith("# Plan: Build a REST API with auth\n\nVersion 2 · Architect")
    assert 'Revised after your note: "Use sessions."' in md
    assert "- `src/server.ts` (change)" in md and "- `src/db.ts` (new)" in md
    assert "**Users routes** (api_backend · after db, auth)" in md
    assert "About 48,000 tokens, $0.06. Your cap is $2.00 per run." in md


def test_the_system_prompt_states_the_rules_and_fences_data():
    p = system_prompt("abc")
    assert "never list the same file" in p and "never contain '..'" in p and "<<<KREVU_DATA abc" in p


def test_paths_are_checked_after_the_schema():
    assert path_problems(S.PLAN) == []


# ---------------- Gate 1 edits from the screens: the plan as JSON text ----------------

def test_an_edit_sent_as_json_text_replaces_the_plan(tmp_path):
    edited = plan(summary="Mine.")
    h = Harness(tmp_path)
    h.start()
    assert h.answer("edit", comment=json.dumps(edited, indent=2))
    h.wait_type("review.opened")
    assert h.run.state().plan == edited
    assert h.wait_type("plan.proposed", 2)["payload"]["plan"]["summary"] == "Mine."


@pytest.mark.parametrize("text,says", [
    ("# Plan: my markdown edit", "not valid JSON"),
    (json.dumps(plan(tasks=[])), "at least 1"),
])
def test_an_edit_that_is_not_a_valid_plan_reopens_the_gate(tmp_path, text, says):
    h = Harness(tmp_path)
    h.start()
    assert h.answer("edit", comment=text)
    detail = h.gate(2)["detail"]
    assert detail.startswith("Your edited plan was refused:") and says in detail
    assert h.run.state().plan == S.PLAN
