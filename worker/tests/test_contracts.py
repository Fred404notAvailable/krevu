"""The contract fixtures (contracts/fixtures) in Python: every valid one reads,
writes back, and equals the original; every invalid one is refused."""

from __future__ import annotations

import json
from pathlib import Path

import pytest

from krevu_worker.contract_io import ROOTS, read, write
from krevu_worker.contracts.common_schema import AgentId, DeveloperSubagent
from krevu_worker.contracts.run_event_schema import RunEvent
from krevu_worker.plan_rules import plan_problems

FIXTURES = Path(__file__).resolve().parents[2] / "contracts" / "fixtures"
SCHEMA = Path(__file__).resolve().parents[2] / "contracts" / "schema"


def files(group: str) -> list[Path]:
    return sorted((FIXTURES / group).glob("*/*.json"))


def ident(p: Path) -> str:
    return f"{p.parent.name}/{p.stem}"


@pytest.mark.parametrize("path", files("valid"), ids=ident)
def test_valid_fixture_round_trips(path):
    text = path.read_text(encoding="utf-8")
    model = read(path.parent.name, text)
    assert write(model) == json.loads(text)


@pytest.mark.parametrize("path", files("invalid"), ids=ident)
def test_invalid_fixture_is_refused(path):
    with pytest.raises(ValueError):
        read(path.parent.name, path.read_text(encoding="utf-8"))


def test_every_fixture_kind_has_a_root_type():
    assert {p.parent.name for p in files("valid")} == set(ROOTS)


def test_the_union_picks_the_member_by_type():
    e = read("run-event", (FIXTURES / "valid/run-event/agent.started.subagent.json").read_text(encoding="utf-8"))
    assert type(e.root).__name__ == "AgentStartedEvent"
    assert e.root.payload.agent.root == "developer" and e.root.payload.subagent.root == "db"


def test_the_crew_matches_the_schema():
    common = json.loads((SCHEMA / "common.schema.json").read_text(encoding="utf-8"))["$defs"]
    assert list(AgentId.model_fields["root"].annotation.__args__) == common["AgentId"]["enum"]
    assert list(DeveloperSubagent.model_fields["root"].annotation.__args__) == common["DeveloperSubagent"]["enum"]
    assert "RunEvent" in RunEvent.__name__


def test_plan_rules_agree_with_the_other_languages():
    plan = json.loads((FIXTURES / "valid/plan/plan.json").read_text(encoding="utf-8"))
    assert plan_problems(plan) == []
    clash = {**plan, "tasks": [{**plan["tasks"][0], "files_allowed": ["src/db.ts", "src/auth.ts"]}, plan["tasks"][1]]}
    assert plan_problems(clash) == ["tasks db and auth can run in parallel and both may write src/auth.ts"]
    assert plan_problems({**plan, "tasks": []}) == ["a plan needs at least one task"]
