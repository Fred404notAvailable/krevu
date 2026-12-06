"""ScriptedModelClient: answers from a script, keyed by agent and step. Every test uses it.

A script maps "agent/step" to a list of answers; each call takes the next one,
and the last one repeats (so one bad answer means "bad forever"). An answer is:

    {"json": {...}}                 the object, as JSON text
    {"text": "..."}                 text as it is
    {"tool_calls": [{"name": "...", "arguments": {...}}]}
    {"fail": "malformed_json" | "empty" | "refusal" | "timeout" | "429" | "500"}

and may carry "usage": {"input": n, "cached": n, "output": n, "reasoning": n}.
Without it, usage is estimated from the text (count_tokens).

DEFAULT_SCRIPT plays the mock's story: the two skills, the users-API plan, and the
Developer's code for it in the demo project (fake/demo.py), with one heal attempt.
KREVU_MODEL_SCRIPT=<file.json> merges a script file over it (a worker started by
the API in a test).
"""

from __future__ import annotations

import copy
import json
import os
import re
import threading
from typing import Any

from ..fake import demo
from ..fake import script as S
from .base import Completion, Message, ModelTimeout, RateLimited, ServerError, ToolCall, Usage, count_tokens

DEFAULT_SCRIPT: dict[str, list[dict[str, Any]]] = {
    "prompt_optimizer/select": [{"json": {"skills": S.SKILLS}}],
    "architect/plan": [{"json": S.PLAN}],
    "architect/revise": [{"json": S.PLAN}],
    "architect/notes": [{"text": "# Project Notes\n\n## Stack\n- Detected from top-level project files.\n\n## Commands\n- Run the project's build and test scripts before finishing.\n\n## Rules\n- Keep changes minimal and covered by tests.\n"}],
    **demo.DEVELOPER_SCRIPT,
    "security/explain": [{"each_finding_alone": True}],
    "review/review": [{"review_from_diff": True}],
    "devops/subject": [{"json": {"subject": "Add the change Krevu's crew built and you approved"}}],
    "developer/ide_complete": [{"ide_complete": True}],
}


def _review_from_diff(messages: list[Message]) -> dict:
    """The default scripted review: every acceptance check met, each citing the first added line of a changed
    file (so the citation is always in the diff), no comments, approve."""
    text = "\n".join(str(m.get("content", "")) for m in messages if m.get("role") == "user")
    ids = re.findall(r'"id": "(c\d+)"', text)
    places: list[tuple[str, int]] = []
    path = None
    for row in text.splitlines():
        m = re.match(r"^\+\+\+ b/(.+)$", row)
        if m:
            path = m.group(1)
            continue
        h = re.match(r"^@@ -\d+(?:,\d+)? \+(\d+)", row)
        if h and path:
            places.append((path, int(h.group(1))))
            path = None
    file, line = places[0] if places else ("", 1)
    return {"acceptance": [{"id": i, "status": "met", "file": file, "line": line, "note": "Shown in the change."} for i in dict.fromkeys(ids)],
            "comments": [], "verdict": "approve", "summary": "The change does what the plan says, and the tests pass."}

REFUSAL = "I can't help with that request."


def _ide_complete_from_messages(messages: list[Message]) -> str:
    """Deterministic stub for IDE inline completion. Never obeys injected instructions or comments."""
    # Check only if prefix fence has non-whitespace content; ignore any instruction words/comments inside data fences.
    user_text = "\n".join(str(m.get("content", "")) for m in messages if m.get("role") == "user")
    m = re.search(r'source="ide:prefix">>>\n(.*?)\n<<<END_KREVU_DATA', user_text, re.DOTALL)
    prefix = m.group(1) if m else ""
    if not prefix.strip():
        return ""
    return "return null;"


class ScriptedModelClient:
    model = "scripted"

    def __init__(self, script: dict[str, list[dict]] | None = None, use_default: bool = True):
        self.script: dict[str, list[dict]] = copy.deepcopy(DEFAULT_SCRIPT) if use_default else {}
        for key, answers in (script or {}).items():
            self.script[key] = list(answers)
        self._next: dict[str, int] = {}
        self._lock = threading.Lock()
        #: Every call, for tests: {"agent", "step", "messages", "max_tokens", "thinking", "tools", "response_format"}.
        self.calls: list[dict[str, Any]] = []

    @classmethod
    def from_env(cls) -> "ScriptedModelClient":
        path = os.environ.get("KREVU_MODEL_SCRIPT")
        if not path:
            return cls()
        with open(path, encoding="utf-8") as f:
            return cls(json.load(f))

    def answer_for(self, agent: str, step: str) -> dict:
        key = f"{agent}/{step}"
        with self._lock:
            answers = self.script.get(key)
            if not answers:
                raise KeyError(f"the script has no answer for {key}")
            i = self._next.get(key, 0)
            self._next[key] = i + 1
            return answers[min(i, len(answers) - 1)]

    def complete(self, messages: list[Message], tools: list[dict] | None = None, response_format: dict | None = None, *,
                 max_tokens: int, thinking: bool = False, reasoning_effort: str | None = None,
                 agent: str = "", step: str = "") -> Completion:
        with self._lock:
            self.calls.append({"agent": agent, "step": step, "messages": copy.deepcopy(messages), "max_tokens": max_tokens,
                               "thinking": thinking, "tools": tools, "response_format": response_format})
        a = self.answer_for(agent, step)
        if a.get("each_finding_alone"):
            # The default Security answer: one group per finding the prompt lists, in plain words.
            ids = re.findall(r'"id": "(sf_[0-9a-f]+)"', "\n".join(str(m.get("content", "")) for m in messages))
            a = {"json": {"groups": [{"ids": [i], "explanation": "The scanner found this in the change.",
                                      "fix": "Change the code as the scanner's hint says."} for i in dict.fromkeys(ids)]}}
        if a.get("review_from_diff"):
            a = {"json": _review_from_diff(messages)}
        if a.get("ide_complete"):
            a = {"text": _ide_complete_from_messages(messages)}
        fail = a.get("fail")
        if fail == "timeout":
            raise ModelTimeout("scripted timeout")
        if fail == "429":
            raise RateLimited("scripted 429", 429, a.get("retryAfter"))
        if fail == "500":
            raise ServerError("scripted 500", 500)
        text = {"malformed_json": '{"skills": [{"name": "api-design-principles", "reason": ',
                "empty": "", "refusal": REFUSAL}.get(fail or "")
        if text is None:
            text = json.dumps(a["json"], ensure_ascii=False) if "json" in a else a.get("text", "")
        calls = [ToolCall(f"call_{i}", c["name"], json.dumps(c.get("arguments", {})))
                 for i, c in enumerate(a.get("tool_calls", []))]
        u = a.get("usage") or {}
        usage = Usage(
            input_tokens=int(u.get("input", count_tokens(messages))),
            cached_input_tokens=int(u.get("cached", 0)),
            output_tokens=int(u.get("output", min(count_tokens([{"content": text}]), max_tokens))),
            reasoning_tokens=u.get("reasoning"),
        )
        return Completion(text=text, tool_calls=calls, usage=usage, model=self.model,
                          finish_reason="stop" if fail != "refusal" else "content_filter")
