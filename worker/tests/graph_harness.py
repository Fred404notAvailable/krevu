"""Plays a GraphRun in-process with the scripted model, an in-memory project and vault behind a
fake tool gate, and a checkpoint file in a temp folder. No API, no network."""

from __future__ import annotations

import copy
import json
import threading
import time
from pathlib import Path
from typing import Any, Callable

from krevu_worker import contract_io
from krevu_worker.fake import demo
from krevu_worker.fake import script as S
from krevu_worker.graph.runner import Checkpoints, GraphRun
from krevu_worker.model import RetryingClient, ScriptedModelClient, load_config
from krevu_worker.model.config import RetryPolicy

import datetime as dt

PROMPT = "Build a REST API with auth"
#: A Monday at 02:00 UTC: peak rates, so cost tests do not depend on the time they run.
PEAK = dt.datetime(2026, 11, 30, 2, 0, tzinfo=dt.timezone.utc)
GOLDEN = Path(__file__).resolve().parents[2] / "contracts" / "golden"

#: The demo project as the real API creates it (fake/demo.py): no dependencies, Node 24.
PROJECT = dict(demo.DEMO_FILES)

VAULT = {
    "api-design-principles": ("REST API design: resources, status codes, errors.", "# API design\nUse nouns for resources.\n"),
    "owasp-audit": ("Check web apps against the OWASP Top 10.", "# OWASP audit\nCheck auth, injection and secrets.\n"),
    "nodejs-backend-patterns": ("Node.js backend patterns.", "# Node patterns\n"),
}


class FakeTools:
    """Answers ToolRequests as the API's tool gate does (docs/vault-access.md, docs/tool-policy.md).

    The sandbox is a dict: a copy of the project made on the first sandbox call; fs.read and fs.list
    read it from then on. Writes follow the API's rules: after Gate 1 (`plan` set), the calling
    task's filesAllowed only (fix-n: the plan's files and the failing tests' files; changes-n: the
    plan's files). check.run and test.run answer from check_results and test_reports."""

    def __init__(self, project: dict[str, str] | None = None, vault: dict[str, tuple[str, str]] | None = None):
        self.project = dict(PROJECT if project is None else project)
        self.vault = dict(VAULT if vault is None else vault)
        self.requests: list[dict] = []
        self.lock = threading.Lock()
        #: The approved plan, as the API reads it (the harness sets it when Gate 1 is approved).
        self.plan: Callable[[], dict | None] = lambda: None
        self.sandbox: dict[str, str] | None = None
        #: path -> fn(content) -> (exit code, output) for check.run; every file that matches is checked.
        self.check_results: dict[str, Callable[[str], tuple[int, str]]] = {}
        #: test.run answers in order (the last repeats); a passing report when empty.
        self.test_reports: list[dict] = []
        self.failing_files: list[str] = []
        #: Seconds each write waits (to see parallel tasks overlap).
        self.slow_writes = 0.0
        #: The project as the sandbox was made from it (the diff's baseline), and Gate 2's approval.
        self.baseline: dict[str, str] | None = None
        self.review_approved = False
        #: Packages deps.add installed ("name@version").
        self.installed: list[str] = []
        #: security.scan answers in order (the last repeats): {"findings": [...], "notRun": {...}}; none found when empty.
        self.scan_results: list[dict] = []
        #: The project folder's git, as git.preflight and git.commit see it: commits made ({sha, branch, paths, subject, body,
        #: init}); repository False for a folder that is not one; dirty paths; commit_error to make git.commit fail.
        self.git = {"repository": True, "branch": "main", "head": "a" * 40, "dirty": [], "authorSet": True, "existing": None}
        self.commits: list[dict] = []
        self.commit_error: str | None = None
        #: tool -> fn(request), called before the tool answers: it may raise (a worker dying mid-node) or stop the run.
        self.hooks: dict[str, Callable[[dict], None]] = {}
        #: The visual check (Phase 7). page: None for a project with no web front end (serve.start answers started:
        #: false, as the API does without a serve command or a frontend task); else fn(sandbox files, width) -> the
        #: page as the browser sees it: {"status", "title", "blank", "horizontalScroll", "missingAlt", "console": [...],
        #: "network": [...]}. mcp_calls records every mcp.call; serves counts serve.start and serve.stop.
        self.page: Callable[[dict, int], dict] | None = None
        self.mcp_calls: list[dict] = []
        self.serves = {"start": 0, "stop": 0}
        self.screenshots = 0
        #: Phase 8 Step 3: run-scoped attachment files served before Gate 1 via files.text / files.image.
        self.run_files: dict[str, str] = {}
        self.run_images: dict[str, dict] = {}

    def files(self) -> dict[str, str]:
        """What fs.read and fs.list see: the sandbox once it exists, else the project."""
        return self.sandbox if self.sandbox is not None else self.project

    def allowed(self, task_id: str | None, subagent: str | None) -> tuple[set[str] | None, str]:
        plan = self.plan()
        if plan is None:
            return None, "nothing may be written before you approve the plan at Gate 1"
        if not task_id:
            return None, "a write must name its task (taskId)"
        plan_files = {f for t in plan["tasks"] for f in t["filesAllowed"]}
        if task_id.startswith("fix-"):
            allowed = plan_files | set(self.failing_files)
            if "KREVU.md" not in plan_files:
                allowed.discard("KREVU.md")
            return allowed, ""
        if task_id.startswith("changes-"):
            return plan_files, ""
        task = next((t for t in plan["tasks"] if t["id"] == task_id), None)
        if task is None:
            return None, f"task {task_id} is not in the approved plan"
        if subagent is not None and task["subagent"] != subagent:
            return None, f"task {task_id} belongs to the {task['subagent']} sub-agent, not {subagent}"
        return set(task["filesAllowed"]), ""

    def __call__(self, request: dict) -> dict:
        contract_io.read("tool", request)
        with self.lock:
            self.requests.append(copy.deepcopy(request) | {"at": time.monotonic()})
        if (hook := self.hooks.get(request["tool"])) is not None:
            hook(request)
        base = {"contractVersion": 1, "requestId": request["requestId"], "runId": request["runId"]}
        tool, args = request["tool"], request["arguments"]

        def ok(result):
            return base | {"type": "tool_result", "result": result}

        def err(code, message):
            return base | {"type": "tool_error", "code": code, "message": message}

        work = sandbox_tool(self, request, ok, err)
        if work is not None:
            return work
        if tool == "files.text":
            fid = str(args.get("fileId", ""))
            if fid not in self.run_files:
                return err("not_found", f"no extracted text file {fid}")
            txt = self.run_files[fid]
            return ok({"fileId": fid, "text": txt, "textBytes": len(txt.encode("utf-8")), "textCut": False})
        if tool == "files.image":
            fid = str(args.get("fileId", ""))
            if fid in self.run_images:
                return ok(self.run_images[fid])
            return ok({"mimeType": "image/png", "base64": PNG_1PX, "bytes": 68})
        if tool == "fs.list":
            prefix = "" if args["path"] in (".", "") else args["path"].rstrip("/") + "/"
            names = {}
            for p in self.files():
                if p.startswith(prefix):
                    rest = p[len(prefix):]
                    head, sep, _ = rest.partition("/")
                    names[head] = "dir" if sep else "file"
            if not names and prefix:
                return err("not_found", f"{args['path']} does not exist")
            return ok({"path": args["path"], "entries": [{"name": n, "type": t} for n, t in sorted(names.items())], "truncated": False})
        if tool == "fs.read":
            if args["path"] not in self.files():
                return err("not_found", f"{args['path']} does not exist")
            lines = self.files()[args["path"]].splitlines()
            a, b = args.get("startLine", 1), args.get("endLine", len(lines))
            return ok({"path": args["path"], "text": "\n".join(lines[a - 1:b]), "startLine": a, "endLine": min(b, len(lines)),
                       "totalLines": len(lines), "truncated": False})
        if tool == "vault.search_skills":
            words = set(args["query"].lower().split())
            hits = [{"name": n, "description": d} for n, (d, _) in self.vault.items()
]
            return ok({"skills": hits})
        if tool == "vault.read_skill":
            if args["name"] not in self.vault:
                return err("not_found", f"No selected, approved skill is named {args['name']}.")
            return ok({"name": args["name"], "text": self.vault[args["name"]][1], "truncated": False})
        return err("denied", f"{tool} is not a tool here.")


def sandbox_tool(t: FakeTools, request: dict, ok, err) -> dict | None:
    """The write and run tools, in memory, with the API's rules. None for the other tools."""
    tool, args = request["tool"], request["arguments"]
    if tool not in WORK_TOOLS:
        return None
    if t.plan() is None:
        return err("denied", "nothing may be written or run before you approve the plan at Gate 1")
    with t.lock:
        if t.sandbox is None:
            t.sandbox = dict(t.project)
            t.baseline = dict(t.project)
    if tool in ("serve.start", "serve.stop", "mcp.call"):
        return visual_tool(t, tool, args, ok, err)
    if tool == "sandbox.diff":
        return ok({"files": fake_diff(t)})
    if tool in ("git.preflight", "git.commit"):
        changed = {d["path"] for d in fake_diff(t)}
        asked = args.get("paths", sorted(changed))
        if any(p not in changed for p in asked):
            return err("denied", "only the run's changes are committed")
        branch = f"krevu/run-{t_run_suffix(request['runId'])}"
        g = t.git
        if tool == "git.preflight":
            r = {"repository": g["repository"], "dirty": [p for p in g["dirty"] if p in asked], "runBranch": branch, "authorSet": g["authorSet"]}
            if g["repository"]:
                r |= {"branch": g["branch"], "head": g["head"]}
            if g["existing"]:
                r["existing"] = g["existing"]
            return ok(r)
        if request["agent"] != "devops":
            return err("denied", "only the DevOps agent commits")
        if not t.review_approved:
            return err("denied", "nothing is committed before you approve the changes at Gate 2")
        if t.commit_error:
            return err("failed", t.commit_error)
        if g["existing"]:
            return ok({"sha": g["existing"], "branch": branch, "created": False, "initialized": False, "checkedOut": False, "merge": f"git merge {branch}"})
        if not g["repository"] and not args.get("init"):
            return err("not_found", "The project folder is not a git repository.")
        sha = "%040x" % (len(t.commits) + 0xC0FFEE)
        t.commits.append({"sha": sha, "branch": branch, "paths": list(asked), "subject": args["subject"], "body": args["body"], "init": bool(args.get("init"))})
        init = not g["repository"]
        g["existing"] = sha
        g["repository"] = True
        return ok({"sha": sha, "branch": branch, "created": True, "initialized": init, "checkedOut": init, "merge": None if init else f"git merge {branch}"})
    if tool == "sandbox.export":
        if not t.review_approved:
            return err("denied", "nothing goes into the project before you approve the changes at Gate 2")
        changed = {d["path"]: d for d in fake_diff(t)}
        paths = args.get("paths", list(changed))
        written, deleted, conflicts, refused = [], [], [], []
        with t.lock:
            for p in paths:
                if p not in changed:
                    refused.append(p)
                elif t.project.get(p) != t.baseline.get(p):
                    conflicts.append(p)
                elif changed[p]["status"] == "deleted":
                    t.project.pop(p, None)
                    deleted.append(p)
                else:
                    t.project[p] = t.sandbox[p]
                    written.append(p)
        return ok({"written": written, "deleted": deleted, "conflicts": conflicts, "refused": refused})
    if tool in ("fs.write", "fs.patch", "fs.delete"):
        path = str(args.get("path", "")).replace("\\", "/")
        while path.startswith("./"):
            path = path[2:]
        if path.startswith("..") or path.startswith("/") or ".." in path.split("/"):
            return err("denied", f"{path}: '..' and absolute paths are not allowed")
        files, why = t.allowed(args.get("taskId"), request.get("subagent"))
        if files is None:
            return err("denied", why)
        if path not in files:
            return err("denied", f"{path} is not in this task's filesAllowed ({', '.join(sorted(files))}). Write only those files.")
        if t.slow_writes:
            time.sleep(t.slow_writes)
        with t.lock:
            if tool == "fs.write":
                created = path not in t.sandbox
                t.sandbox[path] = args["content"]
                return ok({"path": path, "created": created, "bytes": len(args["content"].encode()), "lines": len(args["content"].splitlines())})
            if tool == "fs.delete":
                if path not in t.sandbox:
                    return err("not_found", f"{path} does not exist in the sandbox.")
                del t.sandbox[path]
                return ok({"path": path, "deleted": True})
            text = t.sandbox.get(path)
            if text is None:
                return err("not_found", f"{path} does not exist; create it with fs.write.")
            for n, e in enumerate(args.get("edits", []), start=1):
                if text.count(e["find"]) != 1:
                    return err("invalid_arguments", f"edit {n}: the text to find must appear exactly once in {path}.")
                text = text.replace(e["find"], e["replace"])
            t.sandbox[path] = text
            return ok({"path": path, "edits": len(args.get("edits", [])), "added": 0, "removed": 0})
    if tool == "deps.add":
        plan = t.plan() or {"tasks": []}
        tid = args.get("taskId", "")
        tasks = plan["tasks"] if tid.startswith(("fix-", "changes-")) else [x for x in plan["tasks"] if x["id"] == tid]
        listed = [p for x in tasks for p in x.get("packages", []) or []]
        hit = next((p for p in listed if p["name"] == args.get("name") and p["version"] == args.get("version")), None)
        if hit is None:
            return err("denied", f"{args.get('name')} is not in the approved plan for task {tid}.")
        with t.lock:
            t.installed.append(f"{hit['name']}@{hit['version']}")
        return ok({"exitCode": 0, "stdout": "added 1 package\n", "stderr": "", "durationMs": 1, "timedOut": False, "killed": False,
                   "stdoutTruncated": False, "stderrTruncated": False, "manifest": "package.json"})
    if tool == "security.scan":
        with t.lock:
            r = t.scan_results.pop(0) if len(t.scan_results) > 1 else (t.scan_results[0] if t.scan_results else None)
        base = {"findings": [], "notRun": {}, "osvDbDate": "2026-12-04T00:00:00Z", "scanned": sorted((t.sandbox or {}).keys())}
        return ok(base | copy.deepcopy(r or {}))
    if tool == "check.run":
        for path, fn in t.check_results.items():
            if path in t.sandbox:
                code, out = fn(t.sandbox[path])
                if code:
                    return ok({"exitCode": code, "stdout": "", "stderr": out, "durationMs": 5, "timedOut": False, "killed": False,
                               "stdoutTruncated": False, "stderrTruncated": False, "command": "npm run --silent build"})
        return ok({"exitCode": 0, "stdout": "Checked.\n", "stderr": "", "durationMs": 5, "timedOut": False, "killed": False,
                   "stdoutTruncated": False, "stderrTruncated": False, "command": "npm run --silent build"})
    if tool == "test.run":
        with t.lock:
            report = t.test_reports.pop(0) if len(t.test_reports) > 1 else (t.test_reports[0] if t.test_reports else passing_report())
            t.failing_files = [] if report["passed"] else list(report["failingFiles"])
        return ok(copy.deepcopy(report))
    if tool == "shell.run":
        return ok({"exitCode": 0, "stdout": "", "stderr": "", "durationMs": 1, "timedOut": False, "killed": False,
                   "stdoutTruncated": False, "stderrTruncated": False})
    if tool == "deps.install":
        return ok({"exitCode": 0, "stdout": "installed\n", "stderr": "", "durationMs": 1, "timedOut": False, "killed": False,
                   "stdoutTruncated": False, "stderrTruncated": False, "command": "npm ci"})
    return err("denied", f"{tool} is not a tool here.")


WORK_TOOLS = ("fs.write", "fs.patch", "fs.delete", "shell.run", "check.run", "deps.install", "test.run", "sandbox.diff", "sandbox.export",
              "deps.add", "security.scan", "git.preflight", "git.commit", "serve.start", "serve.stop", "mcp.call")

PNG_1PX = ("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=")


def visual_tool(t: FakeTools, tool: str, args: dict, ok, err) -> dict:
    """serve.start, serve.stop, files.image and mcp.call (the approved Playwright server), as the API answers them."""
    if tool == "serve.start":
        t.serves["start"] += 1
        if t.page is None:
            return ok({"started": False, "reason": "The project has no web front end: .krevu/sandbox.json names no serve command and the plan has no frontend task."})
        return ok({"started": True, "ready": True, "port": 4173, "kind": "static", "log": ""})
    if tool == "serve.stop":
        t.serves["stop"] += 1
        return ok({"stopped": True})
    if tool == "files.image":
        return ok({"mimeType": "image/png", "base64": PNG_1PX, "bytes": 68})
    # mcp.call: the gate's rules in short (the API's own tests cover them in full), then the fake page.
    t.mcp_calls.append(args)
    if args.get("server") != "playwright":
        return err("denied", f"The MCP server \"{args.get('server')}\" is not enabled for agents.")
    name, a = args.get("tool"), args.get("arguments") or {}
    allowed = {"browser_navigate", "browser_resize", "browser_take_screenshot", "browser_console_messages",
               "browser_network_requests", "browser_evaluate", "browser_wait_for", "browser_close"}
    if name not in allowed:
        return err("denied", f"{name} is not on Krevu's list of playwright tools.")
    if name == "browser_navigate" and not str(a.get("url", "")).startswith("http://localhost:4173"):
        return err("denied", "browser_navigate: only localhost or 127.0.0.1 is allowed.")
    if name == "browser_evaluate" and a.get("function") != "page-facts":
        return err("denied", "browser_evaluate: only Krevu's named checks run in the page, never code.")
    width = t.__dict__.setdefault("_width", 1280)
    page = t.page(t.sandbox or {}, width) if t.page else {}
    def text(s):
        return ok({"text": s, "textBytes": len(s), "textCut": False, "isError": False, "images": [], "droppedImages": 0})
    if name == "browser_resize":
        t._width = int(a["width"])
        return text("resized")
    if name == "browser_navigate":
        return text(f"### Page\n- Page URL: {a['url']}\n- Page Title: {page.get('title', '')}")
    if name == "browser_evaluate":
        facts = {"title": page.get("title", ""), "status": page.get("status", 200), "blank": page.get("blank", False),
                 "horizontalScroll": page.get("horizontalScroll", False), "scrollWidth": 0, "missingAlt": page.get("missingAlt", []),
                 "images": 0, "width": width}
        return text("### Result\n" + json.dumps(json.dumps(facts)) + "\n### Ran Playwright code\n```js\n...\n```")
    if name == "browser_take_screenshot":
        t.screenshots += 1
        fid = f"f_{t.screenshots:020x}.png"
        return ok({"text": "", "textBytes": 0, "textCut": False, "isError": False,
                   "images": [{"fileId": fid, "mimeType": "image/png", "bytes": 68}], "droppedImages": 0})
    if name == "browser_console_messages":
        return text("### Result\n" + "\n".join(f"[ERROR] {m} @ http://localhost:4173/:0" for m in page.get("console", [])))
    if name == "browser_network_requests":
        return text("### Result\n" + "\n".join(page.get("network", [])))
    return text("ok")


def t_run_suffix(run_id: str) -> str:
    return (run_id[4:] if run_id.startswith("run_") else run_id)[:8]


def fake_diff(t: FakeTools) -> list[dict]:
    """The sandbox against the baseline, as the API's sandbox.diff answers."""
    import difflib
    out = []
    for p in sorted(set(t.sandbox or {}) | set(t.baseline or {})):
        a, b = (t.baseline or {}).get(p), (t.sandbox or {}).get(p)
        if a == b:
            continue
        lines = list(difflib.unified_diff((a or "").splitlines(keepends=True), (b or "").splitlines(keepends=True),
                                          "/dev/null" if a is None else f"a/{p}", "/dev/null" if b is None else f"b/{p}", n=3))
        added = sum(1 for l in lines if l.startswith("+") and not l.startswith("+++"))
        removed = sum(1 for l in lines if l.startswith("-") and not l.startswith("---"))
        out.append({"path": p, "status": "added" if a is None else "deleted" if b is None else "changed",
                    "added": added, "removed": removed, "diff": "".join(lines), "binary": False, "truncated": False})
    return out


def passing_report(names: list[str] | None = None) -> dict:
    names = names or list(S.TEST_NAMES)
    return {"passed": True, "exitCode": 0, "timedOut": False, "format": "tap", "total": len(names), "passedCount": len(names),
            "failedCount": 0, "skipped": [], "tests": [{"name": n, "outcome": "passed"} for n in names], "failures": [],
            "moreFailures": 0, "failingFiles": [], "log": "\n".join(f"ok {i + 1} - {n}" for i, n in enumerate(names)),
            "durationMs": 40, "command": "npm test --silent"}


def failing_report(name: str = "users.delete", message: str = "expected 404 for an unknown user\n\n200 !== 404",
                   files: list[str] | None = None, names: list[str] | None = None, skipped: list[str] | None = None) -> dict:
    names = names or list(S.TEST_NAMES)
    tests = [{"name": n, "outcome": "failed" if n == name else ("skipped" if n in (skipped or []) else "passed")} for n in names]
    return {"passed": False, "exitCode": 1, "timedOut": False, "format": "tap", "total": len(names),
            "passedCount": sum(x["outcome"] == "passed" for x in tests), "failedCount": 1, "skipped": list(skipped or []),
            "tests": tests, "failures": [{"name": name, "message": message, "location": "/workspace/tests/users.test.ts:52:1"}],
            "moreFailures": 0, "failingFiles": files if files is not None else ["tests/users.test.ts"],
            "log": f"not ok 4 - {name}\n  error: {message.splitlines()[0]}", "durationMs": 40, "command": "npm test --silent"}


class Harness:
    def __init__(self, tmp: Path, script: dict | None = None, cap: float = 2.0, tools: FakeTools | None = None,
                 checkpoints: Checkpoints | None = None, run_id: str = "run_graph",
                 retries: RetryPolicy | None = None):
        self.tmp = tmp
        self.events: list[dict] = []
        self.cond = threading.Condition()
        self.tools = tools or FakeTools()
        self.checkpoints = checkpoints or Checkpoints(str(tmp / "checkpoints.db"))
        self.config = load_config()
        self.scripted = ScriptedModelClient(script)
        self.sleeps: list[float] = []
        self.client = RetryingClient(self.scripted, retries or self.config.retry, sleep=self.sleeps.append, jitter=lambda: 0.0)
        self.run_id = run_id
        self.cap = cap
        #: Extra start settings (maxHealAttempts, maxDeveloperRounds).
        self.settings: dict = {}
        #: Set to simulate the worker process dying: its later events are lost.
        self.dead = False
        self.run = self.new_run()
        self.tools.plan = self._approved_plan

    def _approved_plan(self) -> dict | None:
        """The last plan.proposed, once a plan gate was resolved approved (what RunWork.LoadAsync reads)."""
        approved = any(e["type"] == "gate.resolved" and e["payload"]["kind"] == "plan" and e["payload"]["decision"] == "approved" for e in self.events)
        plans = [e["payload"]["plan"] for e in self.events if e["type"] == "plan.proposed"]
        return plans[-1] if approved and plans else None

    def new_run(self) -> GraphRun:
        """A fresh GraphRun over the same checkpoints: what a restarted worker builds."""
        return GraphRun(self.run_id, self._emit, self.tools, self.client, self.config, self.checkpoints, speed=0,
                        now=lambda: PEAK)

    def _emit(self, event: dict) -> int:
        contract_io.read("run-event", event)
        if self.dead:
            return 0          # the worker process is gone: nothing it emits reaches the API
        with self.cond:
            self.events.append(event)
            self.cond.notify_all()
            return len(self.events)

    def start(self, prompt: str = PROMPT) -> None:
        # The API writes run.started before it sends start_run.
        self._emit({"contractVersion": 1, "type": "run.started", "runId": self.run_id, "at": "2026-12-03T00:00:00.000Z",
                    "payload": {"chatId": "chat_1", "projectId": "prj_1", "prompt": prompt}})
        self.run.start({"contractVersion": 1, "type": "start_run", "runId": self.run_id, "prompt": prompt, "attachments": [],
                        "project": {"projectId": "prj_1"}, "settings": {"costCap": self.cap, **self.settings}})

    def types(self) -> list[str]:
        return [e["type"] for e in self.events]

    def wait(self, pred, timeout: float = 20) -> None:
        """Until pred(events) holds. Re-checked on every event and every 20 ms (some states, like a run
        reaching its interrupt, come without a new event)."""
        import time
        until = time.monotonic() + timeout
        with self.cond:
            while not pred(self.events):
                if time.monotonic() > until:
                    raise AssertionError(f"timed out; last events: {self.types()[-8:]}")
                self.cond.wait(0.02)

    def wait_type(self, type_: str, count: int = 1) -> dict:
        self.wait(lambda ev: sum(e["type"] == type_ for e in ev) >= count)
        return [e for e in self.events if e["type"] == type_][count - 1]

    def idle(self) -> None:
        t = self.run.thread
        if t is not None:
            t.join(20)
            assert not t.is_alive(), "the run's thread did not finish"

    def gate(self, n: int = 1) -> dict:
        g = self.wait_type("gate.opened", n)
        self.wait(lambda ev: self.run.waiting())
        return g["payload"]

    def answer(self, decision: str, comment: str | None = None, edited_plan: dict | None = None, n: int = 1,
               approved_paths: list[str] | None = None, acknowledged: list[str] | list[dict] | None = None, commit: str | None = None) -> bool:
        gate = self.gate(n)
        if gate["kind"] == "review" and decision == "approve":
            self.tools.review_approved = True      # what the API records when the person answers
        cmd: dict[str, Any] = {"contractVersion": 1, "type": "resume_run", "runId": self.run_id, "gateId": gate["gateId"], "decision": decision}
        if comment is not None:
            cmd["comment"] = comment
        if edited_plan is not None:
            cmd["editedPlan"] = edited_plan
        if approved_paths is not None:
            cmd["approvedPaths"] = approved_paths
        if acknowledged is not None:
            cmd["acknowledged"] = [{"id": a, "reason": "Accepted in a test."} if isinstance(a, str) else a for a in acknowledged]
        if commit is not None:
            cmd["commit"] = commit
        return self.run.resume(cmd)

    def model_calls(self, agent: str) -> list[dict]:
        return [c for c in self.scripted.calls if c["agent"] == agent]


def golden(name: str) -> list[dict]:
    return json.loads((GOLDEN / f"{name}.json").read_text(encoding="utf-8"))
