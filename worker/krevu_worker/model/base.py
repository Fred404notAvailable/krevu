"""The one interface every agent uses to talk to a model (docs/model.md).

    complete(messages, tools=None, response_format=None, max_tokens=..., thinking=False)
        -> Completion(text, tool_calls, usage, model)

Messages are OpenAI chat messages: {"role": "system" | "user" | "assistant" | "tool",
"content": str | [parts]}. An image is a part {"type": "image_url", "image_url": {"url":
"data:image/png;base64,..."}} (see image_part).

`agent` and `step` say who is calling. The scripted client answers by them; the
real client uses them only for the local debug file.
"""

from __future__ import annotations

import base64
import math
from dataclasses import dataclass, field
from typing import Any, Protocol

Message = dict[str, Any]


@dataclass(frozen=True)
class Usage:
    """Token counts of one call, as the provider reported them."""

    input_tokens: int
    cached_input_tokens: int = 0
    output_tokens: int = 0
    #: Thinking tokens, when the provider reports them (part of output_tokens for DeepSeek).
    reasoning_tokens: int | None = None


@dataclass(frozen=True)
class ToolCall:
    id: str
    name: str
    #: The arguments as the model wrote them: a JSON string, not yet trusted.
    arguments: str


@dataclass(frozen=True)
class Completion:
    text: str
    tool_calls: list[ToolCall] = field(default_factory=list)
    usage: Usage = field(default_factory=lambda: Usage(0))
    #: The model ID the provider says answered.
    model: str = ""
    finish_reason: str | None = None
    #: Thinking text (DeepSeek's reasoning_content). Needed when a later call sends tool results back.
    reasoning: str | None = None


class ModelError(Exception):
    """A call that did not produce an answer. `kind` says why; `retryable` whether trying again can help."""

    kind = "error"
    retryable = False

    def __init__(self, message: str, status: int | None = None, retry_after: float | None = None):
        super().__init__(message)
        self.status = status
        self.retry_after = retry_after


class ModelTimeout(ModelError):
    kind = "timeout"
    retryable = True


class RateLimited(ModelError):
    kind = "rate_limited"
    retryable = True


class ServerError(ModelError):
    kind = "server_error"
    retryable = True


class NetworkError(ModelError):
    kind = "network"
    retryable = True


class ClientError(ModelError):
    """A 4xx other than 429: the request or the key is wrong. Trying again does not help."""

    kind = "client_error"


class ModelClient(Protocol):
    def complete(self, messages: list[Message], tools: list[dict] | None = None, response_format: dict | None = None, *,
                 max_tokens: int, thinking: bool = False, reasoning_effort: str | None = None,
                 agent: str = "", step: str = "") -> Completion: ...


def image_part(data: bytes, mime: str = "image/png") -> dict:
    """An image as a message content part."""
    return {"type": "image_url", "image_url": {"url": f"data:{mime};base64,{base64.b64encode(data).decode('ascii')}"}}


def count_tokens(messages: list[Message]) -> int:
    """An upper estimate of the input tokens: one token per 3 UTF-8 bytes, plus 4 per message.

    There is no tokenizer here; English text runs at about 4 bytes per token and
    CJK at about 3, so this overestimates, which is the safe side for the cost
    check. An image part counts as 1,024 tokens (DeepSeek's maximum per image).
    """
    total = 0
    for m in messages:
        total += 4
        content = m.get("content")
        parts = content if isinstance(content, list) else [content]
        for p in parts:
            if p is None:
                continue
            if isinstance(p, str):
                total += math.ceil(len(p.encode("utf-8")) / 3)
            elif isinstance(p, dict) and p.get("type") == "image_url":
                total += 1024
            elif isinstance(p, dict):
                total += math.ceil(len(str(p.get("text", "")).encode("utf-8")) / 3)
        for call in m.get("tool_calls") or []:
            total += math.ceil(len(str(call).encode("utf-8")) / 3)
    return total
