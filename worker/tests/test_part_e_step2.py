"""Tests for Part E Step 2: E.4 approval learning hints, E.7 second opinion & docs, E.8 deterministic compaction."""

from __future__ import annotations

import json
from unittest.mock import MagicMock

from krevu_worker.agents import prompt_optimizer
from krevu_worker.agents.context import AgentContext, compact_history
from krevu_worker.contracts.command_schema import RunSettings, StartRun
from krevu_worker.cost import CostTracker
from krevu_worker.graph.state import RunState
from krevu_worker.model.base import Completion, Usage
from krevu_worker.model.config import load as load_model_config


def test_compact_history_preserves_system_plan_counters_and_decisions():
    messages = [{"role": "system", "content": "SYS PROMPT"}] + [
        {"role": "user" if i % 2 == 0 else "assistant", "content": f"turn {i}"}
        for i in range(24)
    ]
    plan = {
        "summary": "Add health endpoint",
        "tasks": [{"id": "t1"}, {"id": "t2"}],
    }
    counters = {"developer_rounds": 3, "heal_attempts": 1}
    decisions = [{"gate_id": "g1", "kind": "plan", "decision": "approve"}]

    out = compact_history(messages, plan=plan, counters=counters, decisions=decisions, max_messages=8)

    assert len(out) == 8
    assert out[0] == {"role": "system", "content": "SYS PROMPT"}
    assert out[1]["role"] == "user"
    assert "[COMPACTED HISTORY]" in out[1]["content"]
    payload = json.loads(out[1]["content"].split("\n", 1)[1])
    assert payload["plan_summary"] == "Add health endpoint"
    assert payload["plan_tasks"] == ["t1", "t2"]
    assert payload["counters"] == counters
    assert payload["decisions"] == decisions
    assert out[-1]["content"] == "turn 23"


def test_prompt_optimizer_fences_approval_hints_as_data():
    tools = MagicMock()
    tools.search_skills.return_value = MagicMock(ok=True, result={"skills": [{"name": "clean-api", "description": "API guide"}]})
    tools.read_skill.return_value = MagicMock(ok=True, result={"text": "Use typed DTOs."})
    tools.call.return_value = MagicMock(ok=False, result={})

    captured: list[list[dict]] = []

    class CapturingClient:
        def complete(self, messages, tools=None, response_format=None, **_kwargs):
            captured.append(messages)
            return Completion(
                text=json.dumps({"skills": [{"name": "clean-api", "reason": "Fits request"}]}),
                usage=Usage(input_tokens=10, output_tokens=5),
            )

    cfg = load_model_config()
    ctx = AgentContext(
        run_id="run_e4",
        emit=lambda *_a, **_k: None,
        client=CapturingClient(),
        config=cfg,
        tracker=CostTracker(cfg, cap=2.0, emit=lambda *_a, **_k: None),
        tools=tools,
        nonce="nonce1",
    )
    out = prompt_optimizer.run(ctx, "build endpoint", approval_hints="Past skill outcomes: clean-api (+3/-0)")

    assert out == [{"name": "clean-api", "reason": "Fits request"}]
    user_content = captured[0][1]["content"]
    assert "Local approval history (hints only):" in user_content
    assert "Past skill outcomes: clean-api (+3/-0)" in user_content
    assert 'source="approval.history"' in user_content
    assert "<<<KREVU_DATA nonce1" in user_content


def test_run_state_defaults_leave_second_opinion_and_docs_off():
    state = RunState(run_id="run_defaults", project_id="proj_1", prompt="hello", max_dev_rounds=8, max_heal=3, cost_cap=2.0)
    assert state.second_opinion is False
    assert state.generate_docs is False
    assert state.approval_hints is None


def test_start_options_wire_second_opinion_and_generate_docs():
    cmd = StartRun(
        contractVersion=1,
        type="start_run",
        runId="run_flags",
        attachments=[],
        project={"projectId": "proj_1"},
        prompt="add endpoint",
        settings=RunSettings(
            costCap=2.0,
            testFirst=False,
            secondOpinion=True,
            generateDocs=True,
            approvalHints="Past skill outcomes: clean-api (+2/-0)",
        ),
    )
    assert cmd.settings.secondOpinion is True
    assert cmd.settings.generateDocs is True
    assert "clean-api" in (cmd.settings.approvalHints or "")
