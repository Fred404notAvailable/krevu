"""The fake worker (Phase 2 step 5): the mock's events, gates, stop, caps, tools and its HTTP link."""

from __future__ import annotations

import json
import socket
import threading
import urllib.error
import urllib.request
from pathlib import Path

import pytest

from krevu_worker import contract_io
from krevu_worker.__main__ import Worker
from krevu_worker.fake import script as S
from krevu_worker.fake.run import FakeRun
from krevu_worker.link import ApiClient, CommandServer, serve_in_background

GOLDEN = Path(__file__).resolve().parents[2] / "contracts" / "golden"
PROMPT = "Build a REST API with auth"


def normalize(events: list[dict]) -> list[dict]:
    """web/src/api/mock/golden.ts normalizeRun."""
    ids: dict[str, str] = {}
    counts: dict[str, int] = {}

    def ident(kind: str, v: str) -> str:
        if v not in ids:
            counts[kind] = counts.get(kind, 0) + 1
            ids[v] = f"<{kind}{counts[kind]}>"
        return ids[v]

    def walk(v, key=None):
        if isinstance(v, list):
            return [walk(x) for x in v]
        if isinstance(v, dict):
            return {k: walk(x, k) for k, x in v.items()}
        if isinstance(v, str):
            if key == "gateId":
                return ident("gate", v)
            if key == "requestId":
                return ident("req", v)
            if key in ("chatId", "projectId"):
                return f"<{key[:-2]}>"
            if key == "sha":
                return "<sha>"
            if key == "branch" and v.startswith("krevu/"):
                return "krevu/<run>"
        if key == "durationMs":
            return 0
        return v

    return [{"type": e["type"], "payload": walk(e["payload"])} for e in events]


class Harness:
    """Plays a FakeRun in-process: events into a list, tools answered by `policy`."""

    def __init__(self, prompt=PROMPT, cap=2, max_heal=None, fails=None, policy="allowed"):
        self.events: list[dict] = []
        self.tools: list[dict] = []
        self.cond = threading.Condition()
        self.policy = policy
        settings = {"costCap": cap} | ({"maxHealAttempts": max_heal} if max_heal is not None else {})
        start = {"contractVersion": 1, "type": "start_run", "runId": "run_test", "prompt": prompt, "attachments": [],
                 "project": {"projectId": "prj_1"}, "settings": settings}
        contract_io.read("command", start)
        self.run = FakeRun(start, emit=self._emit, tool=self._tool, speed=0, fails=fails)
        # The API writes run.started before it sends start_run.
        self.events.append({"type": "run.started", "payload": {"chatId": "chat_1", "projectId": "prj_1", "prompt": prompt}})

    def _emit(self, e):
        with self.cond:
            self.events.append(e)
            self.cond.notify_all()

    def _tool(self, req):
        self.tools.append(req)
        base = {"contractVersion": 1, "requestId": req["requestId"], "runId": req["runId"]}
        if self.policy == "allowed":
            return base | {"type": "tool_result", "result": {"executed": False}}
        if self.policy == "denied":
            return base | {"type": "tool_error", "code": "denied", "message": "outside the workspace"}
        return base | {"type": "tool_needs_approval", "gateId": "gate_tool", "reason": "you decide"}

    def wait(self, pred, timeout=10):
        with self.cond:
            assert self.cond.wait_for(lambda: pred(self.events), timeout), [e["type"] for e in self.events[-5:]]

    def answer(self, gate_type: str, decision: str, comment: str | None = None):
        cmd = {"contractVersion": 1, "type": "resume_run", "runId": "run_test", "gateId": gate_type, "decision": decision}
        if comment is not None:
            cmd["comment"] = comment
        self.run.resume(contract_io.write(contract_io.read("command", cmd)))

    def open_gate(self) -> dict | None:
        """The last event if it is an open gate, a hand-back, or the end."""
        last = self.events[-1]
        return last if last["type"] in ("gate.opened", "heal.exhausted", "run.finished", "run.failed", "run.stopped") else None

    def play(self, answer) -> list[dict]:
        """answer(gate_payload, n) -> 'approve' | 'reject' | 'stop', as golden.test.ts does."""
        self.run.start()
        for n in range(10):
            self.wait(lambda ev: ev[-1]["type"] in ("gate.opened", "heal.exhausted", "run.finished", "run.failed", "run.stopped"))
            last = self.events[-1]
            if last["type"] in ("run.finished", "run.failed", "run.stopped"):
                break
            a = "stop" if last["type"] == "heal.exhausted" else answer(last["payload"], n)
            if a == "stop":
                self.run.stop()
            else:
                self.answer(last["payload"]["gateId"], a, "Use sessions." if a == "reject" else None)
            self.wait(lambda ev, k=len(self.events): len(ev) > k)
        self.run.thread.join(10)
        assert self.run.error is None
        return self.events


SCENARIOS = {
    "approve": dict(answer=lambda g, n: "approve"),
    "reject-then-approve": dict(answer=lambda g, n: "reject" if n == 0 else "approve"),
    "reject-twice": dict(answer=lambda g, n: "reject"),
    "stop-at-plan": dict(answer=lambda g, n: "stop"),
    "heal-exhausted": dict(answer=lambda g, n: "approve", fails="always"),
}


@pytest.mark.parametrize("name", SCENARIOS)
def test_the_fake_worker_plays_the_mocks_events(name):
    sc = SCENARIOS[name]
    events = Harness(fails=sc.get("fails")).play(sc["answer"])
    expected = json.loads((GOLDEN / f"{name}.json").read_text(encoding="utf-8"))
    got = normalize(events)
    for i, (g, e) in enumerate(zip(got, expected)):
        assert g == e, f"event {i} differs"
    assert len(got) == len(expected)


def test_every_event_follows_the_contract():
    h = Harness()
    for e in h.play(lambda g, n: "approve")[1:]:
        contract_io.read("run-event", e)


def test_qa_can_pass_at_once():
    events = Harness(fails="0").play(lambda g, n: "approve")
    types = [e["type"] for e in events]
    assert "tests.failed" not in types and "heal.attempt" not in types
    assert types[-1] == "run.finished"


def test_healing_stops_after_max_heal_attempts():
    events = Harness(fails="5", max_heal=2).play(lambda g, n: "approve")
    types = [e["type"] for e in events]
    assert types.count("heal.attempt") == 2
    assert [e["payload"]["max"] for e in events if e["type"] == "heal.attempt"] == [2, 2]
    exhausted = next(e for e in events if e["type"] == "heal.exhausted")
    assert exhausted["payload"]["attempts"] == 2
    assert types[-1] == "run.stopped" and "run.failed" not in types


def test_qa_failing_five_times_passes_on_the_fifth_attempt():
    events = Harness(fails="5").play(lambda g, n: "approve")
    types = [e["type"] for e in events]
    assert types.count("tests.failed") == 5 and types.count("heal.attempt") == 5
    assert types[-1] == "run.finished"


def test_failures_can_be_scripted_in_the_prompt():
    events = Harness(prompt=PROMPT + " [qa-fails=0]").play(lambda g, n: "approve")
    assert "tests.failed" not in [e["type"] for e in events]


def test_the_cost_cap_stops_the_run():
    events = Harness(cap=0.05).play(lambda g, n: "approve")
    types = [e["type"] for e in events]
    assert types[-2:] == ["budget.reached", "run.stopped"]
    assert events[-1]["payload"] == {"reason": "cost_cap", "detail": "Stopped at your cost cap of $0.05."}
    assert "run.failed" not in types
    assert "gate.opened" not in types


def test_stop_ends_a_moving_run():
    h = Harness()
    h.run.speed = 0.02
    h.run.start()
    h.wait(lambda ev: any(e["type"] == "agent.started" for e in ev))
    h.run.stop()
    h.run.thread.join(10)
    assert h.events[-1]["type"] == "run.stopped"
    assert h.events[-1]["payload"] == {"reason": "user", "detail": "You stopped the run."}


def test_every_run_makes_a_tool_request_and_obeys_a_denial():
    h = Harness(policy="denied")
    events = h.play(lambda g, n: "approve")
    assert len(h.tools) == 1 and h.tools[0]["tool"] == "read_file"
    contract_io.read("tool", h.tools[0])
    assert any(e["type"] == "log.line" and "was not allowed" in e["payload"]["text"] for e in events)
    assert events[-1]["type"] == "run.finished"


def test_a_tool_that_needs_approval_waits_for_the_gate():
    h = Harness(policy="ask")
    h.run.start()
    h.wait(lambda ev: len(h.tools) == 1)
    n = len(h.events)
    threading.Event().wait(0.2)
    assert len(h.events) == n            # waiting for the person
    h.answer("gate_tool", "approve")
    h.wait(lambda ev: ev[-1]["type"] == "gate.opened")
    h.run.stop()
    h.run.thread.join(10)


def test_the_script_matches_the_mock_helpers():
    assert S.title_from_prompt("  build a REST API with auth.  ") == "Build a REST API with auth"
    assert S.title_from_prompt("x" * 60) == "X" + "x" * 44 + "…"
    assert S.unified_diff("a.ts", None, "one\ntwo") == "--- /dev/null\n+++ b/a.ts\n@@ line 1 @@\n+one\n+two"
    assert len(S.commit_sha("run_abc")) == 7


# --- the HTTP link -------------------------------------------------------------

def free_port() -> int:
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


def test_the_command_server_needs_the_token_and_validates_commands():
    seen = []
    server = CommandServer(free_port(), "tok-123456789", lambda c: seen.append(c) or True)
    serve_in_background(server)
    base = f"http://127.0.0.1:{server.server_address[1]}"
    try:
        def call(method, path, body=None, token="tok-123456789"):
            req = urllib.request.Request(base + path, method=method, data=json.dumps(body).encode() if body else None,
                                         headers={"Authorization": f"Bearer {token}"} if token else {})
            try:
                with urllib.request.urlopen(req, timeout=5) as r:
                    return r.status
            except urllib.error.HTTPError as e:
                return e.code
        assert call("GET", "/health") == 200
        assert call("GET", "/health", token=None) == 401
        assert call("GET", "/health", token="wrong") == 401
        stop = {"contractVersion": 1, "type": "stop_run", "runId": "run_1"}
        assert call("POST", "/commands", stop) == 202
        assert call("POST", "/commands", stop, token=None) == 401
        assert call("POST", "/commands", {"type": "nope"}) == 400
        assert seen == [stop]
    finally:
        server.shutdown()


def test_the_worker_posts_events_and_tools_to_the_api():
    """A stand-in API on a real port: the worker plays a run through HTTP."""
    from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
    got: list[tuple[str, dict, str]] = []

    class Api(BaseHTTPRequestHandler):
        def do_POST(self):
            body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
            got.append((self.path, body, self.headers.get("Authorization")))
            if self.path == "/internal/tool":
                answer = {"contractVersion": 1, "type": "tool_result", "requestId": body["requestId"], "runId": body["runId"], "result": {}}
            else:
                answer = {"seq": len(got)}
            data = json.dumps(answer).encode()
            self.send_response(200)
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)

        def log_message(self, *a):
            pass

    api = ThreadingHTTPServer(("127.0.0.1", 0), Api)
    threading.Thread(target=api.serve_forever, daemon=True).start()
    try:
        worker = Worker(ApiClient(f"http://127.0.0.1:{api.server_address[1]}", "tok-abcdefgh"), speed=0)
        start = {"contractVersion": 1, "type": "start_run", "runId": "run_h", "prompt": PROMPT, "attachments": [],
                 "project": {"projectId": "p"}, "settings": {"costCap": 2}}
        assert worker.on_command(start)
        run = worker.runs["run_h"]
        for _ in range(200):
            if any(p == "/internal/events" and b["type"] == "gate.opened" for p, b, _ in got):
                break
            threading.Event().wait(0.02)
        assert worker.on_command({"contractVersion": 1, "type": "stop_run", "runId": "run_h"})
        run.thread.join(10)
        assert not worker.on_command({"contractVersion": 1, "type": "stop_run", "runId": "run_none"})
        assert all(auth == "Bearer tok-abcdefgh" for _, _, auth in got)
        assert [p for p, _, _ in got].count("/internal/tool") == 1
        assert got[-1][1]["type"] == "run.stopped"
    finally:
        api.shutdown()
