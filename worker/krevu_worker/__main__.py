"""python -m krevu_worker: the Phase 2 fake worker, started by the API.

Environment (set by the API's supervisor): KREVU_API_URL, KREVU_WORKER_PORT,
KREVU_TOKEN. Optional: KREVU_WORKER_SPEED (multiplies every step's delay; 1 is
the mock's normal pace, 0 runs straight through) and KREVU_FAKE_QA_FAILS.
"""

from __future__ import annotations

import os
import sys
import threading

from .fake.run import FakeRun
from .link import ApiClient, CommandServer


class Worker:
    def __init__(self, api: ApiClient, speed: float):
        self.api = api
        self.speed = speed
        self.runs: dict[str, FakeRun] = {}
        self._lock = threading.Lock()

    def on_command(self, cmd: dict) -> bool:
        run_id = cmd["runId"]
        with self._lock:
            run = self.runs.get(run_id)
            if cmd["type"] == "start_run":
                if run is not None:
                    return True
                run = FakeRun(cmd, emit=self.api.post_event, tool=self.api.post_tool, speed=self.speed)
                self.runs[run_id] = run
                run.start()
                print(f"run {run_id} started", file=sys.stderr, flush=True)
                return True
        if run is None:
            return False
        if cmd["type"] == "resume_run":
            run.resume(cmd)
        elif cmd["type"] == "stop_run":
            run.stop()
        return True


def main() -> None:
    api = ApiClient(os.environ["KREVU_API_URL"], os.environ["KREVU_TOKEN"])
    worker = Worker(api, float(os.environ.get("KREVU_WORKER_SPEED", "1")))
    server = CommandServer(int(os.environ["KREVU_WORKER_PORT"]), os.environ["KREVU_TOKEN"], worker.on_command)
    print(f"krevu worker listening on 127.0.0.1:{server.server_address[1]}", file=sys.stderr, flush=True)
    server.serve_forever()


if __name__ == "__main__":
    main()
