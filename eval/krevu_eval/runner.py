"""Runs one evaluation task through the real API and the real worker (docs/eval-plan.md, "How a task runs")."""

from __future__ import annotations

import json
import shutil
import time
from pathlib import Path
from typing import Any, Callable

from . import checks
from .api import Api, ApiError, ApiProcess, docker_up, sandbox_exec

#: The events after which a run waits for nobody: it ended, or it handed back to the person.
ENDS = {"run.finished", "run.stopped", "heal.exhausted", "rounds.exhausted"}
ACK_REASON = "Accepted by the evaluation harness, which only measures the run."
AUTHOR = {"name": "Krevu Eval", "email": "eval@krevu.invalid"}


def load_task(folder: Path) -> dict[str, Any]:
    task = json.loads((folder / "task.json").read_text(encoding="utf-8"))
    task["_dir"] = str(folder)
    return task


def make_project(task: dict[str, Any], project: Path) -> Path | None:
    """Copies the task's seed into a fresh project folder. Returns the seed folder (None when it starts empty)."""
    seed = Path(task["_dir"]) / "seed"
    if project.exists():
        shutil.rmtree(project)
    if seed.is_dir():
        shutil.copytree(seed, project)
        return seed
    project.mkdir(parents=True)
    return None


def _ended(events: list[dict]) -> bool:
    if not events:
        return False
    last = events[-1]
    if last["type"] in ENDS:
        return True
    return last["type"] == "run.failed" and last["payload"].get("reason") != "interrupted"


class GateAnswerer:
    """Answers each gate from the task's gate script: Gate 1 takes the next plan action (approve, or reject
    with a comment), Gate 2 approves, creates a repository for the commit, names the author and acknowledges
    each blocking critical finding with a fixed reason."""

    def __init__(self, api: Api, run_id: str, script: dict[str, Any]):
        self.api, self.run_id = api, run_id
        self.plan_actions = list(script.get("plan", ["approve"]))
        self.answered: set[str] = set()
        self.answers = 0

    def answer(self, events: list[dict]) -> None:
        opened = [e["payload"] for e in events if e["type"] == "gate.opened"]
        resolved = {e["payload"]["gateId"] for e in events if e["type"] == "gate.resolved"}
        for g in opened:
            gid = g["gateId"]
            if gid in resolved or (gid, len(events)) in self.answered:
                continue
            if g is not opened[-1]:
                continue
            self.answered.add((gid, len(events)))
            self.answers += 1
            if self.answers > 20:
                raise RuntimeError("the gates kept reopening")
            if g["kind"] == "plan":
                action = self.plan_actions.pop(0) if len(self.plan_actions) > 1 else self.plan_actions[0]
                body = {"decision": "approve"} if action == "approve" else {"decision": "reject", "comment": action["reject"]}
            elif g["kind"] == "review":
                review = [e["payload"] for e in events if e["type"] == "review.opened"]
                blocking = review[-1].get("blocking", []) if review else []
                body = {"decision": "approve", "gitAuthor": AUTHOR}
                git = review[-1].get("git") if review else None
                if git and not git.get("repository"):
                    body["commit"] = "create_repository"
                if blocking:
                    body["acknowledged"] = [{"id": i, "reason": ACK_REASON} for i in blocking]
            else:
                body = {"decision": "approve"}
            try:
                self.api.call("POST", f"/api/runs/{self.run_id}/gates/{gid}", body)
            except ApiError as e:
                if e.status != 409:           # answered already, or the gate's rule: the reopened gate says why
                    raise


def drive(api: Api, task: dict[str, Any], project: Path, poll: float = 1.0) -> tuple[str, list[dict], float, bool]:
    """Opens the project, starts the run with eval: true, answers its gates and waits until it ends or the
    time limit passes; then stops it through the API's normal Stop. Returns the run ID, its events, the wall
    time and whether the time limit stopped it."""
    api.call("PATCH", "/api/settings", {"costCap": float(task["costCap"])})
    proj = api.call("POST", "/api/projects", {"folder": str(project)})
    chat = api.call("POST", "/api/chats", {"projectId": proj["id"], "prompt": task["prompt"]})
    start = api.call("POST", "/api/runs", {"chatId": chat["id"], "prompt": task["prompt"], "eval": True})
    if not start.get("ok"):
        raise RuntimeError(f"the run did not start: {start.get('reason')}")
    run_id = start["runId"]
    gates = GateAnswerer(api, run_id, task.get("gates", {}))
    began = time.monotonic()
    limit = float(task.get("timeLimitMinutes", 15)) * 60
    timed_out = False
    while True:
        events = api.events(run_id)
        if _ended(events):
            break
        if time.monotonic() - began > limit:
            timed_out = True
            break
        if events and events[-1]["type"] == "gate.opened":
            gates.answer(events)
        time.sleep(poll)
    wall = time.monotonic() - began
    # A hand-back waits for the person, and a run over its time limit is still going: Stop ends both, the
    # same way the web app's Stop button does. Nothing is killed from outside.
    if timed_out or events[-1]["type"] in ("heal.exhausted", "rounds.exhausted"):
        try:
            api.call("POST", f"/api/runs/{run_id}/stop")
        except ApiError as e:
            if e.status != 409:
                raise
        until = time.monotonic() + 120
        while time.monotonic() < until and not any(e["type"] == "run.stopped" for e in api.events(run_id)):
            time.sleep(poll)
        events = api.events(run_id)
    return run_id, events, wall, timed_out


def metrics(record: checks.RunRecord) -> dict[str, Any]:
    c = checks.counters(record)
    ch = checks.changes(record)
    return {
        "outcome": checks.outcome(record), "tokens": checks.tokens(record), "cost": round(checks.cost(record), 6),
        "wallSeconds": round(record.wall_seconds, 1), "healAttempts": checks.heal_attempts(record),
        "securityRounds": c.get("security", 0), "reviewRounds": c.get("review", 0), "changeRounds": c.get("changes", 0),
        "developerRounds": c.get("developer"), "filesChanged": {k: len(v) for k, v in ch.items()}, "files": ch,
    }


def run_task(task: dict[str, Any], task_dir: Path, vault: Path, mode: str, key: str | None = None,
             api_factory: Callable[..., ApiProcess] = ApiProcess) -> dict[str, Any]:
    """One task, start to finish: its own API and data folder, the run, the checks. Never raises for a run
    that goes wrong: that is a result (fail), with the reason."""
    data = task_dir / "data"
    project = data / "projects" / task["id"]
    result: dict[str, Any] = {"task": task["id"], "title": task.get("title", task["id"]), "stack": task["stack"], "mode": mode,
                              "costCap": task["costCap"], "expected": task.get("expected", {}).get(mode)}
    try:
        seed = make_project(task, project)
        script = Path(task["_dir"]) / "scripted.json" if mode == "scripted" else None
        with api_factory(data, vault, mode, script=script, key=key) as api:
            run_id, events, wall, timed_out = drive(api, task, project)
        record = checks.RunRecord(task=task, events=events, project=project, seed=seed, wall_seconds=wall,
                                  stopped_for_time=timed_out, sandbox_exec=sandbox_exec if docker_up() else None)
        found = checks.run_checks(record)
        result.update({"runId": run_id, "result": checks.verdict(found), "checks": [c.as_dict() for c in found], **metrics(record)})
    except Exception as e:  # the task could not run: a failed result that says why
        result.update({"result": "fail", "checks": [], "error": f"{type(e).__name__}: {str(e)[:400]}"})
    return result
