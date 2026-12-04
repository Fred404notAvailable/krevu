"""Step 2: cost is checked before every call and recorded after it."""

from __future__ import annotations

import datetime as dt

import pytest

from krevu_worker.cost import CapReached, CostTracker, call_model
from krevu_worker.model import ScriptedModelClient, Usage, count_tokens, load_config

CONFIG = load_config()
PEAK = dt.datetime(2026, 11, 30, 2, 0, tzinfo=dt.timezone.utc)
OFF = dt.datetime(2026, 11, 29, 12, 0, tzinfo=dt.timezone.utc)   # a Sunday


def tracker(cap, at=PEAK, cost=0.0):
    events = []
    return CostTracker(CONFIG, cap, lambda t, p: events.append((t, p)), cost=cost, now=lambda: at), events


MSGS = [{"role": "user", "content": "Build a REST API with auth. " * 40}]


def test_every_call_gets_modest_max_tokens_and_is_recorded():
    t, events = tracker(1.0)
    client = ScriptedModelClient()
    call_model(client, t, CONFIG, "prompt_optimizer", "select", MSGS)
    call = client.calls[0]
    assert call["max_tokens"] == CONFIG.agent("prompt_optimizer").max_tokens and call["thinking"] is False
    (kind, payload), = events
    assert kind == "cost.updated" and payload["cost"] > 0 and payload["tokens"] > 0 and payload["cap"] == 1.0
    assert payload["remaining"] == pytest.approx(1.0 - payload["cost"])


def test_the_architect_thinks():
    t, _ = tracker(1.0)
    client = ScriptedModelClient()
    call_model(client, t, CONFIG, "architect", "plan", MSGS)
    assert client.calls[0]["thinking"] is True and client.calls[0]["max_tokens"] == CONFIG.agent("architect").max_tokens


def test_a_call_that_could_cross_the_cap_is_not_made():
    worst = CONFIG.worst_case(count_tokens(MSGS), CONFIG.agent("architect").max_tokens, PEAK)
    t, events = tracker(cap=worst * 0.99)
    client = ScriptedModelClient()
    with pytest.raises(CapReached):
        call_model(client, t, CONFIG, "architect", "plan", MSGS)
    assert client.calls == []                          # never called
    assert events == [("budget.reached", {"cost": 0.0, "cap": worst * 0.99})]


def test_exactly_enough_room_is_enough():
    worst = CONFIG.worst_case(count_tokens(MSGS), CONFIG.agent("architect").max_tokens, PEAK)
    t, _ = tracker(cap=worst)
    call_model(ScriptedModelClient(), t, CONFIG, "architect", "plan", MSGS)


def test_off_peak_is_cheaper_so_more_fits():
    worst_peak = CONFIG.worst_case(count_tokens(MSGS), 6000, PEAK)
    worst_off = CONFIG.worst_case(count_tokens(MSGS), 6000, OFF)
    assert worst_off == pytest.approx(worst_peak / 2)
    t, _ = tracker(cap=worst_peak * 0.75, at=OFF)
    call_model(ScriptedModelClient(), t, CONFIG, "architect", "plan", MSGS)


def test_the_real_cost_comes_from_usage():
    t, events = tracker(1.0)
    spent = t.record(Usage(input_tokens=1000, cached_input_tokens=1000, output_tokens=0))
    assert spent == pytest.approx(1000 * CONFIG.peak.input_cache_hit)
    assert events[-1][1]["tokens"] == 1000


def test_raising_the_cap_lets_the_call_through():
    t, _ = tracker(cap=0.0001)
    with pytest.raises(CapReached):
        call_model(ScriptedModelClient(), t, CONFIG, "architect", "plan", MSGS)
    t.raise_cap(1.0)
    call_model(ScriptedModelClient(), t, CONFIG, "architect", "plan", MSGS)


def test_the_estimate_against_real_usage_is_logged_in_debug_output(caplog):
    """Phase 4, Step A: the precheck keeps its byte-based estimate; each real usage record logs the ratio."""
    import logging
    from krevu_worker.cost import CostTracker, call_model
    from krevu_worker.model import ScriptedModelClient, load_config
    from krevu_worker.model.base import count_tokens
    config = load_config()
    client = ScriptedModelClient({"prompt_optimizer/select": [{"json": {"skills": []}, "usage": {"input": 50, "output": 5}}]})
    tracker = CostTracker(config, 1.0, lambda t, p: None)
    messages = [{"role": "user", "content": "x" * 300}]
    with caplog.at_level(logging.DEBUG, logger="krevu_worker.tokens"):
        call_model(client, tracker, config, "prompt_optimizer", "select", messages)
    estimate = count_tokens(messages)
    line = next(r.getMessage() for r in caplog.records if r.name == "krevu_worker.tokens")
    assert f"estimated {estimate} input tokens, real 50, ratio {estimate / 50:.3f}" in line
    with caplog.at_level(logging.INFO, logger="krevu_worker.tokens"):
        caplog.clear()
        call_model(client, tracker, config, "prompt_optimizer", "select", messages)
    assert not [r for r in caplog.records if r.name == "krevu_worker.tokens"]


def test_each_cost_record_says_how_its_call_split():
    """From Phase 6 on: input (cached included), the cached part and output, per call, adding up to the tokens."""
    t, events = tracker(1.0)
    t.record(Usage(input_tokens=4800, cached_input_tokens=3200, output_tokens=400))
    t.record(Usage(input_tokens=1000, cached_input_tokens=0, output_tokens=50))
    calls = [p["call"] for _, p in events]
    assert calls == [{"input": 4800, "cached": 3200, "output": 400}, {"input": 1000, "cached": 0, "output": 50}]
    assert events[-1][1]["tokens"] == sum(c["input"] + c["output"] for c in calls)
    # A provider that reports more cached tokens than input is clamped, never trusted past the input.
    t.record(Usage(input_tokens=10, cached_input_tokens=99, output_tokens=1))
    assert events[-1][1]["call"] == {"input": 10, "cached": 10, "output": 1}
