"""A run's state in the graph: what is checkpointed after every node (one thread per run ID)."""

from __future__ import annotations

from typing import Any, Literal

from pydantic import BaseModel, Field

#: reopen: the plan gate opens again (an edited plan was refused).
Status = Literal["running", "waiting", "reopen", "handback", "capped", "done", "failed", "stopped"]


class GateDecision(BaseModel):
    gate_id: str
    kind: str
    decision: str
    comment: str | None = None
    edited: bool = False


class RunState(BaseModel):
    run_id: str
    prompt: str
    project_id: str
    attachments: list[dict[str, Any]] = Field(default_factory=list)
    cost_cap: float
    max_heal: int = 5

    skills: list[dict[str, str]] = Field(default_factory=list)
    plan: dict[str, Any] | None = None
    plan_version: int = 0
    #: The open gate, if any (set by open_gate1 / open_review, cleared when it is answered).
    gate_id: str | None = None
    gate_kind: str | None = None
    gate_detail: str | None = None
    gate_estimate: float = 0.0
    decisions: list[GateDecision] = Field(default_factory=list)
    #: Plan rejections so far, and the comment the Architect revises against.
    rejections: int = 0
    revise_comment: str | None = None

    #: Nodes finished so far: the `step` in each event's origin (see GraphRun._tagged).
    nodes_done: int = 0

    cost: float = 0.0
    tokens: int = 0
    status: Status = "running"
    #: Why the run failed or stopped, when it did.
    reason: str | None = None

    #: The Developer's progress: plan tasks finished, and how many waves have run.
    done_tasks: list[str] = Field(default_factory=list)
    waves: int = 0
    #: Every file the crew wrote in the sandbox: path -> content (None: deleted), and the task that wrote it.
    #: After a restart the sandbox is rebuilt from the project and these (docs/sandbox.md, "Restarts").
    files: dict[str, str | None] = Field(default_factory=dict)
    file_tasks: dict[str, str] = Field(default_factory=dict)

    # The temporary scripted continuation (graph/continuation.py).
    heal_attempt: int = 0
