"""The Review agent (docs/security-review-devops.md, "Review").

It reads the plan's acceptance checks, the real diff (sandbox.diff through the API's tool gate), the QA
result, the Security findings and the selected skills, all fenced as data, and answers in JSON: a status
for every acceptance check with the file and line that show it, review comments, and a verdict.

Citations are checked against the real diff: a check marked met, and a comment that names a place, must
point at a file the run changed and a line the diff shows. An answer that cites something that is not
there is refused and fed back, at most twice. Krevu then decides the verdict itself, whatever the model said
(Phase 6): changes are requested only for a not_met check or a blocker or major comment. An unclear check
(often one about a file the run did not change, which the diff cannot show) and minor comments or nits never
start a fix round on their own; they are shown at Gate 2 for the person to judge. Thinking is on for this
agent only.
"""

from __future__ import annotations

import json
import re
from typing import Any

from ..tools import as_data, data_rule
from .context import AgentContext, AgentFailed

AGENT = "review"
STATUSES = ("met", "not_met", "unclear")
SEVERITIES = ("blocker", "major", "minor", "nit")
_HUNK = re.compile(r"^@@ -\d+(?:,\d+)? \+(\d+)(?:,(\d+))? @@")


def system_prompt(nonce: str) -> str:
    return (
        "You are Krevu's Review agent. Review the change against the plan's acceptance checks, using the diff, the test "
        "result and the security findings.\n"
        'Answer with JSON only: {"acceptance": [{"id": "<check id>", "status": "met|not_met|unclear", "file": "<path>", '
        '"line": <n>, "note": "<one sentence>"}], "comments": [{"file": "<path>", "line": <n>, "severity": '
        '"blocker|major|minor|nit", "text": "..."}], "verdict": "approve|changes_requested", "summary": "<two sentences>"}\n'
        "Rules: answer every check id once. A check is met only if you cite the file and the line in the diff that shows "
        "it; the line numbers are the new file's, as the diff's + lines show them. Approve only if every check is met and "
        "no comment is a blocker.\n"
        + data_rule(nonce)
    )


def citable(diff: list[dict]) -> dict[str, set[int]]:
    """For each changed file, the new-file line numbers the diff shows (added and context lines)."""
    lines: dict[str, set[int]] = {}
    for d in diff:
        if d.get("status") == "deleted":
            continue
        shown: set[int] = set()
        n = None
        for row in str(d.get("diff", "")).splitlines():
            m = _HUNK.match(row)
            if m:
                n = int(m.group(1))
                continue
            if n is None or row.startswith(("---", "+++")):
                continue
            if row.startswith("+") or row.startswith(" "):
                shown.add(n)
                n += 1
            # "-" lines are not in the new file.
        lines[d["path"]] = shown
    return lines


def checks(plan: dict) -> list[dict]:
    """The plan's acceptance checks, numbered: the IDs the answer must use."""
    out = []
    for t in plan.get("tasks", []):
        for a in t.get("acceptance", []):
            out.append({"id": f"c{len(out) + 1}", "task": t["id"], "check": a})
    return out


def validate(text: str, want: list[dict], cite: dict[str, set[int]]) -> tuple[dict | None, list[str]]:
    try:
        data = json.loads(text)
    except ValueError as e:
        return None, [f"the answer is not JSON ({e})"]
    if not isinstance(data, dict):
        return None, ["the answer must be a JSON object"]
    problems: list[str] = []
    ids = {c["id"] for c in want}

    def where(item: dict, what: str, required: bool) -> None:
        f, ln = item.get("file"), item.get("line")
        if f is None and ln is None and not required:
            return
        if not isinstance(f, str) or not isinstance(ln, int):
            problems.append(f"{what} must cite a file and a line number")
        elif f not in cite:
            problems.append(f"{what} cites {f}, which the change does not touch")
        elif ln not in cite[f]:
            problems.append(f"{what} cites {f} line {ln}, which is not in the diff")

    acceptance = data.get("acceptance")
    seen: set[str] = set()
    if not isinstance(acceptance, list):
        problems.append('"acceptance" must be a list')
        acceptance = []
    for a in acceptance:
        if not isinstance(a, dict) or a.get("id") not in ids:
            problems.append(f"acceptance item {a!r} does not name a check id")
            continue
        if a["id"] in seen:
            problems.append(f"check {a['id']} is answered twice")
        seen.add(a["id"])
        if a.get("status") not in STATUSES:
            problems.append(f"check {a['id']} needs status met, not_met or unclear")
        where(a, f"check {a['id']}", required=a.get("status") == "met")
    missing = sorted(ids - seen, key=lambda i: int(i[1:]))
    if missing:
        problems.append(f"these checks have no answer: {', '.join(missing)}")
    comments = data.get("comments", [])
    if not isinstance(comments, list):
        problems.append('"comments" must be a list')
        comments = []
    for n, c in enumerate(comments, start=1):
        if not isinstance(c, dict) or not str(c.get("text") or "").strip():
            problems.append(f"comment {n} needs text")
            continue
        if c.get("severity") not in SEVERITIES:
            problems.append(f"comment {n} needs severity blocker, major, minor or nit")
        where(c, f"comment {n}", required=False)
    if data.get("verdict") not in ("approve", "changes_requested"):
        problems.append('"verdict" must be approve or changes_requested')
    return (data, []) if not problems else (None, problems)


#: Comment severities that are worth a Developer round on their own.
FIX_SEVERITIES = ("blocker", "major")


def decide(data: dict) -> str:
    """Krevu's rule, whatever the model said: changes are requested for a not_met check or a blocker or major
    comment, and only then. Unclear checks and minor comments go to the person at Gate 2 instead of a fix round
    that could not settle them (a check about a file outside the diff stays unclear however the code changes)."""
    if any(a.get("status") == "not_met" for a in data["acceptance"]) or any(c.get("severity") in FIX_SEVERITIES for c in data.get("comments", [])):
        return "changes_requested"
    return "approve"


def run(ctx: AgentContext, plan: dict, qa: dict | None, findings: list[dict], skills_text: str, round_: int) -> dict[str, Any]:
    """Review the change. Returns {"verdict", "summary", "acceptance", "comments"} (validated)."""
    ctx.emit("agent.started", {"agent": AGENT, "step": "Reviewing the change" if round_ == 0 else f"Reviewing again (round {round_})"})
    ctx.check()
    answer = ctx.tools.call(AGENT, "sandbox.diff", {})
    if not answer.ok:
        raise AgentFailed(AGENT, f"The Review agent could not read the diff: {answer.message}")
    diff = list(answer.result.get("files", []))
    cite = citable(diff)
    want = checks(plan)
    if not diff:
        # Nothing changed (the project already had it): there is nothing to cite and nothing to review, so no model
        # call. Every check is unclear; the person sees an empty change at Gate 2.
        acceptance = [{"task": c["task"], "check": c["check"], "status": "unclear", "note": "The change is empty: nothing shows it."} for c in want]
        summary = "The change is empty: the project already has what the plan describes, so there is nothing to review."
        ctx.emit("review.verdict", {"verdict": "approve", "summary": summary, "comments": [], "acceptance": acceptance, "round": round_})
        ctx.emit("agent.finished", {"agent": AGENT, "summary": "Nothing to review: the change is empty."})
        return {"verdict": "approve", "summary": summary, "acceptance": acceptance, "comments": []}
    tests = (qa or {}).get("tests", [])
    facts = {
        "tests": {"passed": bool((qa or {}).get("passed")), "total": len(tests),
                  "failed": [t["name"] for t in tests if t["outcome"] == "failed"], "skipped": [t["name"] for t in tests if t["outcome"] == "skipped"]},
        "security": [{k: f.get(k) for k in ("severity", "state", "rule", "file", "line", "title")} for f in findings],
    }
    user = ("The acceptance checks to answer:\n" + json.dumps(want, indent=1) + "\n\n"
            "The diff:\n" + as_data("sandbox.diff", "\n".join(d.get("diff", "") for d in diff), ctx.nonce) + "\n\n"
            "Tests and security:\n" + as_data("qa and security", json.dumps(facts, indent=1), ctx.nonce) + "\n\n"
            "Skills to review against:\n" + skills_text)
    messages = [{"role": "system", "content": system_prompt(ctx.nonce)}, {"role": "user", "content": user}]
    problems: list[str] = []
    for attempt in range(ctx.retries + 1):
        completion = ctx.call(AGENT, "review", messages)
        data, problems = validate(completion.text, want, cite)
        if data is not None:
            break
        ctx.emit("log.line", {"agent": AGENT, "stream": "stderr", "text": "The review was refused: " + "; ".join(problems)})
        messages += [{"role": "assistant", "content": completion.text},
                     {"role": "user", "content": "That review was refused: " + "; ".join(problems) +
                      ". Cite only files and lines the diff shows. Answer again, JSON only."}]
    else:
        raise AgentFailed(AGENT, "The Review agent gave no valid review after 3 tries. Last problem: " + "; ".join(problems[:3]) + ".")

    by_id = {c["id"]: c for c in want}
    acceptance = []
    for a in data["acceptance"]:
        c = by_id[a["id"]]
        item = {"task": c["task"], "check": c["check"], "status": a["status"]}
        if isinstance(a.get("file"), str) and isinstance(a.get("line"), int):
            item |= {"file": a["file"], "line": a["line"]}
        if a.get("note"):
            item["note"] = str(a["note"])[:300]
        acceptance.append(item)
    acceptance.sort(key=lambda x: int(next(c["id"] for c in want if c["task"] == x["task"] and c["check"] == x["check"])[1:]))
    comments = []
    for c in data.get("comments", []):
        item = {"text": str(c["text"])[:600], "severity": c["severity"]}
        if isinstance(c.get("file"), str) and isinstance(c.get("line"), int):
            item |= {"file": c["file"], "line": c["line"]}
        comments.append(item)
    verdict = decide(data)
    summary = str(data.get("summary") or "").strip()[:400] or (
        "Every acceptance check is met." if verdict == "approve" else "Some acceptance checks are not met yet.")
    if verdict == "approve" and data.get("verdict") != "approve":
        # The model asked for changes for reasons Krevu does not send back to the Developer: say so first.
        unclear = sum(a["status"] == "unclear" for a in acceptance)
        summary = (f"No check is unmet and no comment is above minor, so no fix round"
                   + (f"; {unclear} check{'s are' if unclear != 1 else ' is'} unclear, for you to judge at the gate" if unclear else "")
                   + ". The reviewer wrote: " + summary)[:600]
    ctx.emit("review.verdict", {"verdict": "approve" if verdict == "approve" else "request_changes", "summary": summary,
                                "comments": comments, "acceptance": acceptance, "round": round_})
    met = sum(a["status"] == "met" for a in acceptance)
    ctx.emit("agent.finished", {"agent": AGENT, "summary": f"{'Approves' if verdict == 'approve' else 'Asks for changes'}: "
                                                           f"{met} of {len(acceptance)} checks met, {len(comments)} comments."})
    return {"verdict": verdict, "summary": summary, "acceptance": acceptance, "comments": comments}


def fix_brief(review: dict, nonce: str) -> str:
    """The Review agent's requests for the Developer (fenced as data)."""
    todo = [a for a in review["acceptance"] if a["status"] != "met"]
    shown = {"checks not met": todo, "comments": [c for c in review["comments"] if c["severity"] in ("blocker", "major")] or review["comments"]}
    return "The Review agent asks for these changes:\n" + as_data("review", json.dumps(shown, indent=1), nonce)
