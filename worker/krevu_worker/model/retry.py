"""Retrying 429s, 5xx answers, timeouts and network errors, with backoff and a cap (docs/model.md)."""

from __future__ import annotations

import random
import time
from typing import Callable

from .base import Completion, Message, ModelClient, ModelError, ModelTimeout, NetworkError, RateLimited, ServerError
from .config import RetryPolicy


class RetryingClient:
    """Wraps any ModelClient. Other errors (a 4xx, a refusal) are not retried."""

    def __init__(self, inner: ModelClient, policy: RetryPolicy, sleep: Callable[[float], None] = time.sleep,
                 jitter: Callable[[], float] = random.random, on_retry: Callable[[ModelError, int, float], None] | None = None):
        self.inner = inner
        self.policy = policy
        self.sleep = sleep
        self.jitter = jitter
        self.on_retry = on_retry

    def delay(self, attempt: int, error: ModelError) -> float:
        """The wait before attempt + 1 (attempt counts from 1)."""
        if error.retry_after is not None:
            return min(max(error.retry_after, 0.0), self.policy.max_delay)
        base = min(self.policy.base_delay * 2 ** (attempt - 1), self.policy.max_delay)
        return min(base * (1 + 0.25 * self.jitter()), self.policy.max_delay)

    def complete(self, messages: list[Message], tools: list[dict] | None = None, response_format: dict | None = None, *,
                 max_tokens: int, thinking: bool = False, reasoning_effort: str | None = None,
                 agent: str = "", step: str = "") -> Completion:
        attempt = 1
        while True:
            try:
                return self.inner.complete(messages, tools, response_format, max_tokens=max_tokens, thinking=thinking,
                                           reasoning_effort=reasoning_effort, agent=agent, step=step)
            except ModelError as e:
                if not e.retryable or attempt >= self.policy.max_attempts:
                    raise
                wait = self.delay(attempt, e)
                if self.on_retry:
                    self.on_retry(e, attempt, wait)
                self.sleep(wait)
                attempt += 1


class FallbackModelClient:
    """Falls back to a secondary ModelClient if the primary fails with retryable quota/availability errors."""

    FALLBACK_ERRORS = (RateLimited, ModelTimeout, NetworkError, ServerError)

    def __init__(self, primary: ModelClient, fallback: ModelClient,
                 on_fallback: Callable[[ModelError], None] | None = None):
        self.primary = primary
        self.fallback = fallback
        self.on_fallback = on_fallback

    def complete(self, messages: list[Message], tools: list[dict] | None = None, response_format: dict | None = None, *,
                 max_tokens: int, thinking: bool = False, reasoning_effort: str | None = None,
                 agent: str = "", step: str = "") -> Completion:
        try:
            return self.primary.complete(messages, tools, response_format, max_tokens=max_tokens, thinking=thinking,
                                         reasoning_effort=reasoning_effort, agent=agent, step=step)
        except self.FALLBACK_ERRORS as err:
            if self.on_fallback:
                self.on_fallback(err)
            return self.fallback.complete(messages, tools, response_format, max_tokens=max_tokens, thinking=thinking,
                                          reasoning_effort=reasoning_effort, agent=agent, step=step)
