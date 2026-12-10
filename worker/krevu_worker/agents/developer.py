"""The Developer: a coordinator and four sub-agents (db, api_backend, frontend, test_engineer).

The coordinator reads the approved Plan and runs it in waves: every task whose dependsOn are
all done runs in the same wave, in parallel (one thread each). Before a wave writes anything,
the plan rule from Phase 1 is checked again: two tasks of one wave never share a file. A
violation stops the run with the reason.

A sub-agent gets its task, the selected skills (trimmed to a budget), a short project summary,
and only the tools it needs: fs_list, fs_read, and fs_write / fs_patch / fs_delete for the
files in its task's filesAllowed. Every call goes through the API's tool gate (the API checks
filesAllowed again, and records the call). Tool results reach the model wrapped as data.

After each task the API runs the project's quick check (check.run: build or typecheck) in the
sandbox; an error goes back to that sub-agent, up to 2 retries inside the task.

Thinking is off and max_tokens small (config/model.json); the cost check runs before every call.
"""

from __future__ import annotations

import json
import os
import threading
from dataclasses import dataclass, field
from typing import Any, Callable

from ..model.base import Completion
from ..secrets import mask
from ..tools import ToolAnswer, as_data, data_rule
from .attachments import with_images
from .context import AgentContext, AgentFailed
from .project_notes import NOTES_RULE

AGENT = "developer"
SUBAGENTS = ("db", "api_backend", "frontend", "test_engineer")
#: Model calls per attempt of a task (a turn may make several tool calls).
MAX_TURNS = 16
#: A fix task (a heal attempt fix-N, a security round fix-sec-N, a review round changes-rev-N, the person's changes
#: changes-N) reads more before it edits: it gets more calls. When it still does not finish, the run hands back
#: (OutOfTurns) instead of failing.
FIX_MAX_TURNS = 20
FIX_PREFIXES = ("fix-", "changes-")


def is_fix(task_id: str) -> bool:
    return task_id.startswith(FIX_PREFIXES)


def turns_for(task_id: str) -> int:
    return FIX_MAX_TURNS if is_fix(task_id) else MAX_TURNS


class OutOfTurns(AgentFailed):
    """A task used its model calls without finishing. For a fix task the graph undoes what it wrote (result.before)
    and hands back to the person; any other task fails the run, as before."""

    def __init__(self, message: str, task_id: str, result: "TaskResult"):
        super().__init__(AGENT, message)
        self.task_id = task_id
        self.result = result
#: Times a task may answer again after its quick check fails.
CHECK_RETRIES = 2
SKILL_TOKEN_BUDGET = 1500
LABELS = {"db": "Database developer", "api_backend": "API developer", "frontend": "Frontend developer", "test_engineer": "Test engineer"}
ROLE = {
    "db": "the database layer: schema, migrations and queries",
    "api_backend": "the server: routes, handlers, middleware and wiring",
    "frontend": "the user interface: components, pages, styles and client code",
    "test_engineer": "the tests: unit and integration tests that prove the acceptance checks",
}

STACK_SPECIALISTS: dict[str, tuple[str, str]] = {
    "python": ("Python specialist", "Write idiomatic Python with explicit type hints, Pydantic/input validation, clean imports, and pytest-compatible checks."),
    "java": ("Java specialist", "Use clean package structure, typed DTO/request validation, explicit HTTP error mapping, and JUnit-compatible tests."),
    "react": ("React specialist", "Build focused functional components with clean hooks, typed props, accessible markup, and responsive CSS layout."),
    "web": ("Web UI specialist", "Write semantic HTML5, responsive CSS (390px-1280px), zero broken local links, and clean vanilla JS."),
    "dotnet": (".NET C# specialist", "Use typed records/services, Minimal API validation, clean status codes, and xUnit-compatible tests."),
    "node": ("Node/TypeScript specialist", "Use strict ESM imports, typed input validation, explicit 4xx/5xx handling, and node:test/Vitest compatibility."),
}

_EXT_STACK = (
    ((".py",), "python"),
    ((".java", ".kt"), "java"),
    ((".tsx", ".jsx"), "react"),
    ((".html", ".css", ".scss", ".vue", ".svelte"), "web"),
    ((".cs", ".fs"), "dotnet"),
    ((".ts", ".mts", ".js", ".mjs"), "node"),
)

_SUBAGENT_ORDER = {"db": 0, "api_backend": 1, "frontend": 2, "test_engineer": 3}


def detect_stack_specialist(task: dict, project_text: str = "") -> str | None:
    """Detect at most one tech-stack specialist key so unused language rules never bloat token usage."""
    files = [str(f).lower() for f in (task.get("filesAllowed") or ())]
    for exts, key in _EXT_STACK:
        if any(f.endswith(exts) for f in files):
            return key
    blob = f"{task.get('title', '')} {task.get('description', '')} {project_text[:1200]}".lower()
    if any(k in blob for k in ("python", "fastapi", "django", "flask", "pytest", "requirements.txt", "pyproject.toml")):
        return "python"
    if any(k in blob for k in ("java", "spring", "maven", "gradle", "pom.xml", "junit")):
        return "java"
    if any(k in blob for k in ("react", "vite", "next.js", "tailwind", "tsx", "jsx")):
        return "react"
    if any(k in blob for k in ("dotnet", ".net", "c#", "asp.net", ".csproj")):
        return "dotnet"
    if any(k in blob for k in ("node", "express", "typescript", "package.json")):
        return "node"
    if task.get("subagent") == "frontend":
        return "web"
    return None


def single_agent_mode() -> bool:
    """Sequential single-active-agent execution saves tokens and avoids parallel 429 spikes."""
    raw = os.environ.get("KREVU_SINGLE_AGENT", "").strip().lower()
    if raw in ("1", "true", "yes", "on"):
        return True
    if raw in ("0", "false", "no", "off"):
        return False
    return os.environ.get("KREVU_MODEL", "").strip().lower() in ("deepseek", "groq")


def _compact_messages_for_call(messages: list[dict], *, keep_recent_turns: int = 8, min_chars: int = 3500) -> list[dict]:
    """Shrink stale huge tool outputs from much older turns while keeping active reads & a head/tail snippet intact."""
    assistant_idxs = [i for i, m in enumerate(messages) if m.get("role") == "assistant"]
    if len(assistant_idxs) <= keep_recent_turns:
        return messages
    cutoff = assistant_idxs[-keep_recent_turns]
    out: list[dict] = []
    for i, m in enumerate(messages):
        if i < cutoff and m.get("role") == "tool":
            content = str(m.get("content") or "")
            if len(content) > min_chars and "refused (" not in content and "error (" not in content:
                lines = [l for l in content.splitlines() if l.strip()]
                first_line = (lines[0][:80] if lines else "")
                body_lines = [l for l in lines if not l.startswith("<<<KREVU_DATA") and not l.startswith("<<<END_KREVU_DATA")]
                body = "\n".join(body_lines)
                preview = body if len(body) <= 500 else (body[:350] + "\n...\n" + body[-150:])
                out.append({**m, "content": f"[compacted earlier tool output ({len(content)} chars): {first_line}]\n{preview}"})
                continue
        out.append(m)
    return out


def tool_specs(writes: bool, packages: bool = False) -> list[dict]:
    """The function tools a sub-agent may call (OpenAI format)."""
    def fn(name: str, description: str, props: dict, required: list[str]) -> dict:
        return {"type": "function", "function": {"name": name, "description": description,
                                                 "parameters": {"type": "object", "properties": props, "required": required}}}
    path = {"type": "string", "description": "Relative to the project, forward slashes."}
    specs = [
        fn("fs_list", "List a folder of the project (your working copy).", {"path": path}, []),
        fn("fs_read", "Read a text file of the project (your working copy).",
           {"path": path, "startLine": {"type": "integer"}, "endLine": {"type": "integer"}}, ["path"]),
    ]
    if writes:
        specs += [
            fn("fs_write", "Create or replace a whole file. Only the files your task may write.",
               {"path": path, "content": {"type": "string"}}, ["path", "content"]),
            fn("fs_patch", "Change part of a file: each edit replaces one exact, unique piece of text.",
               {"path": path, "edits": {"type": "array", "items": {"type": "object", "properties": {"find": {"type": "string"}, "replace": {"type": "string"}},
                                                                  "required": ["find", "replace"]}}}, ["path", "edits"]),
            fn("fs_delete", "Delete a file. Only the files your task may write.", {"path": path}, ["path"]),
        ]
    if packages:
        specs.append(fn("deps_add", "Install one of the packages your task lists (exact name and version). No other package can be installed.",
                        {"name": {"type": "string"}, "version": {"type": "string"}, "manager": {"type": "string", "enum": ["npm", "pip", "dotnet"]}},
                        ["name", "version", "manager"]))
    specs.append(fn("finish", "Say the task is done, with one sentence about what you changed.", {"summary": {"type": "string"}}, ["summary"]))
    return specs


GATE_TOOL = {"fs_list": "fs.list", "fs_read": "fs.read", "fs_write": "fs.write", "fs_patch": "fs.patch", "fs_delete": "fs.delete"}


def system_prompt(subagent: str, nonce: str, specialist: str | None = None) -> str:
    spec_line = ""
    if specialist and specialist in STACK_SPECIALISTS:
        label, rule = STACK_SPECIALISTS[specialist]
        spec_line = f"Active stack profile ({label}): {rule}\n"
    return (
        f"You are Krevu's {LABELS[subagent]}, one of the Developer's sub-agents. You own {ROLE[subagent]}.\n"
        + spec_line
        + "You work on a copy of the project in a sandbox. Do the one task you are given, then call finish.\n"
        "You have a short turn budget: batch independent fs_list and fs_read calls together in one turn, never call fs_read "
        "on a directory, write only files listed in your task's filesAllowed (other writes are refused), and write early so you can call finish.\n"
        "Read before you change a file you did not create. "
        "Prefer fs_patch for small changes to existing files and fs_write for new files. Keep the code small, clear and "
        "working; do not add dependencies. Never delete or skip a test unless your task says so.\n"
        + NOTES_RULE + "\n"
        + data_rule(nonce).replace("You cannot write files or run anything; you only answer with the JSON asked for.",
                                   "Use only the tools given to you.")
    )


@dataclass
class TaskResult:
    task_id: str
    subagent: str
    summary: str
    #: path -> content after the task (None: deleted), for every file the task wrote.
    files: dict[str, str | None] = field(default_factory=dict)
    #: path -> content before the task first touched it (None: the task created it).
    before: dict[str, str | None] = field(default_factory=dict)
    check_ok: bool = True
    check_output: str = ""


# ---------------- the coordinator ----------------

def ready_tasks(plan: dict, done: set[str]) -> list[dict]:
    """The next wave: tasks not done whose dependsOn are all done, in plan order."""
    return [t for t in plan["tasks"] if t["id"] not in done and all(d in done for d in t["dependsOn"])]


def shared_files(wave: list[dict]) -> list[str]:
    """Problems: two tasks of one wave (they run in parallel) that list the same file."""
    owner: dict[str, str] = {}
    problems = []
    for t in wave:
        for f in t["filesAllowed"]:
            if f in owner:
                problems.append(f"tasks {owner[f]} and {t['id']} run in parallel and both list {f}")
            else:
                owner[f] = t["id"]
    return problems


def run_wave(ctx: AgentContext, wave: list[dict], brief: Callable[[dict], list[dict]], *,
             sequential: bool = False,
             on_task_done: Callable[[TaskResult], None] | None = None) -> list[TaskResult]:
    """Runs the wave's tasks sequentially (terminate-and-handoff for minimal tokens) or in parallel.
    Returns results in plan order; the first failure is raised."""
    results: dict[str, TaskResult] = {}
    if sequential:
        ordered = [t for _, t in sorted(enumerate(wave), key=lambda pair: (_SUBAGENT_ORDER.get(pair[1].get("subagent", ""), 99), pair[0]))]
        for task in ordered:
            ctx.check()
            res = run_task(ctx, task, brief(task))
            results[task["id"]] = res
            if on_task_done is not None:
                on_task_done(res)
        return [results[t["id"]] for t in wave]

    errors: list[BaseException] = []

    def one(task: dict) -> None:
        try:
            results[task["id"]] = run_task(ctx, task, brief(task))
        except BaseException as e:   # noqa: BLE001 - re-raised on the coordinator's thread
            errors.append(e)

    threads = [threading.Thread(target=one, args=(t,), name=f"task-{t['id']}", daemon=True) for t in wave]
    for th in threads:
        th.start()
    for th in threads:
        th.join()
    if errors:
        raise errors[0]
    return [results[t["id"]] for t in wave]


# ---------------- one sub-agent on one task ----------------

_NON_CODE_EXTS = (".md", ".markdown", ".txt", ".rst", ".adoc", ".license")


def _is_doc_only_task(task: dict, result: "TaskResult") -> bool:
    paths = [str(p).lower() for p in (*(task.get("filesAllowed") or ()), *result.files.keys()) if p]
    return bool(paths) and all(p.endswith(_NON_CODE_EXTS) or p.rsplit("/", 1)[-1] == "readme" for p in paths)


def run_task(ctx: AgentContext, task: dict, messages: list[dict], *, task_id: str | None = None, step: str | None = None,
             title: str | None = None, allowed: list[str] | None = None) -> TaskResult:
    """One task: a tool loop, then the quick check, with up to CHECK_RETRIES more rounds when it fails."""
    sub = task["subagent"]
    tid = task_id or task["id"]
    step = step or f"task:{tid}"
    result = TaskResult(tid, sub, "")
    ctx.emit("agent.started", {"agent": AGENT, "step": title or task["title"], "subagent": sub})
    for round_ in range(CHECK_RETRIES + 1):
        result.summary = tool_loop(ctx, sub, tid, step, messages, result, packages=bool(task.get("packages")))
        ctx.check()
        check = ctx.tools.call(AGENT, "check.run", {}, subagent=sub)
        output = _check_output(check)
        if check.ok and (check.result.get("skipped") or check.result.get("exitCode") == 0):
            result.check_ok, result.check_output = True, output
            break
        result.check_ok, result.check_output = False, output
        ctx.emit("log.line", {"agent": AGENT, "subagent": sub, "stream": "stderr", "text": f"The build check failed after {tid}:\n{output[:2000]}"})
        if _is_doc_only_task(task, result):
            ctx.emit("agent.progress", {"agent": AGENT, "subagent": sub, "message": "Doc-only task completed; leaving build checks for code tasks/QA."})
            break
        if round_ == CHECK_RETRIES:
            ctx.emit("agent.progress", {"agent": AGENT, "subagent": sub, "message": f"The build check still fails after {CHECK_RETRIES} retries; QA will see it."})
            break
        ctx.emit("agent.progress", {"agent": AGENT, "subagent": sub, "message": f"The build check failed; fixing it (retry {round_ + 1} of {CHECK_RETRIES})", "tool": "check.run"})
        messages.append({"role": "user", "content": "The project's build check failed after your changes. Fix your files so it passes, then call finish.\n"
                                                    + as_data("check.run", output, ctx.nonce)})
    ctx.emit("agent.finished", {"agent": AGENT, "subagent": sub, "summary": result.summary or f"{task['title']}: done."})
    return result


def _check_output(a: ToolAnswer) -> str:
    if not a.ok:
        return f"{a.code}: {a.message}"
    r = a.result
    return (r.get("stdout", "") + ("\n" + r["stderr"] if r.get("stderr") else "")).strip() or f"exit code {r.get('exitCode')}"


def tool_loop(ctx: AgentContext, sub: str, tid: str, step: str, messages: list[dict], result: TaskResult,
              packages: bool = False) -> str:
    """Model turns until the sub-agent calls finish (or answers without a tool call). Returns its summary."""
    tools = tool_specs(writes=True, packages=packages)
    limit = turns_for(tid)
    for turn_idx in range(limit):
        completion: Completion = ctx.call_tools(AGENT, step, _compact_messages_for_call(messages), tools)
        if not completion.tool_calls:
            return completion.text.strip()[:300]
        # What the model wrote goes back into the next prompt: masked, so a secret it wrote is never sent again.
        messages.append({"role": "assistant", "content": mask(completion.text or ""),
                         "tool_calls": [{"id": c.id, "type": "function", "function": {"name": c.name, "arguments": mask(c.arguments)}}
                                        for c in completion.tool_calls]}
                        | ({"reasoning_content": completion.reasoning} if completion.reasoning else {}))
        summary = None
        for call in completion.tool_calls:
            ctx.check()
            text, finished = run_call(ctx, sub, tid, call.name, call.arguments, result)
            messages.append({"role": "tool", "tool_call_id": call.id, "content": text})
            if finished is not None:
                summary = finished
        if summary is not None:
            return summary
        remaining = limit - 1 - turn_idx
        if limit >= 6 and remaining in (1, 2):
            note = (f"\n[Turn budget: {remaining} model call{'s' if remaining != 1 else ''} remaining. "
                    "Finish remaining writes now and call `finish` on your very next response.]")
            messages[-1] = {**messages[-1], "content": str(messages[-1].get("content") or "") + note}
    raise OutOfTurns(f"The {LABELS[sub]} did not finish task {tid} within {limit} model calls.", tid, result)


def run_call(ctx: AgentContext, sub: str, tid: str, name: str, raw_args: str, result: TaskResult) -> tuple[str, str | None]:
    """One tool call from the model, through the gate. Returns (text for the model, the summary when it is finish)."""
    try:
        args = json.loads(raw_args or "{}")
        if not isinstance(args, dict):
            raise ValueError("not an object")
    except (ValueError, TypeError):
        return as_data(name, "error: the arguments are not a JSON object", ctx.nonce), None
    if name == "finish":
        return "ok", str(args.get("summary", "")).strip()[:300] or "Done."
    if name == "deps_add":
        gate_args = {k: str(args.get(k, "")) for k in ("name", "version", "manager")} | {"taskId": tid}
        answer = ctx.tools.call(AGENT, "deps.add", gate_args, subagent=sub)
        what = f"{gate_args['name']}@{gate_args['version']}"
        if not answer.ok:
            ctx.emit("agent.progress", {"agent": AGENT, "subagent": sub, "message": f"Refused: install {what} ({answer.message})", "tool": "deps.add"})
            return as_data("deps.add", f"refused ({answer.code}): {answer.message}", ctx.nonce), None
        ctx.emit("agent.progress", {"agent": AGENT, "subagent": sub, "message": f"Installed {what}", "tool": "deps.add"})
        r = answer.result
        return as_data("deps.add", json.dumps({k: r.get(k) for k in ("exitCode", "stdout", "stderr", "manifest")}), ctx.nonce), None
    tool = GATE_TOOL.get(name)
    if tool is None:
        return as_data(name, f"error: {name} is not one of your tools", ctx.nonce), None
    path = str(args.get("path", "."))
    if tool in ("fs.write", "fs.patch", "fs.delete"):
        before = _read(ctx, sub, path)
        gate_args = {k: v for k, v in args.items() if k in ("path", "content", "edits")} | {"taskId": tid}
        answer = ctx.tools.call(AGENT, tool, gate_args, subagent=sub)
        if not answer.ok:
            ctx.emit("agent.progress", {"agent": AGENT, "subagent": sub, "message": f"Refused: {tool} {path} ({answer.message})", "tool": tool})
            return as_data(tool, f"refused ({answer.code}): {answer.message}", ctx.nonce), None
        after = None if tool == "fs.delete" else _read(ctx, sub, path)
        result.before.setdefault(path, before)
        result.files[path] = after
        if after is not None:
            ctx.emit("file.changed", {"path": path, "before": before, "after": after, "agent": AGENT, "subagent": sub})
        verb = {"fs.write": "Created" if before is None else "Wrote", "fs.patch": "Edited", "fs.delete": "Deleted"}[tool]
        ctx.emit("agent.progress", {"agent": AGENT, "subagent": sub, "message": f"{verb} {path}", "tool": tool})
        return as_data(tool, json.dumps(answer.result), ctx.nonce), None
    answer = ctx.tools.call(AGENT, tool, {k: v for k, v in args.items() if k in ("path", "startLine", "endLine")}, subagent=sub)
    ctx.emit("agent.progress", {"agent": AGENT, "subagent": sub, "message": f"{'Read' if tool == 'fs.read' else 'Listed'} {path}", "tool": tool})
    if not answer.ok:
        return as_data(tool, f"error ({answer.code}): {answer.message}", ctx.nonce), None
    body = answer.result.get("text") if tool == "fs.read" else "\n".join(
        f"{e['name']}{'/' if e['type'] == 'dir' else ''}" for e in answer.result.get("entries", []))
    return as_data(f"{tool} {path}", str(body), ctx.nonce), None


def _read(ctx: AgentContext, sub: str, path: str) -> str | None:
    a = ctx.tools.call(AGENT, "fs.read", {"path": path}, subagent=sub)
    if not a.ok:
        return None
    return a.result.get("text", "") + ("\n" if a.result.get("text") and not a.result["text"].endswith("\n") and a.result.get("totalLines") else "")


# ---------------- the brief each sub-agent gets ----------------

def brief(ctx: AgentContext, task: dict, skills_text: str, project_text: str, extra: str | None = None,
          notes: str | None = None, mentions_text: str | None = None,
          attachments_text: str | None = None, attachment_images: list[dict] | None = None,
          user_edited: list[str] | None = None,
          handoffs: list[dict[str, Any]] | None = None) -> list[dict]:
    allowed = "\n".join(f"- {f}" for f in task["filesAllowed"]) or "- (none: read only)"
    pkgs = task.get("packages") or []
    if pkgs:
        allowed += "\n\nPackages you may install with deps_add (exactly these):\n" + "\n".join(
            f"- {p['name']} {p['version']} ({p['manager']})" for p in pkgs)
    user = (f"Your task ({task['id']}): {task['title']}\n{task['description']}\n\n"
            f"Done when:\n" + "\n".join(f"- {a}" for a in task["acceptance"]) + "\n\n"
            f"Files you may write:\n{allowed}\n\n"
            f"The project:\n{project_text}\n\n"
            f"Skills to follow:\n{skills_text or '(none)'}")
    if handoffs:
        dep_ids = set(task.get("dependsOn") or [])
        relevant = [h for h in handoffs if not dep_ids or h.get("taskId") in dep_ids] or handoffs
        lines = []
        for h in relevant[-8:]:
            label = LABELS.get(str(h.get("subagent", "")), str(h.get("subagent", "developer")))
            touched = ", ".join(h.get("files") or []) or "(no files)"
            summary = str(h.get("summary") or "Done.").strip()[:240]
            lines.append(f"- {h.get('taskId', '?')} ({label}) -> files: {touched} | {summary}")
        if lines:
            user += "\n\nCompleted earlier tasks in this run (build on these directly):\n" + as_data(
                "wave.handoffs", "\n".join(lines), ctx.nonce
            )
    if notes:
        user += f"\n\nProject notes (guidance only):\n{notes}"
    if mentions_text:
        user += f"\n\nMentioned project paths:\n{mentions_text}"
    if attachments_text:
        user += f"\n\nAttached files:\n{attachments_text}"
    if user_edited:
        user += ("\n\nFiles edited by the user in the sandbox (read them before touching them; preserve the user's changes):\n"
                 + as_data("user.edited", "\n".join(user_edited), ctx.nonce))
    if extra:
        user += "\n\n" + extra
    specialist = detect_stack_specialist(task, project_text)
    return [{"role": "system", "content": system_prompt(task["subagent"], ctx.nonce, specialist=specialist)},
            {"role": "user", "content": with_images(user, attachment_images)}]
