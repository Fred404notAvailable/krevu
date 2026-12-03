"""One run as a LangGraph graph (docs/architecture.md, "The worker's graph").

    prompt_optimizer -> architect -> open_gate1 -> gate1 --approve/edit--> develop (one wave per run, loops) -> test
                            ^                        |                                                                 |
                            +------- reject ---------+          handback (healing ran out; waits for Stop) <--+--> open_review -> review_gate -> commit

- prompt_optimizer, architect and develop are real agents (agents/). develop runs the
  approved plan in waves of parallel sub-agents, in the run's Docker sandbox through the
  API's tool gate. test, open_review, review_gate and commit are the TEMPORARY scripted
  continuation (continuation.py): QA and healing, Security, Review and DevOps.
- gate1, review_gate and handback are real pauses (LangGraph interrupt): the
  checkpoint is saved and the thread ends. resume_run continues from it, after a
  worker or API restart too.
- Checkpoints go to SQLite in the data folder the API passes in, one thread per run ID.
  A node that did not finish (a crash, a restart) runs again from its start, so its
  first events can appear twice in the run's history.
- Stop, pause and the cost cap are checked before every model call, every tool call
  and between scripted steps.
"""

from __future__ import annotations

import datetime as dt
import sqlite3
import sys
import threading
import time
import traceback
from typing import Any, Callable

from langgraph.checkpoint.sqlite import SqliteSaver
from langgraph.graph import END, START, StateGraph
from langgraph.types import Command, interrupt

from .. import contract_io
from ..agents import architect as architect_agent
from ..agents import developer as developer_agent
from ..agents import prompt_optimizer as optimizer_agent
from ..agents.context import AgentContext, AgentFailed
from ..cost import CapReached, CostTracker
from ..fake import script as S
from ..fake.run import Stopped
from ..model.base import ModelClient, ModelError
from ..model.config import ModelConfig
from ..tools import ToolGate, new_nonce
from .continuation import HandBack, ScriptedContinuation
from .state import GateDecision, RunState

#: The plan can be proposed at most this many times (the first plan and two revisions); rejecting the last one stops the run.
MAX_PLAN_ROUNDS = 3

EmitEvent = Callable[[dict], Any]
AskTool = Callable[[dict], dict]


def now_iso() -> str:
    t = dt.datetime.now(dt.timezone.utc)
    return t.strftime("%Y-%m-%dT%H:%M:%S.") + f"{t.microsecond // 1000:03d}Z"


class Checkpoints:
    """The worker's SQLite checkpointer and cost ledger: one file, shared by all runs."""

    def __init__(self, path: str):
        self.path = path
        self.conn = sqlite3.connect(path, check_same_thread=False, timeout=30)
        self.conn.execute("PRAGMA journal_mode=WAL")
        self.saver = SqliteSaver(self.conn)
        # The ledger has its own connection: the checkpointer runs its own transactions on the other one.
        self._ledger = sqlite3.connect(path, check_same_thread=False, timeout=30, isolation_level=None)
        self.lock = threading.Lock()
        with self.lock:
            self._ledger.execute("CREATE TABLE IF NOT EXISTS krevu_cost_ledger (run_id TEXT PRIMARY KEY, cost REAL NOT NULL, tokens INTEGER NOT NULL)")
            self._ledger.execute("CREATE TABLE IF NOT EXISTS krevu_node_attempts (run_id TEXT NOT NULL, node TEXT NOT NULL, step INTEGER NOT NULL, "
                                 "attempts INTEGER NOT NULL, PRIMARY KEY (run_id, node, step))")

    def next_attempt(self, run_id: str, node: str, step: int) -> int:
        """Counts one more start of this node at this step (saved at once, so a restart sees it) and returns the count."""
        with self.lock:
            self._ledger.execute("INSERT INTO krevu_node_attempts (run_id, node, step, attempts) VALUES (?, ?, ?, 1) "
                                 "ON CONFLICT(run_id, node, step) DO UPDATE SET attempts = attempts + 1", (run_id, node, step))
            row = self._ledger.execute("SELECT attempts FROM krevu_node_attempts WHERE run_id = ? AND node = ? AND step = ?",
                                       (run_id, node, step)).fetchone()
        return int(row[0])

    def ledger(self, run_id: str) -> tuple[float, int] | None:
        """The run's cost so far, saved after every cost update (calls inside a node that did not finish count too)."""
        with self.lock:
            row = self._ledger.execute("SELECT cost, tokens FROM krevu_cost_ledger WHERE run_id = ?", (run_id,)).fetchone()
        return (row[0], row[1]) if row else None

    def record(self, run_id: str, cost: float, tokens: int) -> None:
        with self.lock:
            self._ledger.execute("INSERT INTO krevu_cost_ledger (run_id, cost, tokens) VALUES (?, ?, ?) "
                                 "ON CONFLICT(run_id) DO UPDATE SET cost = excluded.cost, tokens = excluded.tokens", (run_id, cost, tokens))

    def close(self) -> None:
        self._ledger.close()
        self.conn.close()


class GraphRun:
    def __init__(self, run_id: str, emit_event: EmitEvent, ask_tool: AskTool, client: ModelClient, config: ModelConfig,
                 checkpoints: Checkpoints, speed: float = 1.0, fails: str | None = None,
                 now: Callable[[], dt.datetime] | None = None):
        self.run_id = run_id
        self._emit_event = emit_event
        self.client = client
        self.config = config
        self.checkpoints = checkpoints
        self.speed = speed
        self.fails = fails
        self.cfg = {"configurable": {"thread_id": run_id}}
        self.nonce = new_nonce()
        self.tools = ToolGate(ask_tool, run_id)
        self.tracker = CostTracker(config, 0.0, self._on_cost, **({"now": now} if now else {}))
        #: Gates already answered here: a second answer is refused even before the graph has moved on.
        self._answered: set[str] = set()
        self._lock = threading.Lock()
        self._stop = threading.Event()
        self._pause_wanted = False
        self._paused = False
        self._wake = threading.Condition()
        self._pending: list[Any] = []
        self.thread: threading.Thread | None = None
        self.error: BaseException | None = None
        self.started_monotonic = time.monotonic()
        #: The node running now: every event it emits carries it as `origin` (see EventOrigin in the contracts).
        self._origin: dict[str, Any] | None = None
        #: The sandbox was rebuilt from the saved files in this process (after a restart, once).
        self._replayed = False
        #: The project summary and the skills' text, read once for every sub-agent's brief.
        self._brief_cache: tuple[str, str] | None = None
        self.graph = self._build().compile(checkpointer=checkpoints.saver)

    # ---------------- events ----------------

    def emit(self, type_: str, payload: dict[str, Any]) -> None:
        event = {"contractVersion": 1, "type": type_, "runId": self.run_id, "at": now_iso(), "payload": payload}
        if self._origin is not None:
            event["origin"] = dict(self._origin)
        contract_io.read("run-event", event)   # a wrong event never leaves the worker
        self._emit_event(event)

    def _on_cost(self, type_: str, payload: dict) -> None:
        self.emit(type_, payload)
        if type_ == "cost.updated":
            self.checkpoints.record(self.run_id, self.tracker.cost, self.tracker.tokens)

    # ---------------- stop and pause ----------------

    def check(self) -> None:
        """Raises Stopped after Stop; blocks while paused (between steps, never in the middle of a call)."""
        if self._stop.is_set():
            raise Stopped()
        if not self._pause_wanted:
            return
        with self._wake:
            if self._pause_wanted and not self._paused:
                self._paused = True
                self.emit("run.paused", {"reason": "user", "detail": "Paused before the next step."})
            while self._pause_wanted and not self._stop.is_set():
                self._wake.wait(0.5)
            was_paused, self._paused = self._paused, False
        if self._stop.is_set():
            raise Stopped()
        if was_paused:
            self.emit("run.resumed", {"note": "Continuing from where it paused."})

    def pause(self) -> None:
        with self._wake:
            self._pause_wanted = True

    def continue_(self) -> None:
        with self._wake:
            self._pause_wanted = False
            self._wake.notify_all()

    # ---------------- the graph ----------------

    def _ctx(self, state: RunState) -> AgentContext:
        self.tracker.cap = state.cost_cap
        return AgentContext(run_id=self.run_id, emit=self.emit, client=self.client, config=self.config, tracker=self.tracker,
                            tools=self.tools, nonce=self.nonce, check=self.check)

    def _spent(self) -> dict[str, Any]:
        return {"cost": self.tracker.cost, "tokens": self.tracker.tokens}

    def _continuation(self, s: RunState) -> ScriptedContinuation:
        self.tracker.cap = s.cost_cap
        files = {p: c for p, c in s.files.items() if c is not None}
        return ScriptedContinuation(self.run_id, s.prompt, s.cost_cap, s.max_heal, files, s.heal_attempt, self.emit,
                                    self.tracker, self.check, self.speed, self._stop.is_set, fails=self.fails)

    def _replay(self, ctx: AgentContext, s: RunState) -> None:
        """Once per worker process, before the sandbox is used: write back every file saved with the
        completed nodes. After an API restart the sandbox is new (copied from the project) and this
        rebuilds the run's work; when it survived, writing the same content changes nothing."""
        if self._replayed:
            return
        self._replayed = True
        if not s.files:
            return
        tasks = {t["id"]: t for t in (s.plan or {}).get("tasks", [])}
        for path, content in s.files.items():
            tid = s.file_tasks.get(path, "")
            sub = tasks[tid]["subagent"] if tid in tasks else None
            if content is None:
                self.tools.call("developer", "fs.delete", {"path": path, "taskId": tid}, sub)
            else:
                self.tools.call("developer", "fs.write", {"path": path, "content": content, "taskId": tid}, sub)
        ctx.emit("log.line", {"agent": "developer", "stream": "system", "text": f"Sandbox ready with the run's {len(s.files)} saved files."})

    def _build(self) -> StateGraph:
        g = StateGraph(RunState)

        def prompt_optimizer(s: RunState) -> dict:
            self.check()
            skills = optimizer_agent.run(self._ctx(s), s.prompt)
            return {"skills": skills, **self._spent()}

        def architect(s: RunState) -> dict:
            self.check()
            version = s.plan_version + 1
            revising = s.plan is not None and s.revise_comment is not None
            p = architect_agent.run(self._ctx(s), s.prompt, s.skills, version, s.cost_cap,
                                    previous=s.plan if revising else None, comment=s.revise_comment if revising else None)
            return {"plan": p["plan"], "plan_version": version, "revise_comment": None,
                    "gate_detail": f"The Architect proposes {len(p['files'])} files. The crew writes no code until you approve.",
                    "gate_estimate": p["estimatedCost"], **self._spent()}

        def open_gate1(s: RunState) -> dict:
            self.check()
            gate_id = f"gate_{new_nonce()}"
            title = "Approve the revised plan?" if s.plan_version > 1 else "Approve the plan?"
            self.emit("gate.opened", {"gateId": gate_id, "kind": "plan", "title": title, "detail": s.gate_detail or "",
                                      "estimatedCost": s.gate_estimate})
            return {"gate_id": gate_id, "gate_kind": "plan", "status": "waiting"}

        def gate1(s: RunState) -> dict:
            cmd = interrupt({"gateId": s.gate_id, "kind": "plan"})
            decision = cmd["decision"]
            record = GateDecision(gate_id=s.gate_id or "", kind="plan", decision=decision, comment=cmd.get("comment"),
                                  edited=decision == "edit")
            base = {"gate_id": None, "gate_kind": None, "status": "running", "decisions": [*s.decisions, record]}
            if decision == "reject":
                reason = cmd.get("comment", "") or ""
                self.emit("gate.resolved", {"gateId": s.gate_id, "kind": "plan", "decision": "rejected", "reason": reason})
                rejections = s.rejections + 1
                if s.plan_version >= MAX_PLAN_ROUNDS:
                    message = f"You rejected the plan {rejections} times; the run stops after {MAX_PLAN_ROUNDS} plans. Start again with a clearer prompt."
                    self.emit("run.failed", {"reason": "rejected", "message": message})
                    return {**base, "rejections": rejections, "status": "failed", "reason": message}
                return {**base, "rejections": rejections, "revise_comment": reason or "Revise the plan."}
            edited_plan, edit_text = None, None
            if decision == "edit":
                # A structured editedPlan (API clients), or the screens' edited text, which must be the plan as JSON.
                edited_plan = cmd.get("editedPlan")
                if edited_plan is None and (cmd.get("comment") or "").strip():
                    edit_text = cmd["comment"]
            if edited_plan is not None or edit_text is not None:
                plan, problems = architect_agent.validate_plan(edit_text if edit_text is not None else _json(edited_plan))
                if plan is not None:
                    edited_plan = plan
                else:
                    message = "Your edited plan was refused: " + " ".join(problems)
                    self.emit("log.line", {"agent": "architect", "stream": "stderr", "text": message})
                    # The same gate opens again, with what was wrong; the Architect's plan stands.
                    return {**base, "gate_detail": f"{message} Edit it again, or approve or reject the Architect's plan.",
                            "status": "reopen"}
            self.emit("gate.resolved", {"gateId": s.gate_id, "kind": "plan", "decision": "approved", "edited": decision == "edit"})
            if decision == "edit":
                self.emit("agent.progress", {"agent": "architect", "message": "Using your edited plan."})
            if edited_plan is not None:
                architect_agent.proposal(self._ctx(s), s.prompt, edited_plan, s.plan_version + 1, s.cost_cap, "Edited by you.")
                return {**base, "plan": edited_plan, "plan_version": s.plan_version + 1, **self._spent()}
            return base

        def after_gate1(s: RunState) -> str:
            if s.status == "failed":
                return END
            if s.status == "reopen":
                return "open_gate1"
            return "architect" if s.revise_comment is not None else "develop"

        def develop(s: RunState) -> dict:
            """One wave of the plan per run of this node: checkpointed after each wave."""
            self.check()
            ctx = self._ctx(s)
            plan = s.plan or {"tasks": []}
            self._replay(ctx, s)
            wave = developer_agent.ready_tasks(plan, set(s.done_tasks))
            if not wave:
                return {**self._spent()}
            problems = developer_agent.shared_files(wave)
            if problems:
                message = ("The plan cannot run: " + "; ".join(problems) +
                           ". Tasks that run at the same time may not share a file; nothing was written.")
                self.emit("run.failed", {"reason": "agent-failed", "message": message})
                return {"status": "failed", "reason": message, **self._spent()}
            ids = ", ".join(t["id"] for t in wave)
            ctx.emit("agent.progress", {"agent": "developer", "message": f"Wave {s.waves + 1}: {ids}" + (" in parallel" if len(wave) > 1 else "")})
            if self._brief_cache is None:
                summary, _ = architect_agent.project_summary(ctx, agent="developer")
                skills = architect_agent.skill_texts(ctx, s.skills, agent="developer", budget=developer_agent.SKILL_TOKEN_BUDGET)
                self._brief_cache = (summary, skills)
            summary, skills = self._brief_cache
            results = developer_agent.run_wave(ctx, wave, lambda t: developer_agent.brief(ctx, t, skills, summary))
            files, owners = dict(s.files), dict(s.file_tasks)
            for r in results:
                for path, content in r.files.items():
                    files[path] = content
                    owners[path] = r.task_id
            return {"done_tasks": [*s.done_tasks, *(t["id"] for t in wave)], "files": files, "file_tasks": owners,
                    "waves": s.waves + 1, **self._spent()}

        def after_develop(s: RunState) -> str:
            if s.status == "failed":
                return END
            return "develop" if developer_agent.ready_tasks(s.plan or {"tasks": []}, set(s.done_tasks)) else "test"

        def test(s: RunState) -> dict:
            """TEMPORARY: QA, scripted healing and Security (continuation.py) until Step 4."""
            self.check()
            c = self._continuation(s)
            try:
                c.testing_only()
            except HandBack:
                return {"heal_attempt": c.heal_attempt, "status": "handback", **self._spent()}
            return {"heal_attempt": c.heal_attempt, **self._spent()}

        def handback(s: RunState) -> dict:
            interrupt({"handback": True})     # waits for Stop: Edit by hand, Retry and Roll back come in Phase 4
            return {}

        def open_review(s: RunState) -> dict:
            self.check()
            gate_id, _ = self._continuation(s).open_review()
            return {"gate_id": gate_id, "gate_kind": "review", "status": "waiting", **self._spent()}

        def review_gate(s: RunState) -> dict:
            cmd = interrupt({"gateId": s.gate_id, "kind": "review"})
            record = GateDecision(gate_id=s.gate_id or "", kind="review", decision=cmd["decision"], comment=cmd.get("comment"))
            if cmd["decision"] == "reject":
                self.emit("gate.resolved", {"gateId": s.gate_id, "kind": "review", "decision": "rejected", "reason": cmd.get("comment", "") or ""})
                message = "You rejected the changes at review. Nothing was kept."
                self.emit("run.failed", {"reason": "rejected", "message": message})
                return {"decisions": [*s.decisions, record], "status": "failed", "reason": message}
            return {"decisions": [*s.decisions, record], "status": "running"}

        def commit(s: RunState) -> dict:
            self.check()
            self._continuation(s).commit(s.gate_id or "", self.started_monotonic)
            return {"gate_id": None, "gate_kind": None, "status": "done", **self._spent()}

        for name, fn in [("prompt_optimizer", prompt_optimizer), ("architect", architect), ("open_gate1", open_gate1),
                         ("gate1", gate1), ("develop", develop), ("test", test), ("handback", handback), ("open_review", open_review),
                         ("review_gate", review_gate), ("commit", commit)]:
            g.add_node(name, self._tagged(name, fn))
        g.add_edge(START, "prompt_optimizer")
        g.add_edge("prompt_optimizer", "architect")
        g.add_edge("architect", "open_gate1")
        g.add_edge("open_gate1", "gate1")
        g.add_conditional_edges("gate1", after_gate1, ["architect", "develop", "open_gate1", END])
        g.add_conditional_edges("develop", after_develop, ["develop", "test", END])
        g.add_conditional_edges("test", lambda s: "handback" if s.status == "handback" else "open_review", ["handback", "open_review"])
        g.add_edge("handback", END)
        g.add_edge("open_review", "review_gate")
        g.add_conditional_edges("review_gate", lambda s: END if s.status == "failed" else "commit", ["commit", END])
        g.add_edge("commit", END)
        return g

    def _tagged(self, name: str, fn: Callable[[RunState], dict]) -> Callable[..., dict]:
        """The node, with its events tagged by node, step and attempt. A node that runs again at the same
        step (after a restart, or when an interrupt resumes it) is a new attempt; screens keep the latest."""
        def node(s: RunState) -> dict:
            # The step is the number of nodes finished before this one: a state update (a failure, a raised
            # cap, a stop) leaves it alone, so a node that runs again is the same step.
            step = s.nodes_done
            attempt = self.checkpoints.next_attempt(self.run_id, name, step)
            self._origin = {"node": name, "step": step, "attempt": attempt}
            try:
                out = fn(s)
            finally:
                self._origin = None
            return {**out, "nodes_done": step + 1}
        return node

    # ---------------- driving it ----------------

    def state(self) -> RunState | None:
        snap = self.graph.get_state(self.cfg)
        return RunState.model_validate(snap.values) if snap.values else None

    def waiting(self) -> bool:
        """At an interrupt (a gate or the hand-back)."""
        snap = self.graph.get_state(self.cfg)
        return any(t.interrupts for t in snap.tasks)

    def _set(self, **values: Any) -> None:
        self.graph.update_state(self.cfg, values)

    def _drive(self, first: Any) -> None:
        """Run the graph on this run's thread, and then anything queued meanwhile."""
        with self._lock:
            if self.thread is not None and self.thread.is_alive():
                self._pending.append(first)
                return
            self.thread = threading.Thread(target=self._loop, args=(first,), name=f"run-{self.run_id}", daemon=True)
            self.thread.start()

    def _loop(self, item: Any) -> None:
        while True:
            self._invoke(item)
            with self._lock:
                if not self._pending:
                    return
                item = self._pending.pop(0)

    def _invoke(self, item: Any) -> None:
        try:
            self.graph.invoke(item, self.cfg)
        except Stopped:
            self.emit("run.stopped", {"reason": "user", "detail": "You stopped the run."})
            self._set(status="stopped", reason="stopped", **self._spent())
        except CapReached:
            self.emit("run.stopped", {"reason": "cost_cap", "detail": f"Stopped at your cost cap of ${S.money(self.tracker.cap)}."})
            self._set(status="capped", reason="cost_cap", **self._spent())
        except AgentFailed as e:
            self._fail(str(e))
        except ModelError as e:
            self._fail(f"The model did not answer: {e}.")
        except BaseException as e:   # noqa: BLE001 - reported, and the run must not hang
            self.error = e
            traceback.print_exc(file=sys.stderr)
            self._fail("The worker hit an internal error. The details are in the worker's log.")

    def _fail(self, message: str) -> None:
        self.emit("run.failed", {"reason": "agent-failed", "message": message})
        self._set(status="failed", reason=message, **self._spent())

    # ---------------- commands ----------------

    def start(self, cmd: dict) -> None:
        settings = cmd.get("settings", {})
        state = RunState(run_id=self.run_id, prompt=cmd["prompt"], project_id=cmd["project"]["projectId"],
                         attachments=cmd.get("attachments", []), cost_cap=float(settings["costCap"]),
                         max_heal=int(settings.get("maxHealAttempts", 5)))
        self.tracker.cap = state.cost_cap
        self._drive(state)

    def resume(self, cmd: dict) -> bool:
        """A gate's answer. False when the run is not waiting at that gate."""
        with self._lock:
            if cmd["gateId"] in self._answered:
                return False
            s = self.state()
            if s is None or s.status in ("done", "failed", "stopped") or s.gate_id != cmd["gateId"]:
                return False
            self._answered.add(cmd["gateId"])
        self._drive(Command(resume=cmd))
        return True

    def stop(self) -> None:
        self._stop.set()
        self.continue_()
        busy = self.thread is not None and self.thread.is_alive()
        if busy:
            return                                     # the running node raises Stopped at its next check
        s = self.state()
        if s is not None and s.status not in ("done", "failed", "stopped"):
            self.emit("run.stopped", {"reason": "user", "detail": "You stopped the run."})
            self._set(status="stopped", reason="stopped")

    def raise_cap(self, cap: float) -> None:
        s = self.state()
        self.tracker.raise_cap(cap)
        if s is None:
            return
        self._set(cost_cap=float(cap))
        if s.status == "capped":
            self.emit("run.resumed", {"note": f"Cap raised to ${S.money(cap)}. Continuing from where it stopped."})
            self._set(status="running", reason=None)
            self._drive(None)

    def recover(self) -> str:
        """After a worker or API restart: continue from the checkpoint. Returns what happened (for the log)."""
        s = self.state()
        if s is None:
            self.emit("run.failed", {"reason": "interrupted", "message": "This run has no saved state to resume from. Start it again."})
            return "no checkpoint"
        ledger = self.checkpoints.ledger(self.run_id)
        self.tracker.cost, self.tracker.tokens = (ledger if ledger and ledger[0] >= s.cost else (s.cost, s.tokens))
        self.tracker.cap = s.cost_cap
        if s.status in ("done", "failed", "stopped"):
            return f"already {s.status}"
        if s.status == "capped":
            return "waiting for a higher cap"
        if self.waiting():
            return "waiting at a gate"
        if not self.graph.get_state(self.cfg).next:
            return "finished"
        self.emit("run.resumed", {"note": "Resumed after a restart, from the last completed step."})
        self._drive(None)
        return "resumed"


def _json(value: Any) -> str:
    import json
    return json.dumps(value, ensure_ascii=False)
