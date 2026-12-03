"""The Security agent (docs/security-review-devops.md).

It runs the scanners through the API's tool gate (security.scan: Semgrep, gitleaks and OSV-Scanner,
offline, in a scan container, on the run's changed files and the project's dependency files) and
reports one list of findings.

The scanner decides each finding's severity, through the table in the docs. The model is asked only
to group duplicates, explain each finding in plain words and suggest the fix; anything it says about
severity is ignored. A leaked secret's value never reaches this agent: the scan keeps only the file,
the line and the rule. Thinking is off; the cost check runs before the call.
"""

from __future__ import annotations

import json
from typing import Any

from ..tools import as_data, data_rule
from .context import AgentContext

AGENT = "security"
RANK = {"critical": 0, "high": 1, "medium": 2, "low": 3, "info": 4}
BLOCKING = ("critical", "high")


def unacknowledged(findings: list[dict], exported: list[str] | None) -> list[dict]:
    """The critical findings that keep Approve disabled: open, and in a file that is exported (None: every file)."""
    return [f for f in findings if f.get("severity") == "critical" and f.get("state", "open") == "open"
            and (exported is None or not f.get("file") or f["file"] in exported)]


def system_prompt(nonce: str) -> str:
    return (
        "You are Krevu's Security agent. You get the findings of security scanners (Semgrep, gitleaks, OSV-Scanner) on a "
        "change. Group the findings that are the same problem with the same cause, explain each group in one or two plain "
        "sentences for a developer, and suggest the fix in one sentence.\n"
        "You never decide or change a severity: the scanner's severity stands, whatever you think of it.\n"
        'Answer with JSON only: {"groups": [{"ids": ["<finding id>", ...], "explanation": "...", "fix": "..."}]}. '
        "Every finding id appears in exactly one group.\n"
        + data_rule(nonce)
    )


def validate(text: str, ids: list[str]) -> tuple[list[dict] | None, list[str]]:
    """The groups, or the exact problems. Unknown fields (a severity, say) are dropped, not obeyed."""
    try:
        data = json.loads(text)
    except ValueError as e:
        return None, [f"the answer is not JSON ({e})"]
    groups = data.get("groups") if isinstance(data, dict) else None
    if not isinstance(groups, list):
        return None, ['the answer needs "groups": a list']
    seen: set[str] = set()
    problems: list[str] = []
    out: list[dict] = []
    for n, g in enumerate(groups, start=1):
        if not isinstance(g, dict) or not isinstance(g.get("ids"), list) or not g["ids"]:
            problems.append(f"group {n} needs ids: a list of finding ids")
            continue
        for i in g["ids"]:
            if i not in ids:
                problems.append(f"group {n} names {i!r}, which is not a finding")
            elif i in seen:
                problems.append(f"{i} is in more than one group")
            seen.add(i)
        out.append({"ids": [i for i in g["ids"] if i in ids],
                    "explanation": str(g.get("explanation") or "").strip()[:600],
                    "fix": str(g.get("fix") or "").strip()[:400]})
    missing = [i for i in ids if i not in seen]
    if missing:
        problems.append(f"these findings are in no group: {', '.join(missing)}")
    return (out, []) if not problems else (None, problems)


def explain(ctx: AgentContext, findings: list[dict]) -> list[dict]:
    """The model's groups; on three invalid answers, one group per finding with the scanner's own words."""
    ids = [f["id"] for f in findings]
    shown = [{k: f.get(k) for k in ("id", "severity", "scanner", "rule", "file", "line", "message")} for f in findings]
    messages = [{"role": "system", "content": system_prompt(ctx.nonce)},
                {"role": "user", "content": "The scanners' findings:\n" + as_data("security.scan", json.dumps(shown, indent=1), ctx.nonce)}]
    for attempt in range(ctx.retries + 1):
        completion = ctx.call(AGENT, "explain", messages)
        groups, problems = validate(completion.text, ids)
        if groups is not None:
            return groups
        ctx.emit("log.line", {"agent": AGENT, "stream": "stderr", "text": "The explanation was refused: " + "; ".join(problems)})
        messages += [{"role": "assistant", "content": completion.text},
                     {"role": "user", "content": "That answer was refused: " + "; ".join(problems) + ". Answer again, JSON only."}]
    return [{"ids": [i], "explanation": "", "fix": ""} for i in ids]


def run(ctx: AgentContext, previous: list[dict], round_: int) -> tuple[list[dict], dict[str, Any]]:
    """Scan, explain and report. Returns (the findings with their states, the scan's facts)."""
    ctx.emit("agent.started", {"agent": AGENT, "step": "Scanning the change" if round_ == 0 else f"Scanning again (round {round_})"})
    ctx.check()
    answer = ctx.tools.call(AGENT, "security.scan", {})
    if not answer.ok:
        result: dict[str, Any] = {"findings": [], "notRun": {"all scanners": answer.message}, "osvDbDate": None, "scanned": []}
    else:
        result = answer.result
    raw: list[dict] = list(result.get("findings") or [])
    not_run = [{"scanner": k, "reason": v} for k, v in (result.get("notRun") or {}).items()]
    for n in not_run:
        ctx.emit("log.line", {"agent": AGENT, "stream": "stderr", "text": f"{n['scanner']} did not run: {n['reason']}"})
    ctx.emit("agent.progress", {"agent": AGENT, "message": f"Scanned {len(result.get('scanned') or [])} files: {len(raw)} findings",
                                "tool": "security.scan"})

    by_id = {f["id"]: f for f in raw}
    groups = explain(ctx, raw) if raw else []
    acknowledged = {f["id"] for f in previous if f.get("state") == "acknowledged"}
    found: list[dict] = []
    for g in groups:
        members = sorted((by_id[i] for i in g["ids"]), key=lambda f: (RANK.get(f["severity"], 9), f["file"], f.get("line") or 0))
        lead = members[0]
        finding = {"id": lead["id"], "severity": lead["severity"], "title": lead["message"],
                   "detail": g["explanation"] or lead["message"], "scanner": lead["scanner"], "rule": lead["rule"],
                   "state": "acknowledged" if lead["id"] in acknowledged else "open"}
        if lead.get("file"):
            finding["file"] = lead["file"]
        if lead.get("line"):
            finding["line"] = lead["line"]
        fix = g["fix"] or lead.get("fixHint")
        if fix:
            finding["fixHint"] = fix
        also = [f"{m['file']}:{m['line']}" if m.get("line") else m["file"] for m in members[1:]]
        if also:
            finding["also"] = also
        found.append(finding)
    # A finding from an earlier scan that is gone now was fixed.
    now = {i for g in groups for i in g["ids"]}
    fixed = [{**f, "state": "fixed"} for f in previous if f["id"] not in now and f.get("state") in ("open", "acknowledged")]
    keep_fixed = [f for f in previous if f.get("state") == "fixed" and f["id"] not in now]
    findings = sorted(found, key=lambda f: (RANK.get(f["severity"], 9), f.get("file", ""), f.get("line") or 0)) + fixed + keep_fixed
    payload: dict[str, Any] = {"findings": findings, "round": round_, "scanned": len(result.get("scanned") or [])}
    if not_run:
        payload["notRun"] = not_run
    if result.get("osvDbDate"):
        payload["osvDbDate"] = result["osvDbDate"]
    ctx.emit("security.findings", payload)
    open_ = [f for f in findings if f["state"] == "open"]
    blocking = [f for f in open_ if f["severity"] in BLOCKING]
    summary = ("No security issues found." if not open_ else
               f"{len(open_)} open finding{'s' if len(open_) != 1 else ''}, {len(blocking)} critical or high.")
    if not_run:
        summary += f" Not run: {', '.join(n['scanner'] for n in not_run)}."
    ctx.emit("agent.finished", {"agent": AGENT, "summary": summary})
    return findings, {"notRun": not_run, "osvDbDate": result.get("osvDbDate")}


def blocking(findings: list[dict]) -> list[dict]:
    """Open critical and high findings: they go back to the Developer."""
    return [f for f in findings if f.get("state") == "open" and f["severity"] in BLOCKING]


def fix_brief(findings: list[dict], nonce: str) -> str:
    """The findings for the Developer's fix task (fenced; a secret's value was never in them)."""
    shown = [{k: f.get(k) for k in ("severity", "rule", "file", "line", "title", "detail", "fixHint")} for f in findings]
    return ("Security found these problems in the change. Fix each one in the code; for a leaked secret, remove it from the "
            "file and read it from configuration or an environment variable instead:\n"
            + as_data("security.findings", json.dumps(shown, indent=1), nonce))
