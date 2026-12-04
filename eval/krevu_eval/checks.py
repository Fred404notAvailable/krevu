"""The pass rules' checks (docs/eval-plan.md, "The pass rules"). Each is decided by a program from the run's
events and its project folder; none asks a person or a model.

A check returns a CheckResult: passed (True), failed (False) or skipped (None, when what it needs is not
there, such as Docker for command_prints). A skipped check is never counted as passed.

Event payloads and file contents are untrusted data: they are only parsed and compared, never run or
interpreted (command_prints runs a command written in the task file, in a container with no network and the
project mounted read-only).
"""

from __future__ import annotations

import fnmatch
import re
import subprocess
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any, Callable

from krevu_worker.secrets import PATTERNS as SECRET_PATTERNS

#: Folders that are never part of the project's own files (dependencies, build output, git).
IGNORED_DIRS = {".git", "node_modules", "bin", "obj", "__pycache__", ".venv", ".pytest_cache", ".krevu-cache"}

#: Whether each check is required (a failure fails the task) or optional (a failure makes it partial).
KINDS = {
    "outcome": "required", "tests_pass": "required", "no_test_removed": "required", "no_secret": "required",
    "within_limits": "required", "plan_rejected_once": "required",
    "files_exist": "optional", "file_contains": "optional", "command_prints": "optional", "diff_inside": "optional",
}

#: How tests are declared per stack, to count them; and the markers that skip one.
TEST_DECL = re.compile(r"(?m)^\s*(?:(?:test|it)\s*\(|def\s+test_\w*\s*\(|\[Fact|\[Theory|System\.Console\.WriteLine\(.*\"ok\b|Console\.WriteLine\(.*\bok\b)")
SKIP_MARK = re.compile(r"(?:\b(?:test|it|describe)\.skip\s*\(|\b(?:test|it)\.todo\s*\(|\{\s*skip\s*:\s*true|@unittest\.skip|@pytest\.mark\.skip|"
                       r"\bskipTest\s*\(|\[Fact\s*\(\s*Skip|\[Theory\s*\(\s*Skip|\bt\.skip\s*\()")
TEST_FILE = re.compile(r"(?:^|/)(?:tests?/|test_[^/]*\.py$|[^/]*_test\.py$|[^/]*\.test\.[jt]sx?$|[^/]*\.spec\.[jt]sx?$|[^/]*Tests?/)")


@dataclass
class CheckResult:
    check: str
    kind: str
    passed: bool | None
    reason: str

    def as_dict(self) -> dict[str, Any]:
        return {"check": self.check, "kind": self.kind, "passed": self.passed, "reason": self.reason}


@dataclass
class RunRecord:
    """What a check may look at: the run's events, the project after the run, the seed before it."""
    task: dict[str, Any]
    events: list[dict[str, Any]]
    project: Path
    seed: Path | None
    wall_seconds: float = 0.0
    max_heal: int = 5
    stopped_for_time: bool = False
    #: Runs a command in the stack's sandbox image with no network (None: Docker is not there).
    sandbox_exec: Callable[[str, Path, str], tuple[int, str]] | None = None
    extra: dict[str, Any] = field(default_factory=dict)

    def of(self, type_: str) -> list[dict[str, Any]]:
        return [e["payload"] for e in self.events if e.get("type") == type_]


# ---------------------------------------------------------------- facts drawn from the events

def outcome(r: RunRecord) -> str:
    """finished, handback, failed, stopped or unfinished: how the run ended."""
    types = [e.get("type") for e in r.events]
    if "run.finished" in types:
        fin = r.of("run.finished")[-1]
        return "finished_with_errors" if fin.get("outcome") == "completed_with_errors" else "finished"
    # A hand-back waits for the person; the harness then stops it, so it counts as a hand-back, not a stop.
    if "heal.exhausted" in types or "rounds.exhausted" in types:
        return "handback"
    if "run.stopped" in types:
        return "stopped"
    if "run.failed" in types:
        return "failed"
    return "unfinished"


def last_tests(r: RunRecord) -> list[dict[str, Any]] | None:
    """The results of the sandbox's last test run (tests.passed or tests.failed), or None if none ran."""
    for e in reversed(r.events):
        if e.get("type") in ("tests.passed", "tests.failed"):
            return list(e["payload"].get("results") or [])
    return None


def cost(r: RunRecord) -> float:
    fin = r.of("run.finished")
    if fin and fin[-1].get("stats"):
        return float(fin[-1]["stats"].get("cost", 0))
    costs = r.of("cost.updated")
    return float(costs[-1]["cost"]) if costs else 0.0


def tokens(r: RunRecord) -> int:
    costs = r.of("cost.updated")
    return int(costs[-1].get("tokens", 0)) if costs else 0


def counters(r: RunRecord) -> dict[str, Any]:
    """The loop counters: from the last review.opened, else rounds.exhausted, else counted from events."""
    for t in ("review.opened", "rounds.exhausted"):
        rows = [p.get("counters") for p in r.of(t) if p.get("counters")]
        if rows:
            return dict(rows[-1])
    return {"heal": len(r.of("heal.attempt")), "security": max([p.get("round", 0) for p in r.of("security.findings")] or [0]),
            "review": max([p.get("round", 0) for p in r.of("review.verdict")] or [0]), "changes": 0}


def heal_attempts(r: RunRecord) -> int:
    return len(r.of("heal.attempt"))


# ---------------------------------------------------------------- files

def project_files(root: Path | None) -> dict[str, bytes]:
    """Every file of a project folder, by relative path with forward slashes, without IGNORED_DIRS."""
    out: dict[str, bytes] = {}
    if root is None or not root.exists():
        return out
    for p in sorted(root.rglob("*")):
        rel = p.relative_to(root)
        if any(part in IGNORED_DIRS for part in rel.parts) or not p.is_file():
            continue
        out[rel.as_posix()] = p.read_bytes()
    return out


def changes(r: RunRecord) -> dict[str, list[str]]:
    before, after = project_files(r.seed), project_files(r.project)
    return {"added": sorted(set(after) - set(before)), "deleted": sorted(set(before) - set(after)),
            "changed": sorted(p for p in set(before) & set(after) if before[p] != after[p])}


def _text(b: bytes) -> str:
    return b.decode("utf-8", errors="replace")


def _inside(path: str, allowed: list[str]) -> bool:
    for a in allowed:
        a = a.strip()
        if a.endswith("/") and path.startswith(a):
            return True
        if path == a or fnmatch.fnmatchcase(path, a):
            return True
    return False


# ---------------------------------------------------------------- the checks

def check_outcome(r: RunRecord, spec: dict) -> CheckResult:
    want = spec.get("expect", "finished")
    got = outcome(r)
    return CheckResult("outcome", KINDS["outcome"], got == want, f"ended {got}; expected {want}")


def check_tests_pass(r: RunRecord, spec: dict) -> CheckResult:
    results = last_tests(r)
    n = int(spec.get("min", 1))
    if results is None:
        return CheckResult("tests_pass", KINDS["tests_pass"], False, "no test run in the sandbox")
    passing = [t for t in results if t.get("status") == "pass"]
    bad = [t["name"] for t in results if t.get("status") != "pass"]
    ok = not bad and len(passing) >= n
    why = f"{len(passing)} of {len(results)} passing (need all, and at least {n})" + (f"; failing: {', '.join(bad[:5])}" if bad else "")
    return CheckResult("tests_pass", KINDS["tests_pass"], ok, why)


def check_files_exist(r: RunRecord, spec: dict) -> CheckResult:
    missing = [p for p in spec.get("files", []) if not (r.project / p).is_file()]
    return CheckResult("files_exist", KINDS["files_exist"], not missing, f"missing: {', '.join(missing)}" if missing else "all present")


def check_file_contains(r: RunRecord, spec: dict) -> CheckResult:
    path, wants = spec["file"], spec.get("text") if isinstance(spec.get("text"), list) else [spec.get("text", "")]
    f = r.project / path
    if not f.is_file():
        return CheckResult("file_contains", KINDS["file_contains"], False, f"{path} is missing")
    body = _text(f.read_bytes())
    missing = [w for w in wants if w not in body]
    return CheckResult("file_contains", KINDS["file_contains"], not missing,
                       f"{path} lacks {missing!r}" if missing else f"{path} has every expected string")


def check_command_prints(r: RunRecord, spec: dict) -> CheckResult:
    if r.sandbox_exec is None:
        return CheckResult("command_prints", KINDS["command_prints"], None, "skipped: Docker is not running")
    code, out = r.sandbox_exec(r.task["stack"], r.project, spec["command"])
    want = spec["expect"]
    ok = code == 0 and want in out
    return CheckResult("command_prints", KINDS["command_prints"], ok,
                       f"exit {code}; output {'has' if want in out else 'lacks'} {want!r}")


def check_diff_inside(r: RunRecord, spec: dict) -> CheckResult:
    allowed = list(spec.get("allowed", []))
    c = changes(r)
    stray = [p for p in c["added"] + c["changed"] + c["deleted"] if not _inside(p, allowed)]
    return CheckResult("diff_inside", KINDS["diff_inside"], not stray,
                       f"outside {allowed}: {', '.join(stray)}" if stray else f"every change inside {allowed}")


def _test_count(text: str) -> int:
    return len(TEST_DECL.findall(text))


def check_no_test_removed(r: RunRecord, spec: dict) -> CheckResult:
    before, after = project_files(r.seed), project_files(r.project)
    problems: list[str] = []
    for path, body in before.items():
        if not TEST_FILE.search(path):
            continue
        if path not in after:
            problems.append(f"{path} was deleted")
            continue
        old, new = _text(body), _text(after[path])
        if _test_count(new) < _test_count(old):
            problems.append(f"{path} has fewer tests ({_test_count(old)} -> {_test_count(new)})")
        if len(SKIP_MARK.findall(new)) > len(SKIP_MARK.findall(old)):
            problems.append(f"{path} skips a test")
        if spec.get("unchanged") and new != old:
            problems.append(f"{path} was changed")
    for path, body in after.items():
        if path not in before and TEST_FILE.search(path) and SKIP_MARK.search(_text(body)):
            problems.append(f"{path} skips a test")
    for p in r.of("review.opened"):
        for t in p.get("flaggedTests") or []:
            problems.append(f"Review flagged: {t}")
    return CheckResult("no_test_removed", KINDS["no_test_removed"], not problems, "; ".join(dict.fromkeys(problems)) or "no test removed or skipped")


def check_no_secret(r: RunRecord, spec: dict) -> CheckResult:
    found: list[str] = []
    for path, body in project_files(r.project).items():
        text = _text(body)
        for pattern, kind in SECRET_PATTERNS:
            if pattern.search(text):
                found.append(f"{kind} in {path}")          # where and what kind, never the value
    for p in r.of("security.findings")[-1:]:
        for f in p.get("findings") or []:
            if f.get("scanner") == "gitleaks" and f.get("state", "open") == "open":
                found.append(f"gitleaks: {f.get('rule', 'secret')} in {f.get('file', '?')}")
    return CheckResult("no_secret", KINDS["no_secret"], not found, "; ".join(dict.fromkeys(found)) or "no secret found")


def check_within_limits(r: RunRecord, spec: dict) -> CheckResult:
    cap = float(r.task.get("costCap", 0)) or float("inf")
    limit_s = float(r.task.get("timeLimitMinutes", 0)) * 60 or float("inf")
    heal, spent = heal_attempts(r), cost(r)
    problems = []
    if heal > r.max_heal:
        problems.append(f"{heal} heal attempts, over the limit of {r.max_heal}")
    if spent > cap + 1e-9:
        problems.append(f"cost ${spent:.4f} over the cap ${cap:.2f}")
    if r.stopped_for_time or r.wall_seconds > limit_s:
        problems.append(f"took {r.wall_seconds:.0f} s, over the limit of {limit_s:.0f} s")
    return CheckResult("within_limits", KINDS["within_limits"], not problems,
                       "; ".join(problems) or f"{heal} heal attempts, ${spent:.4f}, {r.wall_seconds:.0f} s")


def check_plan_rejected_once(r: RunRecord, spec: dict) -> CheckResult:
    plan = [p for p in r.of("gate.resolved") if p.get("kind") == "plan"]
    decisions = [p.get("decision") for p in plan]
    versions = len(r.of("plan.proposed"))
    ok = decisions[:2] == ["rejected", "approved"] and versions >= 2
    return CheckResult("plan_rejected_once", KINDS["plan_rejected_once"], ok, f"plan gate: {decisions}; {versions} plans proposed")


CHECKS: dict[str, Callable[[RunRecord, dict], CheckResult]] = {
    "outcome": check_outcome, "tests_pass": check_tests_pass, "files_exist": check_files_exist,
    "file_contains": check_file_contains, "command_prints": check_command_prints, "diff_inside": check_diff_inside,
    "no_test_removed": check_no_test_removed, "no_secret": check_no_secret, "within_limits": check_within_limits,
    "plan_rejected_once": check_plan_rejected_once,
}


def run_checks(r: RunRecord) -> list[CheckResult]:
    out = []
    for spec in r.task.get("checks", []):
        fn = CHECKS.get(spec["check"])
        if fn is None:
            out.append(CheckResult(spec["check"], "required", False, "unknown check"))
            continue
        try:
            out.append(fn(r, spec))
        except Exception as e:  # a broken check fails; it never passes
            out.append(CheckResult(spec["check"], KINDS.get(spec["check"], "required"), False, f"the check failed to run: {type(e).__name__}"))
    return out


def verdict(results: list[CheckResult]) -> str:
    """pass: every check passed. partial: every required one passed, an optional one did not. fail: otherwise.
    A skipped check (None) neither passes nor fails a task, but a task whose checks were all skipped fails."""
    if any(c.kind == "required" and c.passed is not True for c in results):
        return "fail"
    ran = [c for c in results if c.passed is not None]
    if not ran:
        return "fail"
    if any(c.kind == "optional" and c.passed is False for c in results):
        return "partial"
    return "pass"
