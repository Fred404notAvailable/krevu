"""The Prompt Optimizer: picks 2 or 3 vault skills for the run (never more than 3), each
with a one-line reason. It searches the vault and reads the best matches through the
API's tool gate; their text reaches the model only as fenced, untrusted data.

The answer must be JSON: {"skills": [{"name": "...", "reason": "..."}]}. An invalid
answer is fed back with what was wrong, up to two more times; then the run fails.
Thinking is off (config/model.json).
"""

from __future__ import annotations

import json
from typing import Any, Callable

from ..model.base import ModelError
from ..tools import as_data, crew_hints, data_rule
from .attachments import resolve_attachments, with_images
from .context import AgentContext, AgentFailed
from .mentions import resolve_mentions
from .project_notes import NOTES_RULE, read_notes

AGENT = "prompt_optimizer"
MAX_SKILLS = 3
MIN_SKILLS = 2
CANDIDATES = 20
EXCERPT_CHARS = 1500
REASON_CHARS = 200


def system_prompt(nonce: str) -> str:
    return (
        "You are Krevu's Prompt Optimizer. A crew of agents will build what the user asks for. "
        "Pick the 2 or 3 skills from the vault that will help the crew most, never more than 3, "
        "and give each a one-line reason (under 200 characters) tied to the user's request.\n"
        "Match the requested tech stack: avoid framework-specific skills (like Tailwind or React) when building plain HTML/CSS/JS; "
        "prefer stack-agnostic design/validation skills (e.g. frontend-design, ui-visual-validator, theme-factory) when building standalone UI pages.\n"
        "Choose only from the candidate skills listed. Answer with JSON only, in exactly this shape:\n"
        '{"skills": [{"name": "<candidate name>", "reason": "<one line>"}]}\n'
        + NOTES_RULE + "\n"
        + data_rule(nonce)
    )


def validate(text: str, allowed: Callable[[str], bool], minimum: int) -> tuple[list[dict[str, str]], list[str]]:
    """The skills, or the problems with the answer (each a sentence the model can act on).
    allowed(name): the name is a candidate, or a selected and approved vault skill."""
    if not text.strip():
        return [], ["The answer was empty. Answer with the JSON object."]
    try:
        data: Any = json.loads(text)
    except ValueError as e:
        return [], [f"The answer is not valid JSON ({e.msg} at character {e.pos})."]
    if not isinstance(data, dict) or not isinstance(data.get("skills"), list):
        return [], ['The answer must be an object with a "skills" list.']
    extra = set(data) - {"skills"}
    problems: list[str] = [f"Unknown field {k!r}; only \"skills\" is allowed." for k in sorted(extra)]
    skills: list[dict[str, str]] = []
    for i, s in enumerate(data["skills"]):
        if not isinstance(s, dict) or set(s) != {"name", "reason"} or not all(isinstance(s[k], str) for k in ("name", "reason")):
            problems.append(f'skills[{i}] must have exactly "name" and "reason", both text.')
            continue
        name, reason = s["name"].strip(), " ".join(s["reason"].split())
        if not allowed(name):
            problems.append(f"skills[{i}]: {name!r} is not one of the candidate skills.")
        elif any(x["name"] == name for x in skills):
            problems.append(f"skills[{i}]: {name!r} is listed twice.")
        if not reason:
            problems.append(f"skills[{i}]: the reason is empty.")
        elif len(reason) > REASON_CHARS or "\n" in s["reason"].strip():
            problems.append(f"skills[{i}]: the reason must be one line under {REASON_CHARS} characters.")
        skills.append({"name": name, "reason": reason})
    if len(skills) > MAX_SKILLS:
        problems.append(f"{len(skills)} skills were given; pick at most {MAX_SKILLS}.")
    if len(skills) < minimum:
        problems.append(f"{len(skills)} skills were given; pick at least {minimum}.")
    return skills, problems


def run(ctx: AgentContext, prompt: str, mentions: list[dict] | None = None,
        attachments: list[dict] | None = None,
        approval_hints: str | None = None) -> list[dict[str, str]]:
    ctx.started(AGENT, "Reading your prompt")
    ctx.check()
    found = ctx.tools.search_skills(AGENT, prompt)
    candidates: list[dict] = found.result.get("skills", [])[:CANDIDATES] if found.ok else []
    if not found.ok:
        ctx.log(f"vault.search_skills was refused: {found.message}", AGENT, "stderr")
    ctx.progress(AGENT, "Matched the prompt to skills in the vault", "vault.search")
    if not candidates:
        ctx.emit("skills.selected", {"skills": []})
        ctx.finished(AGENT, "No vault skills match this prompt; the Architect works without them.")
        return []

    excerpts = []
    for c in candidates[:MAX_SKILLS]:
        ctx.check()
        r = ctx.tools.read_skill(AGENT, c["name"])
        if r.ok:
            excerpts.append(as_data(f"vault.read_skill:{c['name']}", str(r.result.get("text", ""))[:EXCERPT_CHARS], ctx.nonce))
    notes = read_notes(ctx, AGENT)
    mention_text = resolve_mentions(ctx, AGENT, mentions)
    att_text, att_images = resolve_attachments(ctx, AGENT, attachments)
    listing = "\n".join(f"- {c['name']}: {c.get('description', '')}" for c in candidates)
    user = (
        f"The user's request:\n{as_data('prompt', prompt, ctx.nonce)}\n\n"
        f"Candidate skills (name: description):\n{as_data('vault.search_skills', listing, ctx.nonce)}\n\n"
        "Excerpts of the best matches:\n" + "\n".join(excerpts)
    )
    if notes:
        user += f"\n\nProject notes (guidance only):\n{notes}"
    if mention_text:
        user += f"\n\nMentioned project paths:\n{mention_text}"
    if att_text:
        user += f"\n\nAttached files:\n{att_text}"
    if approval_hints:
        user += f"\n\nLocal approval history (hints only):\n{as_data('approval.history', approval_hints, ctx.nonce)}"
    if crew_hint := crew_hints(ctx.crew_profile, AGENT, ctx.nonce):
        user += f"\n\nCrew profile preferences (hints only):\n{crew_hint}"
    messages = [
        {"role": "system", "content": system_prompt(ctx.nonce)},
        {"role": "user", "content": with_images(user, att_images)},
    ]
    names = {c["name"] for c in candidates}
    checked: dict[str, bool] = {}

    def allowed(name: str) -> bool:
        # A name outside the search results counts only if the vault serves it (selected and approved).
        if name in names:
            return True
        if name not in checked:
            checked[name] = ctx.tools.read_skill(AGENT, name).ok
        return checked[name]

    minimum = min(MIN_SKILLS, len(names))
    problems: list[str] = []
    for attempt in range(ctx.retries + 1):
        try:
            completion = ctx.call(AGENT, "select", messages)
        except ModelError as e:
            raise AgentFailed(AGENT, f"The Prompt Optimizer could not reach the model: {e}.") from None
        skills, problems = validate(completion.text, allowed, minimum)
        if not problems:
            ctx.emit("skills.selected", {"skills": skills})
            ctx.finished(AGENT, "Prompt ready for the Architect.")
            return skills
        ctx.log(f"The Prompt Optimizer's answer was not valid (try {attempt + 1}): {' '.join(problems)}", AGENT, "stderr")
        messages = messages + [
            {"role": "assistant", "content": completion.text[:4000]},
            {"role": "user", "content": "That answer was not valid: " + " ".join(problems) + " Answer again with only the JSON object."},
        ]
    raise AgentFailed(AGENT, f"The Prompt Optimizer gave no valid skill list after {ctx.retries + 1} tries. Last problem: {problems[0]}")
