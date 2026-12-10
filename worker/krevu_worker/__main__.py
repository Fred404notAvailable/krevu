"""python -m krevu_worker: the worker, started by the API.

Environment, set by the API's supervisor:
  KREVU_API_URL, KREVU_WORKER_PORT, KREVU_TOKEN   the link to the API (link.py)
  KREVU_DATA_DIR                                  the data folder; checkpoints go to <it>/worker/checkpoints.db
  KREVU_MODEL                                     scripted (default) or deepseek (docs/model.md)
  KREVU_DEEPSEEK_API_KEY                          the model key, only with deepseek; never logged
Optional:
  KREVU_WORKER_ENGINE   graph (default: the LangGraph agents) or fake (the Phase 2 script, no checkpoints)
  KREVU_WORKER_SPEED    multiplies the scripted steps' delays; 1 is the mock's pace, 0 runs straight through
  KREVU_FAKE_QA_FAILS   how many scripted test runs fail before one passes (fake/run.py)
  KREVU_MODEL_SCRIPT    a script file for the scripted model (model/scripted.py)
"""

from __future__ import annotations

import logging
import os
import sys
import threading
from pathlib import Path

from .fake.run import FakeRun, now_iso
from .link import ApiClient, CommandServer

# No telemetry from the libraries the graph uses.
os.environ["LANGSMITH_TRACING"] = "false"
os.environ["LANGCHAIN_TRACING_V2"] = "false"


class Worker:
    """Routes the API's commands to runs. engine "graph" plays runs as LangGraph graphs with
    checkpoints; "fake" plays the Phase 2 script (used to check the golden runs end to end)."""

    def __init__(self, api: ApiClient, speed: float, engine: str = "fake", data_dir: str | None = None,
                 client=None, config=None):
        self.api = api
        self.speed = speed
        self.engine = engine
        self.runs: dict[str, object] = {}
        self._lock = threading.Lock()
        self.checkpoints = None
        if engine == "graph":
            from .graph.runner import Checkpoints
            from .model import load_config, make_client
            folder = Path(data_dir or os.environ.get("KREVU_DATA_DIR") or ".krevu-worker") / "worker"
            folder.mkdir(parents=True, exist_ok=True)
            self.checkpoints = Checkpoints(str(folder / "checkpoints.db"))
            self.config = config or load_config()
            #: An injected client (tests) is shared; otherwise initialized lazily so the worker boots even before a key is saved.
            self._shared_client = client
            self.client = client

    def _graph_run(self, run_id: str):
        from .graph.runner import GraphRun
        # The scripted model keeps its place in the script per agent and step: each run gets a client of
        # its own, or a second run in the same worker would start where the first one stopped.
        from .model import make_client, mode_from_env
        if self._shared_client is not None:
            client = self._shared_client
        elif mode_from_env() == "scripted":
            client = make_client(config=self.config)
        else:
            if self.client is None:
                self.client = make_client(config=self.config)
            client = self.client
        return GraphRun(run_id, self.api.post_event, self.api.post_tool, client, self.config, self.checkpoints,
                        speed=self.speed, fetch_user_edits=self.api.get_user_edits, save_project_map=self.api.post_project_map)

    def on_command(self, cmd: dict) -> bool:
        """True: accepted (202). False: no such run here (404)."""
        run_id, kind = cmd["runId"], cmd["type"]
        with self._lock:
            run = self.runs.get(run_id)
            if kind == "start_run":
                if run is not None:
                    return True
                if self.engine == "graph":
                    run = self._graph_run(run_id)
                    self.runs[run_id] = run
                    run.start(cmd)
                else:
                    run = FakeRun(cmd, emit=self.api.post_event, tool=self.api.post_tool, speed=self.speed)
                    self.runs[run_id] = run
                    run.start()
                print(f"run {run_id} started", file=sys.stderr, flush=True)
                return True
            if kind == "recover_run" and run is None:
                if self.engine != "graph":
                    self.api.post_event({"contractVersion": 1, "type": "run.failed", "runId": run_id, "at": now_iso(),
                                         "payload": {"reason": "interrupted", "message": "This run was played by the scripted worker, which keeps no checkpoints. Start it again."}})
                    return True
                run = self._graph_run(run_id)
                self.runs[run_id] = run
            elif kind in ("resume_run", "raise_cap", "stop_run", "stop_healing", "retry_with_hint") and run is None and self.engine == "graph":
                # After a worker restart the API recovers waiting runs first; a command can still come first.
                run = self._graph_run(run_id)
                if run.state() is None:
                    return False
                run.recover()
                self.runs[run_id] = run
        if run is None:
            return False
        if kind == "recover_run":
            print(f"run {run_id} recover: {run.recover()}", file=sys.stderr, flush=True)
        elif kind == "resume_run":
            if self.engine == "graph":
                return run.resume(cmd)
            run.resume(cmd)
        elif kind == "stop_run":
            run.stop()
        elif self.engine != "graph":
            return True                     # the Phase 2 script has no pause and no cap to raise
        elif kind == "pause_run":
            run.pause()
        elif kind == "continue_run":
            run.continue_()
        elif kind == "raise_cap":
            run.raise_cap(float(cmd["costCap"]))
        elif kind == "stop_healing":
            run.stop_healing()
        elif kind == "retry_with_hint":
            return run.retry_with_hint(cmd["hint"])
        return True

    def draft_notes(self, body: dict) -> dict:
        """One checked Architect call to draft KREVU.md for a project using read-only project tools."""
        if self.engine != "graph":
            raise RuntimeError("Project notes drafting requires the graph engine.")
        from .agents import architect as architect_agent
        from .agents.context import AgentContext
        from .cost import CostTracker
        from .model import make_client, mode_from_env
        from .tools import ToolGate, new_nonce

        project_id = str(body["projectId"])
        cost_cap = float(body.get("costCap") or 2.0)
        client = self._shared_client or (make_client(config=self.config) if mode_from_env() == "scripted" else self.client)
        tracker = CostTracker(self.config, cost_cap, lambda _t, _p: None)
        gate = ToolGate(lambda req: self.api.post_project_tool(project_id, req), "run_draft0")
        ctx = AgentContext(run_id="run_draft0", emit=lambda _t, _p: None, client=client, config=self.config,
                           tracker=tracker, tools=gate, nonce=new_nonce())
        content, cost = architect_agent.draft_notes(ctx)
        return {"content": content, "cost": cost}

    def complete_ide(self, body: dict) -> dict:
        """One gated, short inline completion call for the embedded IDE."""
        if self.engine != "graph":
            raise RuntimeError("IDE completion requires the graph engine.")
        from .agents import ide_complete
        from .agents.context import AgentContext
        from .cost import CostTracker
        from .model import make_client, mode_from_env
        from .tools import ToolGate, new_nonce

        run_id = str(body.get("runId") or "run_ide0")
        path = str(body.get("path") or "untitled")
        prefix = str(body.get("prefix") or "")
        suffix = str(body.get("suffix") or "")
        language_id = body.get("languageId")
        cost_cap = float(body.get("costCap") or 2.0)
        spent = float(body.get("spent") or 0.0)
        client = self._shared_client or (make_client(config=self.config) if mode_from_env() == "scripted" else self.client)
        tracker = CostTracker(self.config, cost_cap, lambda _t, _p: None, cost=spent)
        gate = ToolGate(lambda req: self.api.post_tool(req), run_id)
        ctx = AgentContext(run_id=run_id, emit=lambda _t, _p: None, client=client, config=self.config,
                           tracker=tracker, tools=gate, nonce=new_nonce())
        text, cost, tokens = ide_complete.complete_inline(
            ctx, path, prefix, suffix, str(language_id) if isinstance(language_id, str) else None
        )
        return {"text": text, "cost": cost, "tokens": tokens}


def main() -> None:
    # Debug output (KREVU_WORKER_LOG=debug) includes the token estimate against real usage per call.
    level = os.environ.get("KREVU_WORKER_LOG", "info").strip().upper() or "INFO"
    logging.basicConfig(stream=sys.stderr, level=getattr(logging, level, logging.INFO), format="%(levelname)s %(name)s: %(message)s")
    api = ApiClient(os.environ["KREVU_API_URL"], os.environ["KREVU_TOKEN"])
    engine = os.environ.get("KREVU_WORKER_ENGINE", "graph").strip().lower() or "graph"
    if engine not in ("graph", "fake"):
        raise SystemExit(f"KREVU_WORKER_ENGINE must be graph or fake, not {engine!r}")
    worker = Worker(api, float(os.environ.get("KREVU_WORKER_SPEED", "1")), engine)
    server = CommandServer(int(os.environ["KREVU_WORKER_PORT"]), os.environ["KREVU_TOKEN"], worker.on_command, worker.draft_notes, worker.complete_ide)
    model = os.environ.get("KREVU_MODEL", "scripted") if engine == "graph" else "none"
    print(f"krevu worker listening on 127.0.0.1:{server.server_address[1]} (engine {engine}, model {model})", file=sys.stderr, flush=True)
    server.serve_forever()


if __name__ == "__main__":
    main()
