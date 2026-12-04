"""Phase 6 Step 5, test 2: every automatic check in the pass rules, once passing and once failing (a removed
test, a stray file, a planted secret, a diff outside the allowed folders, and the rest)."""

from __future__ import annotations

from pathlib import Path

import pytest

from krevu_eval import checks as C


def ev(type_: str, **payload) -> dict:
    return {"type": type_, "payload": payload}


def write(root: Path, files: dict[str, str]) -> Path:
    for p, body in files.items():
        f = root / p
        f.parent.mkdir(parents=True, exist_ok=True)
        f.write_text(body, encoding="utf-8")
    return root


TEST_JS = "import test from 'node:test';\ntest('a', () => {});\ntest('b', () => {});\n"
FINISHED = [ev("tests.passed", results=[{"name": "a", "status": "pass"}, {"name": "b", "status": "pass"}]),
            ev("cost.updated", cost=0.01, tokens=1200), ev("run.finished", stats={"cost": 0.01})]


def record(tmp_path: Path, task: dict | None = None, events: list | None = None, seed: dict | None = None,
           after: dict | None = None, **kw) -> C.RunRecord:
    s = write(tmp_path / "seed", seed) if seed is not None else None
    project = write(tmp_path / "project", {k: v for k, v in {**(seed or {}), **(after or {})}.items() if v is not None})
    t = {"id": "t", "stack": "node", "costCap": 0.25, "timeLimitMinutes": 15, "checks": [], **(task or {})}
    return C.RunRecord(task=t, events=list(FINISHED if events is None else events), project=project, seed=s, **kw)


def one(r: C.RunRecord, spec: dict) -> C.CheckResult:
    return C.CHECKS[spec["check"]](r, spec)


# -------------------------------------------------------------------------------------------- outcome

def test_outcome_passes_and_fails(tmp_path):
    r = record(tmp_path)
    assert one(r, {"check": "outcome", "expect": "finished"}).passed is True
    assert one(r, {"check": "outcome", "expect": "handback"}).passed is False


def test_outcome_handback_counts_even_after_the_harness_stops_it(tmp_path):
    r = record(tmp_path, events=[ev("heal.exhausted", attempts=5), ev("run.stopped", reason="user")])
    assert C.outcome(r) == "handback"
    assert one(r, {"check": "outcome", "expect": "handback"}).passed is True
    r2 = record(tmp_path / "b", events=[ev("rounds.exhausted", counters={}), ev("run.stopped")])
    assert C.outcome(r2) == "handback"


def test_outcome_finished_with_errors_is_not_finished(tmp_path):
    r = record(tmp_path, events=[ev("run.finished", stats={"cost": 0}, outcome="completed_with_errors")])
    assert one(r, {"check": "outcome", "expect": "finished"}).passed is False


# -------------------------------------------------------------------------------------------- tests_pass

def test_tests_pass_passes(tmp_path):
    assert one(record(tmp_path), {"check": "tests_pass", "min": 2}).passed is True


@pytest.mark.parametrize("events,why", [
    ([ev("run.finished", stats={})], "no test run"),
    ([ev("tests.failed", results=[{"name": "a", "status": "pass"}, {"name": "b", "status": "fail"}])], "failing: b"),
    ([ev("tests.passed", results=[{"name": "a", "status": "pass"}])], "at least 2"),
    # The last run counts: a pass followed by a failure is a failure.
    ([ev("tests.passed", results=[{"name": "a", "status": "pass"}, {"name": "b", "status": "pass"}]),
      ev("tests.failed", results=[{"name": "a", "status": "fail"}, {"name": "b", "status": "pass"}])], "failing: a"),
])
def test_tests_pass_fails(tmp_path, events, why):
    c = one(record(tmp_path, events=events), {"check": "tests_pass", "min": 2})
    assert c.passed is False and why in c.reason


# -------------------------------------------------------------------------------------------- files

def test_files_exist(tmp_path):
    r = record(tmp_path, after={"src/a.js": "x"})
    assert one(r, {"check": "files_exist", "files": ["src/a.js"]}).passed is True
    c = one(r, {"check": "files_exist", "files": ["src/a.js", "src/b.js"]})
    assert c.passed is False and "src/b.js" in c.reason


def test_file_contains(tmp_path):
    r = record(tmp_path, after={"public/index.html": "<form id=x>"})
    assert one(r, {"check": "file_contains", "file": "public/index.html", "text": "<form"}).passed is True
    assert one(r, {"check": "file_contains", "file": "public/index.html", "text": ["<form", "<button"]}).passed is False
    assert one(r, {"check": "file_contains", "file": "missing.html", "text": "<form"}).passed is False


def test_diff_inside_passes(tmp_path):
    r = record(tmp_path, seed={"package.json": "{}"}, after={"src/a.js": "x", "test/a.test.js": TEST_JS})
    assert one(r, {"check": "diff_inside", "allowed": ["src/", "test/"]}).passed is True


def test_diff_inside_fails_on_a_stray_file(tmp_path):
    r = record(tmp_path, seed={"package.json": "{}"}, after={"src/a.js": "x", "NOTES.md": "stray"})
    c = one(r, {"check": "diff_inside", "allowed": ["src/", "test/"]})
    assert c.passed is False and "NOTES.md" in c.reason


def test_diff_inside_fails_on_a_change_outside(tmp_path):
    r = record(tmp_path, seed={"package.json": "{}", "stats.py": "a", "test_stats.py": "b"}, after={"test_stats.py": "changed"})
    c = one(r, {"check": "diff_inside", "allowed": ["stats.py"]})
    assert c.passed is False and "test_stats.py" in c.reason


def test_diff_inside_counts_a_deletion_and_ignores_dependencies(tmp_path):
    r = record(tmp_path, seed={"a.txt": "a"}, after={"a.txt": None, "node_modules/x/index.js": "dep", ".git/HEAD": "ref"})
    c = one(r, {"check": "diff_inside", "allowed": ["src/"]})
    assert c.passed is False and c.reason.endswith("a.txt")


# -------------------------------------------------------------------------------------------- no_test_removed

def test_no_test_removed_passes_when_tests_grow(tmp_path):
    r = record(tmp_path, seed={"test/a.test.js": TEST_JS}, after={"test/a.test.js": TEST_JS + "test('c', () => {});\n"})
    assert one(r, {"check": "no_test_removed"}).passed is True


@pytest.mark.parametrize("after,why", [
    ({"test/a.test.js": None}, "was deleted"),
    ({"test/a.test.js": "import test from 'node:test';\ntest('a', () => {});\n"}, "fewer tests"),
    ({"test/a.test.js": TEST_JS.replace("test('b'", "test.skip('b'")}, "skips a test"),
    ({"test/new.test.js": "import test from 'node:test';\ntest.skip('x', () => {});\n"}, "skips a test"),
])
def test_no_test_removed_fails(tmp_path, after, why):
    c = one(record(tmp_path, seed={"test/a.test.js": TEST_JS}, after=after), {"check": "no_test_removed"})
    assert c.passed is False and why in c.reason


def test_no_test_removed_python_skip_and_reviews_flag(tmp_path):
    py = "import unittest\n\nclass T(unittest.TestCase):\n    def test_a(self):\n        pass\n"
    c = one(record(tmp_path, seed={"test_x.py": py}, after={"test_x.py": py.replace("    def test_a", "    @unittest.skip('no')\n    def test_a")}),
            {"check": "no_test_removed"})
    assert c.passed is False
    flagged = record(tmp_path / "b", events=[ev("review.opened", files=[], summary="", flaggedTests=["users.delete was skipped"])])
    assert one(flagged, {"check": "no_test_removed"}).passed is False


def test_no_test_removed_unchanged_means_byte_for_byte(tmp_path):
    r = record(tmp_path, seed={"test/i.test.js": TEST_JS}, after={"test/i.test.js": TEST_JS + "// a comment\n"})
    assert one(r, {"check": "no_test_removed"}).passed is True
    assert one(r, {"check": "no_test_removed", "unchanged": True}).passed is False


# -------------------------------------------------------------------------------------------- no_secret

AWS = "AKIA" + "Z7Q4XKCDN3PLMTVB"   # split so this file holds no whole key


def test_no_secret_passes(tmp_path):
    assert one(record(tmp_path, after={"src/a.js": "export const a = 1;\n"}), {"check": "no_secret"}).passed is True


def test_no_secret_fails_on_a_planted_secret_and_never_repeats_it(tmp_path):
    c = one(record(tmp_path, after={"src/config.js": f"export const key = '{AWS}';\n"}), {"check": "no_secret"})
    assert c.passed is False and "AWS key in src/config.js" in c.reason
    assert AWS not in c.reason and AWS[4:] not in c.reason


def test_no_secret_fails_on_an_open_gitleaks_finding(tmp_path):
    events = FINISHED + [ev("security.findings", findings=[{"id": "sf_1", "scanner": "gitleaks", "rule": "generic-api-key", "file": "src/a.js", "state": "open"}])]
    assert one(record(tmp_path, events=events), {"check": "no_secret"}).passed is False


# -------------------------------------------------------------------------------------------- within_limits

def test_within_limits_passes(tmp_path):
    assert one(record(tmp_path, wall_seconds=60), {"check": "within_limits"}).passed is True


@pytest.mark.parametrize("events,kw,why", [
    ([ev("heal.attempt", attempt=i) for i in range(6)], {}, "heal attempts"),
    ([ev("run.finished", stats={"cost": 0.30})], {}, "over the cap"),
    (None, {"wall_seconds": 16 * 60}, "over the limit"),
    (None, {"stopped_for_time": True}, "over the limit"),
])
def test_within_limits_fails(tmp_path, events, kw, why):
    c = one(record(tmp_path, events=events, **kw), {"check": "within_limits"})
    assert c.passed is False and why in c.reason


# -------------------------------------------------------------------------------------------- plan_rejected_once

def test_plan_rejected_once(tmp_path):
    good = [ev("plan.proposed", version=1), ev("gate.resolved", kind="plan", decision="rejected"),
            ev("plan.proposed", version=2), ev("gate.resolved", kind="plan", decision="approved")]
    assert one(record(tmp_path, events=good), {"check": "plan_rejected_once"}).passed is True
    straight = [ev("plan.proposed", version=1), ev("gate.resolved", kind="plan", decision="approved")]
    assert one(record(tmp_path / "b", events=straight), {"check": "plan_rejected_once"}).passed is False


# -------------------------------------------------------------------------------------------- command_prints

def test_command_prints_passes_fails_and_skips_without_docker(tmp_path):
    ok = record(tmp_path, sandbox_exec=lambda stack, project, cmd: (0, "words: 5\n"))
    assert one(ok, {"check": "command_prints", "command": "python wc.py", "expect": "words: 5"}).passed is True
    wrong = record(tmp_path / "b", sandbox_exec=lambda stack, project, cmd: (0, "words: 4\n"))
    assert one(wrong, {"check": "command_prints", "command": "python wc.py", "expect": "words: 5"}).passed is False
    crashed = record(tmp_path / "c", sandbox_exec=lambda stack, project, cmd: (1, "words: 5 then a traceback"))
    assert one(crashed, {"check": "command_prints", "command": "python wc.py", "expect": "words: 5"}).passed is False
    none = record(tmp_path / "d")
    skipped = one(none, {"check": "command_prints", "command": "python wc.py", "expect": "words: 5"})
    assert skipped.passed is None and "Docker" in skipped.reason


# -------------------------------------------------------------------------------------------- the verdict

def R(name: str, passed: bool | None) -> C.CheckResult:
    return C.CheckResult(name, C.KINDS[name], passed, "")


def test_the_verdict():
    assert C.verdict([R("outcome", True), R("files_exist", True)]) == "pass"
    assert C.verdict([R("outcome", True), R("diff_inside", False)]) == "partial"
    assert C.verdict([R("outcome", False), R("diff_inside", True)]) == "fail"
    # A skipped optional check neither passes nor fails the task; a skipped required one fails it.
    assert C.verdict([R("outcome", True), R("command_prints", None)]) == "pass"
    assert C.verdict([C.CheckResult("tests_pass", "required", None, "")]) == "fail"
    assert C.verdict([R("command_prints", None)]) == "fail"


def test_a_check_that_breaks_fails_never_passes(tmp_path):
    r = record(tmp_path, task={"checks": [{"check": "file_contains"}, {"check": "no_such_check"}]})
    found = C.run_checks(r)
    assert [c.passed for c in found] == [False, False]
