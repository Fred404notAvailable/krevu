"""QA: runs the project's tests in the sandbox (test.run, through the API's tool gate) and turns
the result into events and structured data. A node of its own, not part of the Developer.

QA makes no model call: the API's test.run already reports passed, the tests by name, the first
failure messages and the files they point at. QA reports them (tests.started, log lines,
tests.passed or tests.failed) and returns the report for the heal loop.
"""

from __future__ import annotations

from dataclasses import dataclass, field
import os
import re
from typing import Any

from .context import AgentContext

AGENT = "qa"
#: Log lines of a test run shown in the terminal (the full log is in the report).
MAX_LOG_LINES = 60
_SAFE_SUITE = re.compile(r"^[A-Za-z0-9_./:-]+$")


def _is_test_file(path: str) -> bool:
    name = path.rsplit("/", 1)[-1]
    return (
        path.startswith(("test/", "tests/", "__tests__/"))
        or "/tests/" in path
        or "/test/" in path
        or ".test." in name
        or ".spec." in name
        or name.startswith("test_")
        or name.endswith(("_test.py", "Tests.cs", "Test.cs"))
    )


def pick_target_suite(previous_report: dict[str, Any] | None) -> str | None:
    """For fail-fast heal loops: isolate a single unambiguous failing test file to run first."""
    if os.environ.get("KREVU_FAIL_FAST_TESTS", "1").strip().lower() in ("0", "false", "no", "off"):
        return None
    if not isinstance(previous_report, dict):
        return None
    candidates = [
        str(p).strip()
        for p in (previous_report.get("failingFiles") or [])
        if isinstance(p, str) and _is_test_file(p.strip()) and _SAFE_SUITE.match(p.strip())
    ]
    unique = list(dict.fromkeys(candidates))
    return unique[0] if len(unique) == 1 else None


@dataclass
class QaReport:
    passed: bool
    tests: list[dict[str, str]] = field(default_factory=list)
    failures: list[dict[str, Any]] = field(default_factory=list)
    failing_files: list[str] = field(default_factory=list)
    skipped: list[str] = field(default_factory=list)
    log: str = ""
    error: str | None = None

    @property
    def signature(self) -> str:
        """What failed, for spotting a loop that repeats itself."""
        return "\n".join(f"{f.get('name')}: {f.get('message')}" for f in self.failures) or (self.error or "")

    def as_dict(self) -> dict[str, Any]:
        return {"passed": self.passed, "tests": self.tests, "failures": self.failures, "failingFiles": self.failing_files,
                "skipped": self.skipped, "log": self.log, "error": self.error}


def results(report: QaReport) -> list[dict]:
    status = {"passed": "pass", "failed": "fail", "skipped": "pending"}
    return [{"name": t["name"], "status": status.get(t["outcome"], "pending")} for t in report.tests]


def first_failure(report: QaReport) -> dict:
    """The FailedTest the screens show: "<test> <what happened>" (as the mock words it), and the failing line quoted."""
    if report.failures:
        f = report.failures[0]
        lines = [l for l in str(f.get("message") or "").splitlines() if l.strip()]
        quote = lines[0].strip() if lines else "failed"
        where = f" ({f['location']})" if f.get("location") else ""
        name = str(f.get("name") or "the tests")
        return {"name": name, "message": f"{name} {quote}{where}", "quote": quote[:300]}
    return {"name": "the tests", "message": report.error or "The test command failed.", "quote": (report.error or "failed")[:300]}


def run(ctx: AgentContext, attempt: int, previous: list[str] | None = None,
        suite: str | None = None) -> QaReport:
    step = (f"Re-running {suite}" if suite else "Running the tests again") if attempt else "Running the tests"
    ctx.emit("agent.started", {"agent": AGENT, "step": step})
    ctx.emit("tests.started", {"tests": previous or []})
    ctx.check()
    answer = ctx.tools.call(AGENT, "test.run", {"suite": suite} if suite else {})
    if not answer.ok:
        report = QaReport(False, error=f"The tests could not run: {answer.message}")
        ctx.emit("log.line", {"agent": AGENT, "stream": "stderr", "text": report.error})
        ctx.emit("tests.failed", {"failed": first_failure(report), "results": []})
        ctx.emit("agent.finished", {"agent": AGENT, "summary": report.error})
        return report
    r = answer.result
    report = QaReport(bool(r.get("passed")), list(r.get("tests") or []), list(r.get("failures") or []),
                      list(r.get("failingFiles") or []), list(r.get("skipped") or []), str(r.get("log") or ""))
    ctx.emit("log.line", {"agent": AGENT, "stream": "system", "text": f"$ {r.get('command', 'test')}"})
    lines = report.log.splitlines()
    for line in lines[-MAX_LOG_LINES:]:
        if line.strip():
            ctx.emit("log.line", {"agent": AGENT, "stream": "stdout", "text": line[:500]})
    total, failed = len(report.tests), sum(t["outcome"] == "failed" for t in report.tests)
    if report.passed:
        ctx.emit("tests.passed", {"results": results(report)})
        skipped = f" ({len(report.skipped)} skipped)" if report.skipped else ""
        ctx.emit("agent.finished", {"agent": AGENT, "summary": f"All {total} tests pass{skipped}." if total else "The tests pass."})
    else:
        ctx.emit("tests.failed", {"failed": first_failure(report), "results": results(report)})
        ctx.emit("agent.finished", {"agent": AGENT, "summary": f"{failed} of {total} tests fail." if total else "The tests fail."})
    return report
