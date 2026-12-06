"""Phase 7, Step A: Krevu's checkpoint types are on LangGraph's msgpack allow-list (strict).

- A checkpoint written before the change (LangGraph's default serializer) still loads, as Krevu's types, with no
  "Deserializing unregistered type" warning.
- A type that is not on the list is refused: it comes back as plain data, never rebuilt as an object.
"""

from __future__ import annotations

import logging
import sqlite3

from pydantic import BaseModel
from langgraph.checkpoint.base import empty_checkpoint
from langgraph.checkpoint.sqlite import SqliteSaver

from krevu_worker.graph.runner import CHECKPOINT_TYPES, Checkpoints, checkpoint_serde
from krevu_worker.graph.state import GateDecision, RunState

CFG = {"configurable": {"thread_id": "run_t", "checkpoint_ns": ""}}


class Stranger(BaseModel):
    """A type no checkpoint of Krevu's should hold."""
    x: int = 1


def write_old(conn: sqlite3.Connection, values: dict) -> None:
    """A checkpoint as Phase 6 wrote it: LangGraph's default serializer."""
    cp = empty_checkpoint()
    cp["channel_values"] = values
    SqliteSaver(conn).put(CFG, cp, {}, {})


def test_krevus_checkpoint_types_are_listed():
    assert ("krevu_worker.graph.state", "GateDecision") in CHECKPOINT_TYPES
    assert ("krevu_worker.graph.state", "RunState") in CHECKPOINT_TYPES


def test_an_old_checkpoint_still_loads_without_the_warning(tmp_path, caplog):
    cps = Checkpoints(str(tmp_path / "checkpoints.db"))
    try:
        decision = GateDecision(gate_id="gate_1", kind="plan", decision="approved", comment="ok")
        state = RunState(run_id="run_t", prompt="p", project_id="prj_1", cost_cap=1.0, decisions=[decision])
        write_old(cps.conn, {"decisions": [decision], "state": state})
        with caplog.at_level(logging.WARNING):
            got = cps.saver.get_tuple(CFG).checkpoint["channel_values"]
        assert got["decisions"] == [decision] and isinstance(got["decisions"][0], GateDecision)
        assert isinstance(got["state"], RunState) and got["state"].decisions == [decision]
        assert not [r for r in caplog.records if "unregistered" in r.getMessage().lower()]
    finally:
        cps.close()


def test_an_unlisted_type_is_refused(tmp_path, caplog):
    conn = sqlite3.connect(str(tmp_path / "c.db"), check_same_thread=False)
    write_old(conn, {"other": Stranger(x=7)})
    with caplog.at_level(logging.WARNING):
        got = SqliteSaver(conn, serde=checkpoint_serde()).get_tuple(CFG).checkpoint["channel_values"]
    assert not isinstance(got["other"], Stranger)
    assert got["other"] == {"x": 7}                                   # plain data, not an object
    assert any("Blocked deserialization" in r.getMessage() for r in caplog.records)
    conn.close()
