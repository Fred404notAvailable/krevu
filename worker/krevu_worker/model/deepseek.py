"""DeepSeekClient: the OpenAI-compatible chat completions API (docs/model.md).

One attempt per complete(); wrap it in RetryingClient for retries. The key is
only ever put in the Authorization header. Nothing here logs a prompt or an
answer; KREVU_MODEL_DEBUG_FILE turns on a local debug file (off by default).
"""

from __future__ import annotations

import datetime as dt
import json
import os
import re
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
        capped_tokens = max_tokens
        if not thinking and self.config.provider == "DeepSeek" and self.config.thinking_param == "deepseek":
            capped_tokens = min(capped_tokens, 8192)
        clean_messages = _sanitize_messages(
            messages,
            keep_reasoning=(self.config.provider == "DeepSeek" or self.config.thinking_param == "deepseek"),
        )
        body: dict[str, Any] = {"model": self.config.model, "messages": clean_messages, "max_tokens": capped_tokens, "stream": False}
        if tools:
            body["tools"] = tools
        if response_format:
            body["response_format"] = response_format
        if not thinking and (tools or response_format):
            body["temperature"] = 0.2
        if self.config.thinking_param == "deepseek":
            body["thinking"] = {"type": "enabled" if thinking else "disabled"}
            if thinking and reasoning_effort:
                body["reasoning_effort"] = reasoning_effort
        return body

    def _send(self, body: dict[str, Any]) -> tuple[int, dict[str, str], bytes]:
        headers = {"Content-Type": "application/json", "Authorization": f"Bearer {self._key}", "User-Agent": USER_AGENT}
        return self.transport(
            f"{self.config.base_url}/chat/completions",
            headers,
            json.dumps(body, ensure_ascii=False).encode("utf-8"),
            self.config.timeout,
        )

    def complete(self, messages: list[Message], tools: list[dict] | None = None, response_format: dict | None = None, *,
                 max_tokens: int, thinking: bool = False, reasoning_effort: str | None = None,
                 agent: str = "", step: str = "") -> Completion:
        body = self.body(messages, tools, response_format, max_tokens, thinking, reasoning_effort)
        status, res_headers, raw = self._send(body)
        parse_attempts = 0
        param_recovered = False
        while status == 400:
            if _is_parse_failure_400(raw) and parse_attempts < 3:
                parse_attempts += 1
                body = _build_parse_retry_body(body, parse_attempts, disable_parallel=(self.config.thinking_param == "none"))
                status, res_headers, raw = self._send(body)
                continue
            if not param_recovered:
                recovered_body = _maybe_recover_400_body(body, raw)
                if recovered_body is not None:
                    param_recovered = True
                    body = recovered_body
                    status, res_headers, raw = self._send(body)
                    continue
            break
        if status == 429:
            raise RateLimited("rate limited (429)", status, _retry_after(res_headers))
        if status >= 500:
            raise ServerError(f"the model service failed ({status})", status, _retry_after(res_headers))
        if status >= 400:
            # Never forward raw error.message (untrusted & could echo prompt/key); allow safe code/param token only.
            reason = _safe_error_reason(raw)
            suffix = f": {reason}" if reason else ""
            raise ClientError(f"the model service refused the request ({status}{suffix})", status)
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
            tool_calls=[ToolCall(c.get("id") or f"call_{i}", c["function"]["name"], c["function"].get("arguments") or "{}")
                        for i, c in enumerate(message.get("tool_calls") or [])],
            usage=Usage(
                input_tokens=int(usage.get("prompt_tokens", 0)),
                cached_input_tokens=int(cached_tokens or 0),
                output_tokens=int(usage.get("completion_tokens", 0)),
                reasoning_tokens=details.get("reasoning_tokens"),
            ),
            model=data.get("model", self.config.model),
            finish_reason=choice.get("finish_reason"),
            reasoning=message.get("reasoning_content") or message.get("reasoning"),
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


_SAFE_TOKEN = re.compile(r"^[a-zA-Z0-9_.:-]{1,48}$")


def _sanitize_messages(messages: list[Message], *, keep_reasoning: bool) -> list[Message]:
    out: list[Message] = []
    for idx, m in enumerate(messages):
        if m.get("role") != "assistant":
            out.append(m)
            continue
        msg = dict(m)
        if not keep_reasoning:
            msg.pop("reasoning_content", None)
        if msg.get("tool_calls"):
            fixed_calls = []
            for j, tc in enumerate(msg["tool_calls"]):
                c = dict(tc)
                if not c.get("id"):
                    c["id"] = f"call_{idx}_{j}"
                fn = dict(c.get("function") or {})
                raw_args = fn.get("arguments")
                if not isinstance(raw_args, str) or not raw_args.strip():
                    fn["arguments"] = "{}"
                else:
                    try:
                        json.loads(raw_args)
                    except ValueError:
                        fn["arguments"] = "{}"
                c["function"] = fn
                fixed_calls.append(c)
            msg["tool_calls"] = fixed_calls
        out.append(msg)
    return out


def _safe_error_reason(raw: bytes) -> str:
    """Extracts only fixed-shape error metadata (code/type/param); never echoes arbitrary provider messages."""
    try:
        err = (json.loads(raw.decode("utf-8", errors="ignore")) or {}).get("error")
        if not isinstance(err, dict):
            return ""
        parts = []
        for field in ("code", "type", "param"):
            val = err.get(field)
            if isinstance(val, str) and _SAFE_TOKEN.match(val) and val not in parts:
                parts.append(val)
        return "/".join(parts[:2])
    except Exception:
        return ""


_PARSE_RETRY_CODES = frozenset({"output_parse_failed", "tool_use_failed", "json_validate_failed"})


def _is_parse_failure_400(raw: bytes) -> bool:
    try:
        err = (json.loads(raw.decode("utf-8", errors="ignore")) or {}).get("error")
        if not isinstance(err, dict):
            return False
        code = str(err.get("code") or "").strip().lower()
        return code in _PARSE_RETRY_CODES
    except Exception:
        return False


def _build_parse_retry_body(body: dict[str, Any], attempt: int, *, disable_parallel: bool) -> dict[str, Any]:
    next_body = dict(body)
    thinking_cfg = next_body.get("thinking")
    if not (isinstance(thinking_cfg, dict) and thinking_cfg.get("type") == "enabled"):
        next_body["temperature"] = 0.0
    if disable_parallel and next_body.get("tools"):
        next_body["parallel_tool_calls"] = False
    if attempt >= 2:
        msgs = list(next_body.get("messages") or [])
        nudge = ("Your previous response failed API output parsing. Emit strictly valid JSON for a single tool call "
                 "(with properly escaped quotes/newlines), or respond cleanly without malformed tags.")
        if not msgs or msgs[-1].get("content") != nudge:
            msgs.append({"role": "user", "content": nudge})
        next_body["messages"] = msgs
    return next_body


def _maybe_recover_400_body(body: dict[str, Any], raw: bytes) -> dict[str, Any] | None:
    """Safely recovers from known parameter-limit or gateway-field 400s with a one-shot retry body."""
    try:
        text = raw.decode("utf-8", errors="ignore").lower()
    except Exception:
        return None
    cur_max = int(body.get("max_tokens") or 0)
    if cur_max > 2048 and any(k in text for k in ("max_tokens", "max_completion_tokens", "context_length", "maximum context", "[1, 8192]")):
        next_max = min(cur_max // 2, 8192) if cur_max > 8192 else max(2048, cur_max // 2)
        return {**body, "max_tokens": next_max}
    if "reasoning_content" in text and any(isinstance(m, dict) and "reasoning_content" in m for m in body.get("messages") or []):
        stripped = [{k: v for k, v in m.items() if k != "reasoning_content"} if isinstance(m, dict) else m for m in body["messages"]]
        return {**body, "messages": stripped}
    if "temperature" in text and "temperature" in body:
        next_body = dict(body)
        next_body.pop("temperature", None)
        return next_body
    return None


def _retry_after(headers: dict[str, str]) -> float | None:
    for k, v in headers.items():
        if k.lower() == "retry-after":
            try:
                return float(v)
            except ValueError:
                return None
    return None


__all__ = ["DeepSeekClient", "ModelError", "urllib_transport"]
