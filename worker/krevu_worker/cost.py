"""The per-run cost tracker (docs/model.md, "Cost control").

- Before every model call: the worst case (counted input tokens as cache misses,
  plus max_tokens of output, at the rate in force now) must fit under the cap.
  If it does not, the call is not made: budget.reached is emitted and CapReached
  raised; the run stops with run.stopped(cost_cap) and can go on after the cap
  is raised.
- After every call: the real cost from the usage record is added and
  cost.updated is emitted.

The tracker keeps no state of its own on disk; the graph keeps cost and tokens in
the run's checkpointed state and the ledger (see graph/runner.py).
"""

from __future__ import annotations

import logging
import threading

import datetime as dt
from typing import Callable

from .model.base import Message, Usage, count_tokens
from .model.config import ModelConfig

Emit = Callable[[str, dict], None]


class CapReached(Exception):
    """A call would cross, or the run has reached, its cost cap."""

    def __init__(self, cost: float, cap: float, needed: float = 0.0):
        super().__init__(f"cost {cost:.4f} + {needed:.4f} would cross the cap {cap:.2f}")
        self.cost, self.cap, self.needed = cost, cap, needed


def _round(x: float) -> float:
    return round(x, 6)


class CostTracker:
    def __init__(self, config: ModelConfig, cap: float, emit: Emit, cost: float = 0.0, tokens: int = 0,
                 now: Callable[[], dt.datetime] = lambda: dt.datetime.now(dt.timezone.utc)):
        self.config = config
        self.cap = float(cap)
        self.emit = emit
        self.cost = float(cost)
        self.tokens = int(tokens)
        self.now = now
        #: The worst case of calls in flight (parallel sub-agents): a new call must fit beside them.
        self.reserved = 0.0
        self._lock = threading.RLock()

    # ---------------- before and after a call ----------------

    def worst_case(self, messages: list[Message], max_tokens: int) -> float:
        return self.config.worst_case(count_tokens(messages), max_tokens, self.now())

    def precheck(self, messages: list[Message], max_tokens: int) -> float:
        """Raises CapReached (after emitting budget.reached) when the call could cross the cap, counting
        the worst case of calls already in flight. Otherwise reserves this call's worst case and returns
        it; record() or release() gives it back."""
        needed = self.worst_case(messages, max_tokens)
        with self._lock:
            if self.cost + self.reserved + needed > self.cap:
                self.emit("budget.reached", {"cost": _round(self.cost), "cap": self.cap})
                raise CapReached(self.cost, self.cap, needed)
            self.reserved += needed
        return needed

    def release(self, reserved: float) -> None:
        """A call that failed gives its reservation back."""
        with self._lock:
            self.reserved = max(0.0, self.reserved - reserved)

    def record(self, usage: Usage, reserved: float = 0.0) -> float:
        """Add a finished call's real cost and emit cost.updated. Returns the call's cost."""
        spent = self.config.cost(usage, self.now())
        with self._lock:
            self.reserved = max(0.0, self.reserved - reserved)
            self.cost += spent
            self.tokens += usage.input_tokens + usage.output_tokens
            # This call's own split (input with the cached part, and output), so the trace can tell them apart.
            self._updated({"input": max(0, int(usage.input_tokens)), "cached": max(0, min(int(usage.cached_input_tokens), int(usage.input_tokens))),
                           "output": max(0, int(usage.output_tokens))})
        return spent

    def raise_cap(self, cap: float) -> None:
        self.cap = float(cap)

    def _updated(self, call: dict[str, int] | None = None) -> None:
        payload: dict = {"cost": _round(self.cost), "tokens": self.tokens, "cap": self.cap, "remaining": _round(self.cap - self.cost)}
        if call is not None:
            payload["call"] = call
        self.emit("cost.updated", payload)


def call_model(client, tracker: CostTracker, config: ModelConfig, agent: str, step: str, messages: list[Message],
               response_format: dict | None = None, tools: list[dict] | None = None, before: Callable[[], None] | None = None,
               *, max_tokens: int | None = None, thinking: bool | None = None):
    """One model call for an agent: its max_tokens and thinking setting from config/model.json,
    the cost check first, the cost record after. `before` runs right before the call (stop and pause checks)."""
    a = config.agent(agent)
    cap_tokens = max_tokens if max_tokens is not None else a.max_tokens
    use_thinking = thinking if thinking is not None else a.thinking
    reserved = tracker.precheck(messages, cap_tokens) or 0.0
    try:
        if before:
            before()
        completion = client.complete(messages, tools, response_format, max_tokens=cap_tokens, thinking=use_thinking,
                                     reasoning_effort=a.reasoning_effort if use_thinking else None, agent=agent, step=step)
    except BaseException:
        tracker.release(reserved)
        raise
    tracker.record(completion.usage, reserved)
    _log_estimate(agent, step, messages, completion.usage)
    return completion


_tokens_log = logging.getLogger("krevu_worker.tokens")


def _log_estimate(agent: str, step: str, messages: list[Message], usage) -> None:
    """The precheck's byte-based input estimate against the provider's real count, for tuning later
    (debug output only: KREVU_WORKER_LOG=debug). The cap rules do not use it."""
    if not _tokens_log.isEnabledFor(logging.DEBUG):
        return
    estimate = count_tokens(messages)
    real = usage.input_tokens
    ratio = f"{estimate / real:.3f}" if real else "n/a"
    _tokens_log.debug("token estimate %s/%s: estimated %d input tokens, real %d, ratio %s", agent, step, estimate, real, ratio)
