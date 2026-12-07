"""DeepSeekClient: the OpenAI-compatible chat completions API (docs/model.md).

One attempt per complete(); wrap it in RetryingClient for retries. The key is
only ever put in the Authorization header. Nothing here logs a prompt or an
answer; KREVU_MODEL_DEBUG_FILE turns on a local debug file (off by default).
"""

from __future__ import annotations

import datetime as dt
import json
import os
import socket
import urllib.error
import urllib.request
from typing import Any, Callable

from .base import (ClientError, Completion, Message, ModelError, ModelTimeout, NetworkError, RateLimited, ServerError,
                   ToolCall, Usage)
from .config import ModelConfig

#: Sent with every call. Python's default ("Python-urllib/3.x") is blocked outright by some gateways' bot
#: protection (AICredits answers 403, Cloudflare error 1010), so the worker names itself.
USER_AGENT = "Krevu-worker/1"

#: transport(url, headers, body, timeout) -> (status, headers, body). Replaced in tests.
Transport = Callable[[str, dict[str, str], bytes, float], tuple[int, dict[str, str], bytes]]


def urllib_transport(url: str, headers: dict[str, str], body: bytes, timeout: float) -> tuple[int, dict[str, str], bytes]:
    req = urllib.request.Request(url, data=body, method="POST", headers=headers)
    try:
        with urllib.request.urlopen(req, timeout=timeout) as res:
            return res.status, dict(res.headers.items()), res.read()
    except urllib.error.HTTPError as e:
        return e.code, dict(e.headers.items()) if e.headers else {}, e.read() or b""
    except (socket.timeout, TimeoutError) as e:
        raise ModelTimeout(f"no answer within {timeout:g} s") from None
    except urllib.error.URLError as e:
        if isinstance(e.reason, (socket.timeout, TimeoutError)):
            raise ModelTimeout(f"no answer within {timeout:g} s") from None
        raise NetworkError(f"could not reach the model ({type(e.reason).__name__})") from None


class DeepSeekClient:
    def __init__(self, config: ModelConfig, api_key: str, transport: Transport = urllib_transport,
                 debug_file: str | None = None, key_env: str = "KREVU_DEEPSEEK_API_KEY"):
        if not api_key:
            raise ValueError(f"{config.provider} client needs a key ({key_env})")
        self.config = config
        self._key = api_key
        self.transport = transport
        self.debug_file = debug_file if debug_file is not None else os.environ.get("KREVU_MODEL_DEBUG_FILE") or None

    def __repr__(self) -> str:   # never show the key
        return f"DeepSeekClient(model={self.config.model!r})"

    def body(self, messages: list[Message], tools: list[dict] | None, response_format: dict | None, max_tokens: int,
             thinking: bool, reasoning_effort: str | None) -> dict[str, Any]:
        body: dict[str, Any] = {"model": self.config.model, "messages": messages, "max_tokens": max_tokens, "stream": False}
        if tools:
            body["tools"] = tools
        if response_format:
            body["response_format"] = response_format
        if self.config.thinking_param == "deepseek":
            body["thinking"] = {"type": "enabled" if thinking else "disabled"}
            if thinking and reasoning_effort:
                body["reasoning_effort"] = reasoning_effort
        return body

    def complete(self, messages: list[Message], tools: list[dict] | None = None, response_format: dict | None = None, *,
                 max_tokens: int, thinking: bool = False, reasoning_effort: str | None = None,
                 agent: str = "", step: str = "") -> Completion:
        body = self.body(messages, tools, response_format, max_tokens, thinking, reasoning_effort)
        headers = {"Content-Type": "application/json", "Authorization": f"Bearer {self._key}", "User-Agent": USER_AGENT}
        status, res_headers, raw = self.transport(f"{self.config.base_url}/chat/completions", headers,
                                                  json.dumps(body, ensure_ascii=False).encode("utf-8"), self.config.timeout)
        if status == 429:
            raise RateLimited("rate limited (429)", status, _retry_after(res_headers))
        if status >= 500:
            raise ServerError(f"the model service failed ({status})", status, _retry_after(res_headers))
        if status >= 400:
            # The provider's message is not passed on: it is untrusted and could echo what was sent.
            raise ClientError(f"the model service refused the request ({status})", status)
        try:
            data = json.loads(raw.decode("utf-8"))
            choice = data["choices"][0]
            message = choice["message"]
        except (ValueError, KeyError, IndexError, TypeError):
            raise ServerError("the model service sent an answer that is not chat completion JSON", status) from None
        usage = data.get("usage") or {}
        prompt_details = usage.get("prompt_tokens_details") or {}
        details = usage.get("completion_tokens_details") or {}
        cached_tokens = usage.get("prompt_cache_hit_tokens")
        if cached_tokens is None:
            cached_tokens = prompt_details.get("cached_tokens", 0)
        completion = Completion(
            text=message.get("content") or "",
            tool_calls=[ToolCall(c.get("id", ""), c["function"]["name"], c["function"].get("arguments") or "{}")
                        for c in message.get("tool_calls") or []],
            usage=Usage(
                input_tokens=int(usage.get("prompt_tokens", 0)),
                cached_input_tokens=int(cached_tokens or 0),
                output_tokens=int(usage.get("completion_tokens", 0)),
                reasoning_tokens=details.get("reasoning_tokens"),
            ),
            model=data.get("model", self.config.model),
            finish_reason=choice.get("finish_reason"),
            reasoning=message.get("reasoning_content"),
        )
        self._debug(agent, step, body, completion)
        return completion

    def _debug(self, agent: str, step: str, body: dict, completion: Completion) -> None:
        if not self.debug_file:
            return
        entry = {"at": dt.datetime.now(dt.timezone.utc).isoformat(), "agent": agent, "step": step, "request": body,
                 "answer": completion.text, "toolCalls": [c.__dict__ for c in completion.tool_calls],
                 "usage": completion.usage.__dict__, "model": completion.model}
        with open(self.debug_file, "a", encoding="utf-8") as f:
            f.write(json.dumps(entry, ensure_ascii=False) + "\n")


def _retry_after(headers: dict[str, str]) -> float | None:
    for k, v in headers.items():
        if k.lower() == "retry-after":
            try:
                return float(v)
            except ValueError:
                return None
    return None


__all__ = ["DeepSeekClient", "ModelError", "urllib_transport"]
