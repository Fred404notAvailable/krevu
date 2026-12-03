"""Step 6: pause and resume between the Developer's tasks; stop in the middle of the Developer."""

from __future__ import annotations

import threading

from graph_harness import Harness
from test_graph import finish


def test_pause_in_the_middle_of_the_developer_waits_and_continue_goes_on(tmp_path):
    h = Harness(tmp_path)
    h.tools.slow_writes = 0.3
    h.start()
    assert h.answer("approve")
    h.wait(lambda ev: any(e["type"] == "agent.started" and e["payload"].get("subagent") for e in ev))
    h.run.pause()
    h.wait_type("run.paused")
    writes = sum(r["tool"] == "fs.write" for r in h.tools.requests)
    threading.Event().wait(0.8)
    assert sum(r["tool"] == "fs.write" for r in h.tools.requests) == writes       # nothing moves while paused
    h.run.continue_()
    h.wait_type("run.resumed")
    h.gate(2)
    assert h.tools.sandbox["tests/users.test.ts"]                                 # the rest of the plan ran


def test_a_sandbox_that_cannot_be_rebuilt_after_a_restart_ends_the_run_as_interrupted(tmp_path):
    h = Harness(tmp_path)
    h.tools.slow_writes = 0.2
    h.start()
    assert h.answer("approve")
    # Wave 1 finishes (db and auth saved in the checkpoint), then the worker dies before wave 2.
    h.wait(lambda ev: sum(e["type"] == "agent.finished" and bool(e["payload"].get("subagent")) for e in ev) >= 2)
    h.dead = True
    h.run.stop()
    h.idle()
    h.dead = False
    h.run._set(status="running", reason=None)
    # The new sandbox refuses the saved files (as when the project folder is gone).
    h.tools.plan = lambda: None
    h.run = h.new_run()
    assert h.run.recover() == "resumed"
    finish(h, "run.failed")
    failed = h.events[-1]["payload"]
    assert failed["reason"] == "interrupted"
    assert "could not be rebuilt after a restart" in failed["message"]


def test_stop_in_the_middle_of_the_developer_ends_the_run(tmp_path):
    h = Harness(tmp_path)
    h.tools.slow_writes = 0.3
    h.start()
    assert h.answer("approve")
    h.wait(lambda ev: any(e["type"] == "file.changed" for e in ev))
    h.run.stop()
    finish(h, "run.stopped")
    assert "tests.started" not in h.types()
    assert h.run.state().status == "stopped"
