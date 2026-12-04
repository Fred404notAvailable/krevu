"""Phase 5, Step 6: Stop and a restart in Security, Review and DevOps. A node that did not finish runs
again from its start after a restart; what finished before it is not run again; Export never copies twice;
DevOps never makes a second commit."""

from __future__ import annotations

from graph_harness import Harness
from test_graph import finish


class WorkerDied(Exception):
    """What the hook raises: the worker process ends in the middle of a node."""


def once(pred=lambda r: True, before=None):
    """A hook that raises the first time a request matches (after running `before`, if given)."""
    fired = []

    def hook(request: dict) -> None:
        if not fired and pred(request):
            fired.append(request)
            if before:
                before(request)
            raise WorkerDied("the worker died here")
    return hook


def restart(h: Harness) -> None:
    """The run failed when the worker died; a new worker finds it mid-node and resumes from the checkpoint."""
    h.wait(lambda ev: ev[-1]["type"] == "run.failed")
    h.idle()
    h.run._set(status="running", reason=None)        # what a worker death leaves: running, mid-node
    h.run = h.new_run()
    assert h.run.recover() == "resumed"


def count(h: Harness, type_: str) -> int:
    return h.types().count(type_)


def requests(h: Harness, tool: str) -> list[dict]:
    return [r for r in h.tools.requests if r["tool"] == tool]


def test_a_restart_in_security_scans_again_and_nothing_before_it_runs_twice(tmp_path):
    h = Harness(tmp_path)
    h.tools.hooks["security.scan"] = once()
    h.start()
    assert h.answer("approve")
    restart(h)
    developer_calls = len(h.model_calls("developer"))
    h.answer("approve", n=2)
    finish(h)
    assert len(requests(h, "security.scan")) == 2         # the crashed scan, and the one after the restart
    assert count(h, "security.findings") == 1 and count(h, "tests.started") == 1
    assert len(h.model_calls("developer")) == developer_calls
    assert len(h.tools.commits) == 1


def test_a_restart_in_review_reviews_again_without_scanning_again(tmp_path):
    h = Harness(tmp_path)
    h.tools.hooks["sandbox.diff"] = once(lambda r: r["agent"] == "review")
    h.start()
    assert h.answer("approve")
    restart(h)
    h.answer("approve", n=2)
    finish(h)
    assert count(h, "security.findings") == 1 and count(h, "review.verdict") == 1
    assert len(h.model_calls("review")) == 1               # the crash came before the model call


def test_a_restart_after_export_commits_without_copying_again(tmp_path):
    h = Harness(tmp_path)
    h.tools.hooks["git.commit"] = once()
    h.start()
    assert h.answer("approve")
    assert h.answer("approve", n=2)
    restart(h)
    finish(h)
    assert len(requests(h, "sandbox.export")) == 1         # Export finished before the crash: never run again
    assert len(h.tools.commits) == 1 and h.types().count("commit.created") == 1
    assert h.events[-1]["type"] == "run.finished" and "outcome" not in h.events[-1]["payload"]


def test_a_commit_made_before_the_worker_died_is_not_made_again(tmp_path):
    h = Harness(tmp_path)

    def made(request: dict) -> None:
        # git committed, then the worker died before it heard back.
        h.tools.commits.append({"sha": "d" * 40, "paths": request["arguments"]["paths"]})
        h.tools.git["existing"] = "d" * 40

    h.tools.hooks["git.commit"] = once(before=made)
    h.start()
    assert h.answer("approve")
    assert h.answer("approve", n=2)
    restart(h)
    finish(h)
    assert len(h.tools.commits) == 1
    created = [e["payload"] for e in h.events if e["type"] == "commit.created"]
    assert created == [created[0]] and created[0]["sha"] == "d" * 40 and created[0]["created"] is False
    assert len(h.model_calls("devops")) == 1               # the subject was written once, before the crash


def test_stop_during_security_ends_the_run_before_review(tmp_path):
    h = Harness(tmp_path)
    h.tools.hooks["security.scan"] = lambda r: h.run.stop()
    h.start()
    assert h.answer("approve")
    finish(h, "run.stopped")
    assert "review.verdict" not in h.types() and "gate.opened" not in h.types()[h.types().index("security.findings"):]
    assert not h.tools.commits and h.tools.project == h.tools.baseline


def test_stop_during_review_ends_the_run_with_nothing_exported(tmp_path):
    h = Harness(tmp_path)
    h.tools.hooks["sandbox.diff"] = lambda r: h.run.stop() if r["agent"] == "review" else None
    h.start()
    assert h.answer("approve")
    finish(h, "run.stopped")
    assert not requests(h, "sandbox.export") and not h.tools.commits


def test_stop_during_devops_leaves_the_exported_files_and_makes_no_commit(tmp_path):
    h = Harness(tmp_path)
    h.tools.hooks["git.preflight"] = lambda r: h.run.stop() if h.tools.review_approved else None
    h.start()
    assert h.answer("approve")
    assert h.answer("approve", n=2)
    finish(h, "run.stopped")
    assert len(requests(h, "sandbox.export")) == 1 and not h.tools.commits
