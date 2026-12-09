"""A run's state in the graph: what is checkpointed after every node (one thread per run ID)."""

from __future__ import annotations

from typing import Any, Literal

from pydantic import BaseModel, Field, field_validator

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
    mentions: list[dict[str, Any]] = Field(default_factory=list)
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

    #: The Developer's progress: plan tasks finished, how many waves have run, and per-task wave handoffs.
    done_tasks: list[str] = Field(default_factory=list)
    waves: int = 0
    wave_handoffs: list[dict[str, Any]] = Field(default_factory=list)
    #: Every file the crew wrote in the sandbox: path -> content (None: deleted), and the task that wrote it.
    #: After a restart the sandbox is rebuilt from the project and these (docs/sandbox.md, "Restarts").
    files: dict[str, str | None] = Field(default_factory=dict)
    file_tasks: dict[str, str] = Field(default_factory=dict)

    #: QA's last report (agents/qa.py QaReport.as_dict), and the test names of its first run.
    qa: dict[str, Any] | None = None
    first_tests: list[str] = Field(default_factory=list)
    #: Tests removed or skipped since the first run (reported at Gate 2), with why each is flagged.
    flagged_tests: list[str] = Field(default_factory=list)
    #: Heal attempts so far, and each one's change and the failure after it (stuck-loop detection).
    heal_attempt: int = 0
    heal_history: list[dict[str, Any]] = Field(default_factory=list)
    #: The person's hint for the next attempt (Retry with a hint), and why the run handed back.
    heal_hint: str | None = None
    handback_reason: str | None = None
    #: Security: the findings with their states (open, fixed, acknowledged), and the fix rounds so far.
    security_findings: list[dict[str, Any]] = Field(default_factory=list)
    security_rounds: int = 0
    security_facts: dict[str, Any] = Field(default_factory=dict)
    #: Gate 2: the critical findings the person acknowledged, each {"id", "reason"} (Phase 6: a reason is required).
    acknowledged: list[dict[str, str]] = Field(default_factory=list)
    #: Every Developer round (each wave of the plan, each fix of any kind), its history, and the cap.
    dev_rounds: int = 0
    dev_history: list[dict[str, Any]] = Field(default_factory=list)
    max_dev_rounds: int = 12
    #: A fix task that used its model calls without finishing (its edits undone): why Gate 2 opens now.
    fix_stalled: str | None = None

    @field_validator("acknowledged", mode="before")
    @classmethod
    def _old_acknowledgements(cls, v: Any) -> Any:
        """A Phase 5 checkpoint kept bare finding IDs; read them as acknowledgements without a reason."""
        return [{"id": i, "reason": ""} if isinstance(i, str) else i for i in v or []]
    #: Review: the latest review (verdict, acceptance, comments) and the review rounds so far.
    review: dict[str, Any] | None = None
    review_rounds: int = 0
    #: The visual check (Phase 7): its latest visual.finished payload, and the visual fix rounds so far.
    visual: dict[str, Any] | None = None
    visual_rounds: int = 0
    #: Gate 2: the person's choice for a folder that is not a git repository (create_repository, skip), and DevOps' commit.
    commit_choice: str | None = None
    commit: dict[str, Any] | None = None
    #: Gate 2: rounds of changes asked for so far (at most MAX_CHANGE_ROUNDS), and the latest request.
    change_rounds: int = 0
    change_comment: str | None = None
    line_comments: list[dict[str, Any]] = Field(default_factory=list)
    #: The files the person kept at Gate 2 (None: all), and what Export wrote to the project.
    approved_paths: list[str] | None = None
    exported: list[str] | None = None
    #: Part E options configured on run start.
    test_first: bool = False
    test_first_done: bool = False
    second_opinion: bool = False
    generate_docs: bool = False
    approval_hints: str | None = None
    #: Part F optional crew profile override (instructions, narrowed allowedTools, skillHints).
    crew_profile: dict[str, Any] | None = None
