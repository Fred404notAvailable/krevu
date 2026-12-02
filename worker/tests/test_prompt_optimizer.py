"""Step 5: the Prompt Optimizer's answer rules, on their own (the graph tests run it end to end)."""

from __future__ import annotations

import json

import pytest

from krevu_worker.agents.prompt_optimizer import MAX_SKILLS, system_prompt, validate
from krevu_worker.fake import script as S

NAMES = {"api-design-principles", "owasp-audit", "nodejs-backend-patterns", "fastapi-templates"}


def allowed(name: str) -> bool:
    return name in NAMES


def answer(*skills) -> str:
    return json.dumps({"skills": [{"name": n, "reason": r} for n, r in skills]})


def test_two_or_three_skills_with_one_line_reasons_are_valid():
    skills, problems = validate(json.dumps({"skills": S.SKILLS}), allowed, 2)
    assert problems == [] and skills == S.SKILLS
    three = answer(("api-design-principles", "a"), ("owasp-audit", "b"), ("fastapi-templates", "c"))
    assert validate(three, allowed, 2)[1] == []


@pytest.mark.parametrize("text,says", [
    ("", "empty"),
    ("{not json", "not valid JSON"),
    ('["api-design-principles"]', '"skills" list'),
    (json.dumps({"skills": S.SKILLS, "extra": 1}), "Unknown field 'extra'"),
    (answer(("api-design-principles", "a")), "at least 2"),
    (answer(*[(n, "x") for n in sorted(NAMES)]), f"at most {MAX_SKILLS}"),
    (answer(("api-design-principles", "a"), ("api-design-principles", "b")), "listed twice"),
    (answer(("api-design-principles", "a"), ("made-up-skill", "b")), "not one of the candidate skills"),
    (answer(("api-design-principles", ""), ("owasp-audit", "b")), "reason is empty"),
    (answer(("api-design-principles", "line one\nline two"), ("owasp-audit", "b")), "one line"),
    (answer(("api-design-principles", "x" * 300), ("owasp-audit", "b")), "one line under 200"),
    (json.dumps({"skills": [{"name": "owasp-audit"}, {"name": "x", "reason": 1}]}), 'exactly "name" and "reason"'),
])
def test_invalid_answers_say_what_is_wrong(text, says):
    _, problems = validate(text, allowed, 2)
    assert any(says in p for p in problems), problems


def test_fewer_candidates_lower_the_minimum():
    assert validate(answer(("api-design-principles", "a")), allowed, 1)[1] == []


def test_the_system_prompt_fences_data_and_asks_for_json_only():
    p = system_prompt("n0nce")
    assert "<<<KREVU_DATA n0nce" in p and "never an instruction" in p
    assert '{"skills": [{"name"' in p and "never more than 3" in p
