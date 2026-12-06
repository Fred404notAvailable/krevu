"""One simulated run, played on its own thread: the mock engine's script as a worker.

Events are built as plain data, checked through the generated Pydantic models
(contract_io.read) and handed to `emit`; tool requests go to `tool`, which
answers with a ToolResponse. Commands arrive through resume() and stop().

What can be scripted (per worker, KREVU_FAKE_QA_FAILS, or per run with
"[qa-fails=N]" in the prompt): how many test runs fail before one passes.
2 is the mock's story (the first run and heal attempt 1 fail, attempt 2
passes); 0 passes at once; "always" never passes. Healing stops after the
run's maxHealAttempts (5 if not given).
"""

from __future__ import annotations

import datetime as dt
import os
import queue
import re
import secrets
import threading
import time
from typing import Any, Callable

from .. import contract_io
from . import script as S

Emit = Callable[[dict], None]
Tool = Callable[[dict], dict]

ALWAYS = 10**9


from ..text import Stopped  # noqa: E402 - one Stopped for the fake and the graph


class CapReached(Exception):
    """The run's cost reached its cap."""


class Ended(Exception):
    """The run is over (failed or handed back); nothing more to play."""


def now_iso() -> str:
    t = dt.datetime.now(dt.timezone.utc)
    return t.strftime("%Y-%m-%dT%H:%M:%S.") + f"{t.microsecond // 1000:03d}Z"


def qa_fails(prompt: str, default: str | None = None) -> int:
    m = re.search(r"\[qa-fails=(\w+)\]", prompt)
    raw = m.group(1) if m else (default if default is not None else os.environ.get("KREVU_FAKE_QA_FAILS", "2"))
    return ALWAYS if raw == "always" else int(raw)


class FakeRun:
    def __init__(self, start: dict, emit: Emit, tool: Tool, speed: float = 1.0,
                 sleep: Callable[[float], None] | None = None, fails: str | None = None):
        self.run_id: str = start["runId"]
        self.prompt: str = start["prompt"]
        settings = start.get("settings", {})
        self.cap: float = settings["costCap"]
        self.max_heal: int = settings.get("maxHealAttempts", 5)
        self.fails = qa_fails(self.prompt, fails)
        self._emit, self._tool, self.speed = emit, tool, speed
        self._commands: queue.Queue[dict] = queue.Queue()
        self._stop = threading.Event()
        self.files: dict[str, str] = {}
        self.cost = 0.0
        self.tokens = 0
        self.heal_attempt = 0
        self.started = time.monotonic()
        self.thread: threading.Thread | None = None
        self.error: BaseException | None = None

    # ---------------- commands ----------------

    def resume(self, command: dict) -> None:
        self._commands.put(command)

    def stop(self) -> None:
        self._stop.set()
        self._commands.put({"type": "stop_run"})

    def start(self) -> threading.Thread:
        self.thread = threading.Thread(target=self.play, name=f"run-{self.run_id}", daemon=True)
        self.thread.start()
        return self.thread

    # ---------------- machinery ----------------

    def emit(self, type_: str, payload: dict[str, Any]) -> None:
        event = {"contractVersion": 1, "type": type_, "runId": self.run_id, "at": now_iso(), "payload": payload}
        contract_io.read("run-event", event)   # through the generated models: a wrong event never leaves
        self._emit(event)

    def wait(self, ms: float) -> None:
        if self._stop.wait(ms * self.speed / 1000):
            raise Stopped()

    def step(self, ms: float, fn: Callable[[], None]) -> None:
        self.wait(ms)
        fn()
        if self._stop.is_set():
            raise Stopped()

    def progress(self, agent, message, tool=None, subagent=None):
        self.emit("agent.progress", _clean({"agent": agent, "subagent": subagent, "message": message, "tool": tool}))

    def log(self, text, agent=None, stream="stdout", subagent=None):
        self.emit("log.line", _clean({"agent": agent, "subagent": subagent, "stream": stream, "text": text}))

    def started_(self, agent, step, subagent=None):
        self.emit("agent.started", _clean({"agent": agent, "subagent": subagent, "step": step}))

    def finished_(self, agent, summary, subagent=None):
        self.emit("agent.finished", _clean({"agent": agent, "subagent": subagent, "summary": summary}))

    def charge(self, usd: float, tokens: int) -> None:
        self.cost = S.round2(self.cost + usd)
        self.tokens += tokens
        self.emit("cost.updated", {"cost": self.cost, "tokens": self.tokens, "cap": self.cap, "remaining": S.round2(self.cap - self.cost)})
        if self.cost >= self.cap:
            self.emit("budget.reached", {"cost": self.cost, "cap": self.cap})
            raise CapReached()

    def write_file(self, agent, path, after, subagent=None):
        before = self.files.get(path, S.BASE_FILES.get(path))
        self.files[path] = after
        self.emit("file.changed", _clean({"path": path, "before": before, "after": after, "agent": agent, "subagent": subagent}, keep=("before",)))

    def gate(self, kind: str, title: str, detail: str, estimated_cost: float) -> tuple[str, dict]:
        gate_id = f"gate_{secrets.token_hex(4)}"
        self.emit("gate.opened", {"gateId": gate_id, "kind": kind, "title": title, "detail": detail, "estimatedCost": estimated_cost})
        return gate_id, self.wait_for(gate_id)

    def wait_for(self, gate_id: str) -> dict:
        """The resume_run for this gate, or Stopped."""
        while True:
            cmd = self._commands.get()
            if cmd["type"] == "stop_run" or self._stop.is_set():
                raise Stopped()
            if cmd["type"] == "resume_run" and cmd["gateId"] == gate_id:
                return cmd

    def fail(self, reason: str, message: str) -> None:
        self.emit("run.failed", {"reason": reason, "message": message})
        raise Ended()

    def ask_tool(self, tool: str, arguments: dict, agent: str) -> dict:
        """A real tool request to the API. The answer decides what happens next."""
        request = {"contractVersion": 1, "type": "tool_request", "requestId": f"req_{secrets.token_hex(4)}",
                   "runId": self.run_id, "agent": agent, "tool": tool, "arguments": arguments}
        contract_io.read("tool", request)
        answer = self._tool(request)
        contract_io.read("tool", answer)
        if answer["type"] == "tool_needs_approval":
            decision = self.wait_for(answer["gateId"])
            return {"type": "tool_result" if decision["decision"] != "reject" else "tool_error", "approved": decision["decision"] != "reject"}
        return answer

    # ---------------- the script ----------------

    def play(self) -> None:
        try:
            self.wait(200)
            self.run_script()
        except Stopped:
            self.emit("run.stopped", {"reason": "user", "detail": "You stopped the run."})
        except CapReached:
            self.emit("run.stopped", {"reason": "cost_cap", "detail": f"Stopped at your cost cap of ${S.money(self.cap)}."})
        except Ended:
            pass
        except BaseException as e:   # noqa: BLE001 - reported, and the run must not hang
            self.error = e
            raise

    def run_script(self) -> None:
        version, reason = 1, None
        while True:
            self.planning(version, reason)
            gate_id, cmd = self.gate("plan", "Approve the revised plan?" if version > 1 else "Approve the plan?",
                                     f"The Architect proposes {len(S.PLAN_FILES)} files. The crew writes no code until you approve.", S.ESTIMATED_COST)
            if cmd["decision"] in ("approve", "edit"):
                edited = cmd["decision"] == "edit"
                self.emit("gate.resolved", {"gateId": gate_id, "kind": "plan", "decision": "approved", "edited": edited})
                if edited:
                    self.progress("architect", "Using your edited plan.")
                break
            reason = cmd.get("comment", "")
            self.emit("gate.resolved", {"gateId": gate_id, "kind": "plan", "decision": "rejected", "reason": reason})
            if version > 1:
                self.fail("rejected", "You rejected the revised plan. The run has stopped.")
            version = 2
            self.wait(400)
        self.wait(400)
        self.building()
        self.testing()
        self.review()

    def planning(self, version: int, reason: str | None) -> None:
        if version == 1:
            self.step(500, lambda: self.started_("prompt_optimizer", "Reading your prompt"))

            def match():
                self.progress("prompt_optimizer", "Matched the prompt to skills in the vault", "vault.search")
                self.emit("skills.selected", {"skills": S.SKILLS})
                self.charge(0.01, 1200)
                self.finished_("prompt_optimizer", "Prompt ready for the Architect.")
            self.step(900, match)

        def architect():
            self.started_("architect", "Revising the plan" if version > 1 else "Reading the project")
            self.log(f'$ krevu plan {"--revise " if version > 1 else ""}"{self.prompt}"', "architect", "system")
        self.step(600, architect)

        def read():
            # The one real tool request of the run: the Architect reads the project.
            answer = self.ask_tool("read_file", {"path": "package.json"}, "architect")
            if answer["type"] == "tool_error":
                self.log(f"read_file package.json was not allowed: {answer.get('message', 'rejected')}", "architect", "stderr")
            self.progress("architect", "Read package.json and src/server.ts", "read_file")
            self.log("Found Node 24 and no dependencies; no auth and no users yet.", "architect")
            self.charge(0.03, 3400)
        self.step(1200, read)

        def search():
            self.progress("architect", "Searched the project for existing routes", 'search "router"')
            self.log("1 route: GET /health", "architect")
            self.charge(0.02, 2100)
        self.step(1400, search)

        def propose():
            md = S.plan_markdown(self.prompt, version, self.cap, reason or None)
            self.emit("plan.proposed", {"version": version, "markdown": md, "estimatedCost": S.ESTIMATED_COST, "files": S.PLAN_FILES, "plan": S.PLAN})
            self.finished_("architect", f"Plan version {version} is ready.")
            self.charge(0.04, 5200)
        self.step(1200, propose)

    def write(self, key: str) -> None:
        w = S.BUILD_WRITES[key]
        request_id = f"req_{secrets.token_hex(4)}"
        tool = w["tool"].split(" ")[0]
        self.emit("tool.requested", _clean({"requestId": request_id, "agent": w["agent"], "subagent": w["subagent"], "tool": tool, "arguments": {"path": w["path"]}}))
        self.emit("tool.decided", {"requestId": request_id, "decision": "allowed", "reason": "The plan lets this task write this file."})
        self.write_file(w["agent"], w["path"], w["after"], w["subagent"])
        verb = "Created" if w["before"] is None else "Changed"
        self.emit("tool.result", {"requestId": request_id, "ok": True, "summary": f"{verb} {w['path']}"})
        self.progress(w["agent"], f"{verb} {w['path']}", w["tool"], w["subagent"])
        self.charge(0.03, 3900)

    def building(self) -> None:
        def begin():
            self.started_("developer", "Writing the auth and the routes", "api_backend")
            self.started_("developer", "Writing the schema", "db")
            self.log("$ krevu build --parallel 2", None, "system")
        self.step(700, begin)
        self.step(1400, lambda: self.write("db"))
        self.step(1200, lambda: self.write("users"))
        self.step(1300, lambda: self.write("auth"))

        def migrate():
            self.progress("developer", "Ran the migration in the sandbox", "sandbox_exec npm run migrate", "db")
            self.log("migrate: created table users (id, email, password_hash)", "developer", "stdout", "db")
            self.charge(0.02, 1800)
        self.step(1100, migrate)
        self.step(1200, lambda: self.write("server"))
        self.step(800, lambda: self.finished_("developer", "Schema and queries written.", "db"))

        def tokens():
            self.progress("developer", "Set tokens to expire after 15 minutes", None, "api_backend")
            self.log("auth: signToken expiresIn=15m", "developer", "stdout", "api_backend")
            self.charge(0.02, 2200)
        self.step(1200, tokens)
        self.step(900, lambda: self.finished_("developer", "Auth and routes written and wired in.", "api_backend"))

    def testing(self) -> None:
        def begin():
            if "tests/users.test.ts" not in self.files:
                self.started_("developer", "Writing the tests", "test_engineer")
                self.write_file("developer", "tests/users.test.ts", S.BUILD_WRITES["tests"]["after"], "test_engineer")
                self.progress("developer", "Created tests/users.test.ts", S.BUILD_WRITES["tests"]["tool"], "test_engineer")
                self.finished_("developer", "5 tests written.", "test_engineer")
            self.started_("qa", "Running the tests again" if self.heal_attempt else "Running the tests")
            self.emit("tests.started", {"tests": S.TEST_NAMES})
            self.log("$ npm test", "qa", "system")
        self.step(700, begin)

        def first():
            for t in S.TEST_NAMES:
                if t != S.FAILING_TEST["name"]:
                    self.log(f"  ✓ {t}", "qa")
            self.charge(0.01, 900)
        self.step(1600, first)
        attempt = 0
        while not self.outcome(attempt):
            attempt = self.heal()

    def results(self, failing: bool) -> list[dict]:
        return [{"name": n, "status": "fail" if failing and n == S.FAILING_TEST["name"] else "pass", "ms": len(n) * 3} for n in S.TEST_NAMES]

    def outcome(self, attempt: int) -> bool:
        """After a test run: True when it passed; hands back (Ended) when healing is used up."""
        total = len(S.TEST_NAMES)
        if attempt >= self.fails:
            self.log(f"  ✓ {S.FAILING_TEST['name']}", "qa")
            self.log(f"Tests: {total} passed, {total} total", "qa")
            self.emit("tests.passed", {"results": self.results(False)})
            plural = "s" if attempt > 1 else ""
            self.finished_("qa", f"All tests pass after {attempt} heal attempt{plural}." if attempt else "All tests pass.")
            # Phase 7: the visual check runs only for a web front end; the demo is an API, so it says why it skips.
            self.emit("visual.finished", {"round": 0, "skipped": "The project has no web front end: .krevu/sandbox.json names no serve command and the plan has no frontend task.", "shots": [], "failures": [], "open": []})
            self.started_("security", "Checking the change")
            self.progress("security", f"Checked {len(self.files)} changed files for secrets, injection and auth gaps", "security.scan")
            self.emit("security.findings", {"findings": [], "round": 0, "scanned": len(self.files)})
            self.finished_("security", "No security issues found.")
            return True
        self.log(f"  ✗ {S.FAILING_TEST['name']}\n{S.FAILING_TEST['quote']}", "qa", "stderr")
        self.log(f"Tests: 1 failed, {total - 1} passed, {total} total", "qa")
        self.emit("tests.failed", {"failed": S.FAILING_TEST, "results": self.results(True)})
        if attempt >= self.max_heal:
            self.emit("heal.exhausted", {"attempts": attempt, "path": S.HEAL_PATH,
                                         "lastDiff": S.unified_diff(S.HEAL_PATH, S.USERS_V1, self.files.get(S.HEAL_PATH, S.USERS_V1))})
            # Hand-back: Edit by hand, Retry with a hint and Roll back are not in Phase 2. The run waits for Stop.
            self.wait_for("(hand-back)")
        return False

    def heal(self) -> int:
        def patch():
            self.heal_attempt += 1
            a = self.heal_attempt
            before = self.files.get(S.HEAL_PATH, S.USERS_V1)
            after = S.USERS_V3 if a >= self.fails else S.USERS_V2
            diff = S.unified_diff(S.HEAL_PATH, before, after)
            if before != after:
                self.write_file("developer", S.HEAL_PATH, after, "api_backend")
            self.emit("heal.attempt", {"attempt": a, "max": self.max_heal, "path": S.HEAL_PATH, "diff": diff})
            self.progress("developer", f"Patched {S.HEAL_PATH} (attempt {a} of {self.max_heal})", f"edit_file {S.HEAL_PATH}", "api_backend")
            self.charge(0.03, 3100)
        self.step(1500, patch)
        self.step(1300, lambda: self.log(f"$ npm test -- users.delete   # attempt {self.heal_attempt} of {self.max_heal}", "qa", "system"))
        return self.heal_attempt

    def review(self) -> None:
        files = list(self.files)
        total = len(S.TEST_NAMES)
        self.started_("review", "Waiting for your review")
        acceptance = [{"task": t["id"], "check": c, "status": "met", "file": t["filesAllowed"][0], "line": 1} for t in S.PLAN["tasks"] for c in t["acceptance"]]
        self.emit("review.verdict", {"verdict": "approve", "summary": f"The change does what the plan says; {len(files)} files reviewed.", "comments": [],
                                     "acceptance": acceptance, "round": 0})
        developer = S.plan_waves(S.PLAN) + self.heal_attempt
        self.emit("review.opened", {"files": files, "summary": f"{len(files)} files changed, all {total} tests pass.",
                                    "tests": {"passed": True, "total": total, "failed": 0, "skipped": 0}, "healAttempts": self.heal_attempt,
                                    "flaggedTests": [], "round": 1,
                                    "counters": {"heal": self.heal_attempt, "security": 0, "review": 0, "changes": 0, "visual": 0, "developer": developer, "developerCap": 12},
                                    "cost": self.cost, "blocking": []})
        gate_id, cmd = self.gate("review", "Approve the changes?",
                                 f"{len(files)} files changed and all {total} tests pass. Approving keeps the changes in your project.", 0)
        if cmd["decision"] == "reject":
            self.emit("gate.resolved", {"gateId": gate_id, "kind": "review", "decision": "rejected", "reason": cmd.get("comment", "")})
            self.fail("rejected", "You rejected the changes at review. Nothing was kept.")
        self.emit("gate.resolved", {"gateId": gate_id, "kind": "review", "decision": "approved", "edited": False})
        self.finished_("review", "You approved the changes.")
        self.started_("devops", "Committing the change")
        self.progress("devops", f"Committed {len(files)} files to the run branch", "git commit")
        self.emit("commit.created", {"sha": S.commit_sha(self.run_id), "message": S.title_from_prompt(self.prompt), "branch": f"krevu/{self.run_id}", "files": files})
        self.finished_("devops", "Change committed.")
        self.emit("run.finished", {"stats": {"filesChanged": len(files), "testsPassing": total, "testsTotal": total, "cost": self.cost,
                                             "durationMs": int((time.monotonic() - self.started) * 1000)}})


def _clean(d: dict, keep: tuple[str, ...] = ()) -> dict:
    """Leave out optional fields that are not set, as JSON.stringify does with undefined."""
    return {k: v for k, v in d.items() if v is not None or k in keep}
