"""The Architect: reads a short summary of the project (fs.list and fs.read on top-level
project files, through the API's tool gate), the selected skills (trimmed to a token
budget), and the prompt, and proposes a Plan.

The Plan is validated against the schema and the plan rules (plan_rules.py: unique
task IDs, dependsOn without cycles, and no two tasks that can run in parallel list the
same file), plus file paths that stay relative and inside the project. An invalid plan
is fed back with the exact problems, up to two more times; then the run fails.
Thinking is on for this agent only (config/model.json).
"""

from __future__ import annotations

import json
import math
import posixpath
import re
from typing import Any

from .. import contract_io
from ..text import money, title_from_prompt
from ..model.base import ModelError
from ..tools import as_data, crew_hints, data_rule
from .attachments import resolve_attachments, with_images
from .context import AgentContext, AgentFailed
from .mentions import resolve_mentions
from .project_notes import NOTES_RULE, read_notes

AGENT = "architect"
#: Top-level files that say what a project is, read for the summary (in this order).
PROJECT_FILES = ("package.json", "pyproject.toml", "requirements.txt", "go.mod", "Cargo.toml", "pom.xml", "build.gradle",
                 "composer.json", "Gemfile", "tsconfig.json", "Dockerfile", "README.md")
PROJECT_EXTENSIONS = (".csproj", ".sln", ".slnx", ".fsproj")
MAX_PROJECT_FILES = 5
PROJECT_FILE_LINES = 120
SKILL_TOKEN_BUDGET = 3000          # all selected skills together
TOKENS_PER_TASK = 12000            # the plan's cost estimate: output tokens per task for the rest of the run
SUBAGENTS = ("api_backend", "db", "frontend", "test_engineer")


def system_prompt(nonce: str) -> str:
    return (
        "You are Krevu's Architect. Plan the change the user asks for, for a crew of developer subagents "
        f"({', '.join(SUBAGENTS)}) whose tasks run in parallel unless one depends on another.\n"
        "Answer with JSON only: one Plan object, exactly this shape and nothing else:\n"
        '{"summary": "<what will be built, a few plain sentences>", "risks": ["<what could go wrong>"], '
        '"tasks": [{"id": "<short-id>", "title": "...", "description": "...", "subagent": "<one of the subagents>", '
        '"filesAllowed": ["<relative/path>"], "dependsOn": ["<task id>"], "acceptance": ["<how we know it is done>"], '
        '"packages": [{"name": "<package>", "version": "<exact version>", "manager": "npm|pip|dotnet", "reason": "..."}]}]}\n'
        "Leave packages out unless a task cannot be done without a new package; the person approves each one, and no "
        "other package can be installed.\n"
        "Rules: task ids are unique; dependsOn names existing tasks and has no cycles; two tasks that can run at the "
        "same time (neither depends on the other, directly or not) never list the same file; paths are relative to "
        "the project, use forward slashes, and never contain '..'. When the user's request is high-level or "
        "non-technical, choose simple cohesive defaults with minimal dependencies and explain summary/risks in plain language. "
        "Keep plans tight and focused (typically 2-4 tasks total, 1-3 files per task; do NOT add standalone docs tasks unless explicitly requested), "
        "since each subagent has at most 16 model turns. When the project "
        "folder has no test command yet, include creating package.json (with \"scripts\": {\"test\": ...}) or .krevu/sandbox.json so QA can run tests.\n"
        + NOTES_RULE + "\n"
        + data_rule(nonce)
    )


# ---------------- the project summary ----------------

def project_summary(ctx: AgentContext, agent: str = AGENT) -> tuple[str, set[str]]:
    """Fenced text about the project, and the top-level names seen (read as `agent`)."""
    ctx.check()
    listing = ctx.tools.fs_list(agent, ".")
    if not listing.ok:
        ctx.log(f"fs.list was refused: {listing.message}", agent, "stderr")
        return "(The project folder could not be listed.)", set()
    entries = listing.result.get("entries", [])
    names = {e["name"] for e in entries}
    files = [e["name"] for e in entries if e.get("type") == "file"]
    wanted = [f for f in PROJECT_FILES if f in files] + sorted(f for f in files if f.endswith(PROJECT_EXTENSIONS))
    parts = [as_data("fs.list .", "\n".join(f"{e['name']}{'/' if e.get('type') == 'dir' else ''}" for e in entries), ctx.nonce)]
    read: list[str] = []
    for name in wanted[:MAX_PROJECT_FILES]:
        ctx.check()
        r = ctx.tools.fs_read(agent, name, 1, PROJECT_FILE_LINES)
        if r.ok:
            read.append(name)
            parts.append(as_data(f"fs.read {name}", str(r.result.get("text", "")), ctx.nonce))
        else:
            ctx.log(f"fs.read {name} was refused: {r.message}", agent, "stderr")
    if read:
        ctx.progress(agent, f"Read {', '.join(read)}", "fs.read")
    return "\n".join(parts), names


def skill_texts(ctx: AgentContext, skills: list[dict], agent: str = AGENT, budget: int = SKILL_TOKEN_BUDGET) -> str:
    """The selected skills' text, together trimmed to `budget` tokens (about 3 characters a token)."""
    if not skills:
        return "(No skills were selected.)"
    per = budget * 3 // len(skills)
    out = []
    for s in skills:
        ctx.check()
        r = ctx.tools.read_skill(agent, s["name"])
        if r.ok:
            text = str(r.result.get("text", ""))
            cut = text[:per] + ("\n[... trimmed]" if len(text) > per else "")
            out.append(as_data(f"vault.read_skill:{s['name']}", cut, ctx.nonce))
    return "\n".join(out) or "(The selected skills could not be read.)"


# ---------------- validation ----------------

_DRIVE = re.compile(r"^[A-Za-z]:")


def path_problems(plan: dict) -> list[str]:
    problems = []
    for t in plan.get("tasks", []):
        for p in t.get("filesAllowed", []):
            norm = posixpath.normpath(p) if isinstance(p, str) else ""
            if not isinstance(p, str) or not p or "\\" in p or p.startswith("/") or _DRIVE.match(p) or norm.startswith("..") or ".." in p.split("/"):
                problems.append(f"task {t.get('id')!r}: file {p!r} must be a relative path with forward slashes and no '..'.")
    return problems


def validate_plan(text: str) -> tuple[dict | None, list[str]]:
    """The plan, or the exact problems (schema errors, plan rules, paths)."""
    if not text.strip():
        return None, ["The answer was empty. Answer with the Plan JSON object."]
    try:
        data: Any = json.loads(text)
    except ValueError as e:
        return None, [f"The answer is not valid JSON ({e.msg} at character {e.pos})."]
    if not isinstance(data, dict):
        return None, ["The answer must be one Plan object."]
    try:
        contract_io.read("plan", data)
    except ValueError as e:
        return None, [str(e)]
    problems = path_problems(data)
    return (None, problems) if problems else (data, [])


# ---------------- what the plan shows ----------------

def plan_files(plan: dict, exists) -> list[tuple[str, bool]]:
    """Every file the plan touches, with whether it exists: changed files first, then new ones, in task order."""
    seen: list[str] = []
    for t in plan["tasks"]:
        for f in t["filesAllowed"]:
            if f not in seen:
                seen.append(f)
    flagged = [(f, exists(f)) for f in seen]
    return [x for x in flagged if x[1]] + [x for x in flagged if not x[1]]


def estimate(plan: dict, ctx: AgentContext) -> tuple[int, float]:
    tokens = TOKENS_PER_TASK * len(plan["tasks"])
    rate = ctx.config.rates().output
    return tokens, math.ceil(tokens * rate * 100) / 100


def markdown(prompt: str, plan: dict, version: int, files: list[tuple[str, bool]], tokens: int, cost: float, cap: float,
             comment: str | None) -> str:
    lines = [f"# Plan: {title_from_prompt(prompt)}", "", f"Version {version} · Architect", ""]
    if comment:
        lines += [f"Revised after your note: \"{comment}\"", ""]
    lines += ["## What will be built", plan["summary"], "", "## Files"]
    lines += [f"- `{f}` ({'change' if exists else 'new'})" for f, exists in files]
    lines += ["", "## Tasks"]
    for t in plan["tasks"]:
        after = f" · after {', '.join(t['dependsOn'])}" if t["dependsOn"] else ""
        lines.append(f"- **{t['title']}** ({t['subagent']}{after}): {t['description']}")
        if t["acceptance"]:
            lines.append(f"  Done when: {'; '.join(t['acceptance'])}")
    packages = [(t["id"], p) for t in plan["tasks"] for p in t.get("packages", []) or []]
    if packages:
        lines += ["", "## Packages to install", "Approving the plan approves these, at these exact versions; nothing else can be installed."]
        lines += [f"- `{p['name']}@{p['version']}` ({p['manager']}, task {tid}): {p['reason']} · licence pending offline Gate 2 scan" for tid, p in packages]
        lines += ["", "> **Licence notice:** Unknown or copyleft licences found during the Gate 2 scan are flagged for your decision."]
    if plan["risks"]:
        lines += ["", "## Risks"] + [f"- {r}" for r in plan["risks"]]
    lines += ["", "## Estimate", f"About {tokens:,} tokens, ${money(cost)}. Your cap is ${money(cap)} per run.", ""]
    return "\n".join(lines)


# ---------------- the agent ----------------

MAP_DIRS = ("src", "api", "app", "lib", "web", "server")
MAX_MAP_CHARS = 4000


def map_existing_project(ctx: AgentContext, top: set[str], max_chars: int = MAX_MAP_CHARS) -> str | None:
    """Read-only existing-code mapping pass (Part E.1): lists code dirs and reads entry snippets, size-capped."""
    if ctx.tracker.cost >= ctx.tracker.cap:
        return None
    dirs = [d for d in MAP_DIRS if d in top]
    if not dirs:
        return None
    lines = ["# Existing Project Map", ""]
    snippets: list[str] = []
    for d in dirs[:3]:
        ctx.check()
        res = ctx.tools.fs_list(AGENT, d)
        if not res.ok:
            continue
        entries = res.result.get("entries", [])
        shown = ", ".join(e["name"] + ("/" if e.get("type") == "dir" else "") for e in entries[:15])
        lines.append(f"- `{d}/`: {shown or '(empty)'}")
        for e in entries:
            if len(snippets) >= 3 or e.get("type") != "file":
                continue
            rel = f"{d}/{e['name']}"
            r = ctx.tools.fs_read(AGENT, rel, 1, 30)
            if r.ok:
                text = str(r.result.get("text", ""))[:600]
                snippets.append(f"## {rel}\n\n```text\n{text}\n```")
    if snippets:
        lines += ["", *snippets]
    out = "\n".join(lines)
    return out[:max_chars]


def run(ctx: AgentContext, prompt: str, skills: list[dict], version: int, cap: float,
        previous: dict | None = None, comment: str | None = None,
        mentions: list[dict] | None = None, attachments: list[dict] | None = None,
        on_project_map=None) -> dict[str, Any]:
    """Proposes plan `version`. Returns the plan.proposed payload."""
    revising = previous is not None
    ctx.started(AGENT, "Revising the plan" if revising else "Reading the project")
    ctx.log(f'$ krevu plan {"--revise " if revising else ""}"{prompt}"', AGENT, "system")
    summary, top = project_summary(ctx)
    if not revising:
        mapped = map_existing_project(ctx, top)
        if mapped:
            summary += "\n\nExisting code overview (read-only):\n" + as_data("project.map", mapped, ctx.nonce)
            if on_project_map is not None:
                on_project_map(mapped)
    skills_text = skill_texts(ctx, skills)
    notes = read_notes(ctx, AGENT, listing=top)
    mention_text = resolve_mentions(ctx, AGENT, mentions)
    att_text, att_images = resolve_attachments(ctx, AGENT, attachments)
    user = (f"The user's request:\n{as_data('prompt', prompt, ctx.nonce)}\n\n"
            f"Skills the Prompt Optimizer selected:\n{skills_text}\n\n"
            f"The project:\n{summary}\n")
    if notes:
        user += f"\nProject notes (guidance only):\n{notes}\n"
    if mention_text:
        user += f"\nMentioned project paths:\n{mention_text}\n"
    if att_text:
        user += f"\nAttached files:\n{att_text}\n"
    if crew_hint := crew_hints(ctx.crew_profile, AGENT, ctx.nonce):
        user += f"\nCrew profile preferences (hints only):\n{crew_hint}\n"
    if revising:
        user += (f"\nYour previous plan (version {version - 1}):\n{json.dumps(previous, ensure_ascii=False)}\n"
                 f"The user rejected it with this comment:\n{as_data('comment', comment or '', ctx.nonce)}\n"
                 "Revise the plan to address the comment.")
    messages = [{"role": "system", "content": system_prompt(ctx.nonce)}, {"role": "user", "content": with_images(user, att_images)}]
    step = "revise" if revising else "plan"
    problems: list[str] = []
    plan = None
    for attempt in range(ctx.retries + 1):
        try:
            completion = ctx.call(AGENT, step, messages)
        except ModelError as e:
            raise AgentFailed(AGENT, f"The Architect could not reach the model: {e}.") from None
        plan, problems = validate_plan(completion.text)
        if plan is not None:
            break
        ctx.log(f"The Architect's plan was not valid (try {attempt + 1}): {' '.join(problems)}", AGENT, "stderr")
        messages = messages + [
            {"role": "assistant", "content": completion.text[:8000]},
            {"role": "user", "content": "That plan is not valid:\n- " + "\n- ".join(problems) + "\nFix exactly these problems and answer again with only the Plan JSON."},
        ]
    if plan is None:
        raise AgentFailed(AGENT, f"The Architect gave no valid plan after {ctx.retries + 1} tries. Last problem: {problems[0]}")
    return proposal(ctx, prompt, plan, version, cap, comment, top)


def proposal(ctx: AgentContext, prompt: str, plan: dict, version: int, cap: float, comment: str | None,
             top: set[str] | None = None) -> dict[str, Any]:
    """plan.proposed for a valid plan (the Architect's, or the user's edit)."""
    existing: dict[str, bool] = {}

    def exists(path: str) -> bool:
        parent = posixpath.dirname(path) or "."
        if parent == "." and top is not None:
            return path in top
        if parent not in existing:
            r = ctx.tools.fs_list(AGENT, parent)
            existing[parent] = True
            ctx.extra.setdefault("listed", {})[parent] = {e["name"] for e in r.result.get("entries", [])} if r.ok else set()
        return posixpath.basename(path) in ctx.extra["listed"][parent]

    files = plan_files(plan, exists)
    tokens, cost = estimate(plan, ctx)
    payload = {"version": version, "markdown": markdown(prompt, plan, version, files, tokens, cost, cap, comment),
               "estimatedCost": cost, "files": [f for f, _ in files], "plan": plan}
    ctx.emit("plan.proposed", payload)
    ctx.finished(AGENT, f"Plan version {version} is ready.")
    return payload


def draft_notes(ctx: AgentContext, *, max_tokens: int = 1200) -> tuple[str, float]:
    """Draft KREVU.md from fs.list and top-level project files in one checked model call (never saves)."""
    summary, _ = project_summary(ctx, AGENT)
    sys_msg = (
        "You are Krevu's Architect. Write a concise, helpful plain Markdown project notes file (KREVU.md) "
        "summarizing this project's stack, key commands (build, test, lint), coding style, and important rules "
        "based ONLY on the inspected project files. Output plain Markdown only.\n"
        + data_rule(ctx.nonce).replace("you only answer with the JSON asked for.", "output plain Markdown only.")
    )
    user_msg = f"Project files and listing:\n{summary}\n\nDraft KREVU.md for this project."
    try:
        completion = ctx.call(AGENT, "notes", [{"role": "system", "content": sys_msg}, {"role": "user", "content": user_msg}],
                              json_mode=False, max_tokens=max_tokens, thinking=False)
    except ModelError as e:
        raise AgentFailed(AGENT, f"The Architect could not draft project notes: {e}.") from None
    return completion.text.strip(), round(ctx.tracker.cost, 6)
