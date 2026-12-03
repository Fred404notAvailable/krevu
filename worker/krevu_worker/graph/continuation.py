"""TEMPORARY: the scripted DevOps, the last scripted agent; Phase 5 Step 5 replaces it
(Security and Review are real: agents/security.py, agents/review.py).

The Developer, QA and the heal loop are real (agents/developer.py, agents/qa.py and the heal
node in graph/runner.py). After QA passes, the run plays the fake worker's script (fake/run.py)
for Security's check, Review's verdict and gate, and DevOps' commit, so a whole run completes
end to end.

The script's events go through the graph's emitter; its fixed costs through the run's
cost tracker (so the cap still stops it); its waits through the run's stop and pause
checks.
"""

from __future__ import annotations

from typing import Any, Callable

from ..cost import CostTracker
from ..fake import script as S
from ..fake.run import FakeRun


class ScriptedContinuation(FakeRun):
    def __init__(self, run_id: str, prompt: str, cap: float, max_heal: int, files: dict[str, str], heal_attempt: int,
                 emit: Callable[[str, dict], None], tracker: CostTracker, check: Callable[[], None], speed: float,
                 stopped: Callable[[], bool], fails: str | None = None):
        start = {"runId": run_id, "prompt": prompt, "settings": {"costCap": cap, "maxHealAttempts": max_heal}}
        super().__init__(start, emit=lambda e: None, tool=lambda r: {}, speed=speed, fails=fails)
        self._graph_emit = emit
        self.tracker = tracker
        self._check = check
        self._stopped = stopped
        self.files = dict(files)
        self.heal_attempt = heal_attempt

    # The graph's emitter checks every event against the contract.
    def emit(self, type_: str, payload: dict[str, Any]) -> None:
        self._graph_emit(type_, payload)

    def wait(self, ms: float) -> None:
        self._check()
        if self._stop.wait(ms * self.speed / 1000) or self._stopped():
            from ..fake.run import Stopped
            raise Stopped()
        self._check()

    def charge(self, usd: float, tokens: int) -> None:
        self.tracker.add(usd, tokens)
        self.cost = self.tracker.cost

    def wait_for(self, gate_id: str) -> dict:
        raise RuntimeError("the continuation does not wait for gates itself")

    # ---------------- the parts the graph runs as nodes ----------------

    def commit(self, gate_id: str, started_monotonic: float | None = None, files: list[str] | None = None,
               tests: tuple[int, int] | None = None, acknowledged: list[str] | None = None) -> None:
        files = list(self.files) if files is None else list(files)
        passing, total = tests if tests else (len(S.TEST_NAMES), len(S.TEST_NAMES))
        resolved = {"gateId": gate_id, "kind": "review", "decision": "approved", "edited": False}
        if acknowledged:
            resolved["acknowledged"] = list(acknowledged)
        self.emit("gate.resolved", resolved)
        self.finished_("review", "You approved the changes.")
        self.started_("devops", "Committing the change")
        self.progress("devops", f"Committed {len(files)} files to the run branch", "git commit")
        self.emit("commit.created", {"sha": S.commit_sha(self.run_id), "message": S.title_from_prompt(self.prompt), "branch": f"krevu/{self.run_id}", "files": files})
        self.finished_("devops", "Change committed.")
        import time
        duration = int((time.monotonic() - (started_monotonic or self.started)) * 1000)
        self.emit("run.finished", {"stats": {"filesChanged": len(files), "testsPassing": passing, "testsTotal": total,
                                             "cost": round(self.tracker.cost, 6), "durationMs": max(duration, 0)}})
