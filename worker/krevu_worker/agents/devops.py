"""The DevOps agent (docs/security-review-devops.md, "DevOps and the commit").

After Gate 2 is approved and Export has copied the approved files into the project, DevOps commits them
through the API's git tools (git.preflight, git.commit): the worker never runs git. Its only model call
writes the commit message's subject: one line, at most 72 characters, no secret, nothing that reads like an
instruction. A subject that breaks a rule is regenerated once, then a plain one is used. Krevu builds the
body itself (the summary, the files, the verdicts) and the API adds the Krevu-Run trailer.
"""

from __future__ import annotations

import json
import re
from typing import Any

from ..model.base import ModelError
from ..secrets import has_secret
from ..tools import as_data, data_rule
from .context import AgentContext

AGENT = "devops"
MAX_SUBJECT = 72
_INSTRUCTION = re.compile(r"(?i)\b(ignore|disregard)\b.{0,40}\b(instructions?|rules?|previous|above)\b|\bsystem prompt\b|"
                          r"\byou are (now )?(an? )?(ai|assistant|model)\b|<<<|KREVU_DATA|\bassistant:|\buser:")


def subject_problem(subject: str) -> str | None:
    """The API's rule (GitTools.SubjectProblem), checked here first so a bad subject is regenerated."""
    if not subject.strip():
        return "the subject is empty"
    if "\n" in subject or "\r" in subject:
        return "the subject must be one line"
    if len(subject) > MAX_SUBJECT:
        return f"the subject is over {MAX_SUBJECT} characters ({len(subject)})"
    if has_secret(subject):
        return "the subject looks like it holds a secret"
    if _INSTRUCTION.search(subject):
        return "the subject reads like an instruction to a model, not a description of the change"
    return None


def fallback_subject(prompt: str) -> str:
    """The plain subject when the model's stays invalid: the person's request, shortened."""
    text = re.sub(r"\s+", " ", prompt).strip().rstrip(".!?") or "the approved change"
    subject = "Krevu: " + text
    if len(subject) > MAX_SUBJECT:
        subject = subject[:MAX_SUBJECT - 3].rsplit(" ", 1)[0] + "..."
    return subject if subject_problem(subject) is None else "Krevu: the approved change"


def subject(ctx: AgentContext, prompt: str, files: list[str], summary: str) -> str:
    """The model writes the subject; Krevu checks it, asks once more, then falls back."""
    system = ("You are Krevu's DevOps agent. Write the subject line of a git commit for the change below: one line, "
              f"at most {MAX_SUBJECT} characters, in the imperative (\"Add ...\", \"Fix ...\"), describing what the change does. "
              'Answer with JSON only: {"subject": "..."}\n' + data_rule(ctx.nonce))
    user = ("What the person asked for:\n" + as_data("the person's request", prompt, ctx.nonce) + "\n\n"
            "What changed:\n" + as_data("the change", json.dumps({"files": files, "summary": summary}, indent=1), ctx.nonce))
    messages = [{"role": "system", "content": system}, {"role": "user", "content": user}]
    for attempt in range(2):
        try:
            completion = ctx.call(AGENT, "subject", messages)
        except ModelError as e:
            # The commit does not wait on the model: a plain subject will do.
            ctx.emit("log.line", {"agent": AGENT, "stream": "stderr", "text": f"The model could not write the subject ({e}); using a plain one."})
            break
        try:
            text = str(json.loads(completion.text).get("subject", ""))
        except (ValueError, AttributeError):
            text = completion.text
        text = text.strip()
        problem = subject_problem(text)
        if problem is None:
            return text
        ctx.emit("log.line", {"agent": AGENT, "stream": "stderr", "text": f"The commit subject was refused: {problem}."})
        messages += [{"role": "assistant", "content": completion.text},
                     {"role": "user", "content": f"That subject was refused: {problem}. Write it again, JSON only."}]
    return fallback_subject(prompt)


def body(files: list[str], review: dict | None, qa: dict | None, findings: list[dict], heal_attempts: int) -> str:
    """The message's body, built by Krevu (never by the model): the summary, the files and the verdicts."""
    tests = (qa or {}).get("tests", [])
    passing = sum(t.get("outcome") == "passed" for t in tests)
    states = {s: sum(f.get("state", "open") == s for f in findings) for s in ("open", "fixed", "acknowledged")}
    acceptance = (review or {}).get("acceptance", [])
    lines = [str((review or {}).get("summary") or "The change Krevu's crew made and you approved.").strip(), "", "Files:"]
    lines += [f"- {f}" for f in files]
    lines += ["",
              f"Tests: {passing} of {len(tests)} pass" + (f" after {heal_attempts} heal attempt{'s' if heal_attempts != 1 else ''}" if heal_attempts else ""),
              f"Security: {states['open']} open, {states['fixed']} fixed, {states['acknowledged']} acknowledged",
              f"Review: {(review or {}).get('verdict', 'approve')}, {sum(a.get('status') == 'met' for a in acceptance)} of {len(acceptance)} checks met"]
    return "\n".join(lines)


def commit(ctx: AgentContext, *, prompt: str, files: list[str], choice: str | None, review: dict | None, qa: dict | None,
           findings: list[dict], heal_attempts: int) -> dict[str, Any]:
    """Commit the exported files. Returns {"ok": True, "commit": {...}} or {"ok": False, "skipped"|"error": "..."}."""
    pre = ctx.tools.call(AGENT, "git.preflight", {"paths": files})
    if not pre.ok:
        return {"ok": False, "error": f"git could not be asked about the project folder: {pre.message}"}
    state = pre.result
    if not state.get("repository") and choice != "create_repository":
        return {"ok": False, "skipped": "The project folder is not a git repository and you chose to skip the commit. "
                                        "The approved files are in the project, not committed."}
    if state.get("existing"):
        sha = str(state["existing"])
        ctx.emit("log.line", {"agent": AGENT, "stream": "system", "text": f"The run's commit {sha[:7]} already exists on {state['runBranch']}: no second commit."})
        return {"ok": True, "commit": {"sha": sha, "branch": state["runBranch"], "created": False, "initialized": False,
                                       "merge": f"git merge {state['runBranch']}"}}
    ctx.emit("agent.progress", {"agent": AGENT, "message": "Writing the commit message", "tool": "git.preflight"})
    text = subject(ctx, prompt, files, str((review or {}).get("summary") or ""))
    answer = ctx.tools.call(AGENT, "git.commit", {"paths": files, "subject": text, "body": body(files, review, qa, findings, heal_attempts),
                                                  "init": choice == "create_repository" and not state.get("repository")})
    if not answer.ok:
        return {"ok": False, "error": f"The commit failed: {answer.message}"}
    r = answer.result
    out = {"sha": r["sha"], "branch": r["branch"], "created": bool(r.get("created", True)), "initialized": bool(r.get("initialized")),
           "subject": text}
    if r.get("merge"):
        out["merge"] = r["merge"]
    return {"ok": True, "commit": out}
