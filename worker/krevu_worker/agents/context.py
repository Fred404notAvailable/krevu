"""What an agent node gets: the event emitter, the model (through the cost check), the
gated tools, and the stop and pause checks. One per run, built by graph/runner.py."""

from __future__ import annotations

import json
from dataclasses import dataclass, field
from typing import Any, Callable

from ..cost import CostTracker, call_model
from ..model.base import Completion, Message, ModelClient
from ..model.config import ModelConfig
from ..tools import ToolGate


class AgentFailed(Exception):
    """An agent could not produce a valid answer (after its retries) or the model kept failing.
    The run fails with reason agent-failed and this message."""

    def __init__(self, agent: str, message: str):
        super().__init__(message)
        self.agent = agent


@dataclass
class AgentContext:
    run_id: str
    emit: Callable[[str, dict], None]
    client: ModelClient
    config: ModelConfig
    tracker: CostTracker
    tools: ToolGate
    nonce: str
    #: Raises Stopped when the run was stopped; blocks while it is paused.
    check: Callable[[], None] = lambda: None
    #: How many times an agent may answer again after an invalid answer (2: three answers in all).
    retries: int = 2
    crew_profile: dict[str, Any] | None = None
    extra: dict[str, Any] = field(default_factory=dict)

    # ---------------- events ----------------

    def started(self, agent: str, step: str) -> None:
        self.emit("agent.started", {"agent": agent, "step": step})

    def progress(self, agent: str, message: str, tool: str | None = None) -> None:
        self.emit("agent.progress", {"agent": agent, "message": message} | ({"tool": tool} if tool else {}))

    def finished(self, agent: str, summary: str) -> None:
        self.emit("agent.finished", {"agent": agent, "summary": summary})

    def log(self, text: str, agent: str | None = None, stream: str = "stdout") -> None:
        self.emit("log.line", {"stream": stream, "text": text} | ({"agent": agent} if agent else {}))

    # ---------------- the model ----------------

    def call(self, agent: str, step: str, messages: list[Message], json_mode: bool = True,
             *, max_tokens: int | None = None, thinking: bool | None = None) -> Completion:
        self.check()
        return call_model(self.client, self.tracker, self.config, agent, step, messages,
                          response_format={"type": "json_object"} if json_mode else None, before=self.check,
                          max_tokens=max_tokens, thinking=thinking)

    def call_tools(self, agent: str, step: str, messages: list[Message], tools: list[dict]) -> Completion:
        """A call that may answer with tool calls (the Developer's sub-agents)."""
        self.check()
        return call_model(self.client, self.tracker, self.config, agent, step, messages, tools=tools, before=self.check)


def compact_history(
    messages: list[Message],
    *,
    plan: dict[str, Any] | None = None,
    counters: dict[str, int] | None = None,
    decisions: list[dict[str, Any]] | None = None,
    max_messages: int = 16,
) -> list[Message]:
    """Deterministically compact long histories while keeping system prompt, plan, counters, and gate decisions intact."""
    if len(messages) <= max_messages:
        return list(messages)
    head = messages[:1] if messages and messages[0].get("role") == "system" else []
    tail_count = max(2, max_messages - len(head) - 1)
    tail = messages[-tail_count:]
    dropped = len(messages) - len(head) - len(tail)
    summary_payload = {
        "compacted_messages": dropped,
        "plan_summary": (plan or {}).get("summary", ""),
        "plan_tasks": [t.get("id") for t in (plan or {}).get("tasks", []) if isinstance(t, dict) and t.get("id")],
        "counters": dict(counters or {}),
        "decisions": list(decisions or []),
    }
    digest: Message = {
        "role": "user",
        "content": "[COMPACTED HISTORY]\n" + json.dumps(summary_payload, sort_keys=True),
    }
    return [*head, digest, *tail]
