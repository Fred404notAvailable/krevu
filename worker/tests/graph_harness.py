"""Plays a GraphRun in-process with the scripted model, an in-memory project and vault behind a
fake tool gate, and a checkpoint file in a temp folder. No API, no network."""

from __future__ import annotations

import copy
import json
import threading
from pathlib import Path
from typing import Any

from krevu_worker import contract_io
from krevu_worker.fake import script as S
from krevu_worker.graph.runner import Checkpoints, GraphRun
from krevu_worker.model import RetryingClient, ScriptedModelClient, load_config
from krevu_worker.model.config import RetryPolicy

import datetime as dt

PROMPT = "Build a REST API with auth"
#: A Monday at 02:00 UTC: peak rates, so cost tests do not depend on the time they run.
PEAK = dt.datetime(2026, 11, 30, 2, 0, tzinfo=dt.timezone.utc)
GOLDEN = Path(__file__).resolve().parents[2] / "contracts" / "golden"

PROJECT = {
    "package.json": '{\n  "name": "krevu-demo",\n  "dependencies": { "express": "^5.0.0" }\n}\n',
    "README.md": "# krevu-demo\n",
    **S.BASE_FILES,
}

VAULT = {
    "api-design-principles": ("REST API design: resources, status codes, errors.", "# API design\nUse nouns for resources.\n"),
    "owasp-audit": ("Check web apps against the OWASP Top 10.", "# OWASP audit\nCheck auth, injection and secrets.\n"),
    "nodejs-backend-patterns": ("Node.js backend patterns.", "# Node patterns\n"),
}


class FakeTools:
    """Answers ToolRequests as the API's tool gate does (docs/vault-access.md)."""

    def __init__(self, project: dict[str, str] | None = None, vault: dict[str, tuple[str, str]] | None = None):
        self.project = dict(PROJECT if project is None else project)
        self.vault = dict(VAULT if vault is None else vault)
        self.requests: list[dict] = []
        self.lock = threading.Lock()

    def __call__(self, request: dict) -> dict:
        contract_io.read("tool", request)
        with self.lock:
            self.requests.append(copy.deepcopy(request))
        base = {"contractVersion": 1, "requestId": request["requestId"], "runId": request["runId"]}
        tool, args = request["tool"], request["arguments"]

        def ok(result):
            return base | {"type": "tool_result", "result": result}

        def err(code, message):
            return base | {"type": "tool_error", "code": code, "message": message}

        if tool == "fs.list":
            prefix = "" if args["path"] in (".", "") else args["path"].rstrip("/") + "/"
            names = {}
            for p in self.project:
                if p.startswith(prefix):
                    rest = p[len(prefix):]
                    head, sep, _ = rest.partition("/")
                    names[head] = "dir" if sep else "file"
            if not names and prefix:
                return err("not_found", f"{args['path']} does not exist")
            return ok({"path": args["path"], "entries": [{"name": n, "type": t} for n, t in sorted(names.items())], "truncated": False})
        if tool == "fs.read":
            if args["path"] not in self.project:
                return err("not_found", f"{args['path']} does not exist")
            lines = self.project[args["path"]].splitlines()
            a, b = args.get("startLine", 1), args.get("endLine", len(lines))
            return ok({"path": args["path"], "text": "\n".join(lines[a - 1:b]), "startLine": a, "endLine": min(b, len(lines)),
                       "totalLines": len(lines), "truncated": False})
        if tool == "vault.search_skills":
            words = set(args["query"].lower().split())
            hits = [{"name": n, "description": d} for n, (d, _) in self.vault.items()
]
            return ok({"skills": hits})
        if tool == "vault.read_skill":
            if args["name"] not in self.vault:
                return err("not_found", f"No selected, approved skill is named {args['name']}.")
            return ok({"name": args["name"], "text": self.vault[args["name"]][1], "truncated": False})
        return err("denied", f"{tool} is not a tool here.")


class Harness:
    def __init__(self, tmp: Path, script: dict | None = None, cap: float = 2.0, tools: FakeTools | None = None,
                 checkpoints: Checkpoints | None = None, run_id: str = "run_graph", fails: str | None = None,
                 retries: RetryPolicy | None = None):
        self.tmp = tmp
        self.events: list[dict] = []
        self.cond = threading.Condition()
        self.tools = tools or FakeTools()
        self.checkpoints = checkpoints or Checkpoints(str(tmp / "checkpoints.db"))
        self.config = load_config()
        self.scripted = ScriptedModelClient(script)
        self.sleeps: list[float] = []
        self.client = RetryingClient(self.scripted, retries or self.config.retry, sleep=self.sleeps.append, jitter=lambda: 0.0)
        self.run_id = run_id
        self.cap = cap
        self.fails = fails
        #: Set to simulate the worker process dying: its later events are lost.
        self.dead = False
        self.run = self.new_run()

    def new_run(self) -> GraphRun:
        """A fresh GraphRun over the same checkpoints: what a restarted worker builds."""
        return GraphRun(self.run_id, self._emit, self.tools, self.client, self.config, self.checkpoints, speed=0, fails=self.fails,
                        now=lambda: PEAK)

    def _emit(self, event: dict) -> int:
        contract_io.read("run-event", event)
        if self.dead:
            return 0          # the worker process is gone: nothing it emits reaches the API
        with self.cond:
            self.events.append(event)
            self.cond.notify_all()
            return len(self.events)

    def start(self, prompt: str = PROMPT) -> None:
        # The API writes run.started before it sends start_run.
        self._emit({"contractVersion": 1, "type": "run.started", "runId": self.run_id, "at": "2026-12-03T00:00:00.000Z",
                    "payload": {"chatId": "chat_1", "projectId": "prj_1", "prompt": prompt}})
        self.run.start({"contractVersion": 1, "type": "start_run", "runId": self.run_id, "prompt": prompt, "attachments": [],
                        "project": {"projectId": "prj_1"}, "settings": {"costCap": self.cap}})

    def types(self) -> list[str]:
        return [e["type"] for e in self.events]

    def wait(self, pred, timeout: float = 20) -> None:
        """Until pred(events) holds. Re-checked on every event and every 20 ms (some states, like a run
        reaching its interrupt, come without a new event)."""
        import time
        until = time.monotonic() + timeout
        with self.cond:
            while not pred(self.events):
                if time.monotonic() > until:
                    raise AssertionError(f"timed out; last events: {self.types()[-8:]}")
                self.cond.wait(0.02)

    def wait_type(self, type_: str, count: int = 1) -> dict:
        self.wait(lambda ev: sum(e["type"] == type_ for e in ev) >= count)
        return [e for e in self.events if e["type"] == type_][count - 1]

    def idle(self) -> None:
        t = self.run.thread
        if t is not None:
            t.join(20)
            assert not t.is_alive(), "the run's thread did not finish"

    def gate(self, n: int = 1) -> dict:
        g = self.wait_type("gate.opened", n)
        self.wait(lambda ev: self.run.waiting())
        return g["payload"]

    def answer(self, decision: str, comment: str | None = None, edited_plan: dict | None = None, n: int = 1) -> bool:
        gate = self.gate(n)
        cmd: dict[str, Any] = {"contractVersion": 1, "type": "resume_run", "runId": self.run_id, "gateId": gate["gateId"], "decision": decision}
        if comment is not None:
            cmd["comment"] = comment
        if edited_plan is not None:
            cmd["editedPlan"] = edited_plan
        return self.run.resume(cmd)

    def model_calls(self, agent: str) -> list[dict]:
        return [c for c in self.scripted.calls if c["agent"] == agent]


def golden(name: str) -> list[dict]:
    return json.loads((GOLDEN / f"{name}.json").read_text(encoding="utf-8"))
