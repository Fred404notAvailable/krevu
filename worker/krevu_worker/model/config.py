"""config/model.json: the real model's settings and prices (docs/model.md). Nothing here is hard-coded."""

from __future__ import annotations

import datetime as dt
import json
import os
from dataclasses import dataclass
from pathlib import Path

from .base import Usage

REPO = Path(__file__).resolve().parents[3]
DEFAULT_PATH = REPO / "config" / "model.json"
DEFAULT_GROQ_PATH = REPO / "config" / "model.groq.json"
DAYS = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"]


@dataclass(frozen=True)
class Rates:
    """USD per token."""

    input_cache_hit: float
    input_cache_miss: float
    output: float


@dataclass(frozen=True)
class AgentSettings:
    thinking: bool
    max_tokens: int
    reasoning_effort: str | None = None


@dataclass(frozen=True)
class RetryPolicy:
    max_attempts: int = 4
    base_delay: float = 1.0
    max_delay: float = 20.0


@dataclass(frozen=True)
class ModelConfig:
    provider: str
    base_url: str
    model: str
    thinking_param: str
    reasoning_in_completion: bool
    timeout: float
    retry: RetryPolicy
    agents: dict[str, AgentSettings]
    peak: Rates
    off_peak: Rates
    peak_days: frozenset[int]
    peak_windows: tuple[tuple[dt.time, dt.time], ...]
    #: The gateway prompts pass through (None: the provider's own API), and whether the model takes image parts.
    gateway: str | None = None
    images: bool = False

    def agent(self, name: str) -> AgentSettings:
        return self.agents.get(name) or AgentSettings(thinking=False, max_tokens=1000)

    def is_peak(self, at: dt.datetime) -> bool:
        at = at.astimezone(dt.timezone.utc)
        if at.weekday() not in self.peak_days:
            return False
        t = at.time()
        return any(start <= t < end for start, end in self.peak_windows)

    def rates(self, at: dt.datetime | None = None) -> Rates:
        return self.peak if self.is_peak(at or dt.datetime.now(dt.timezone.utc)) else self.off_peak

    def cost(self, usage: Usage, at: dt.datetime | None = None) -> float:
        """What a call cost, from its usage record."""
        r = self.rates(at)
        miss = max(usage.input_tokens - usage.cached_input_tokens, 0)
        output = usage.output_tokens
        if not self.reasoning_in_completion and usage.reasoning_tokens:
            output += usage.reasoning_tokens
        return usage.cached_input_tokens * r.input_cache_hit + miss * r.input_cache_miss + output * r.output

    def worst_case(self, input_tokens: int, max_tokens: int, at: dt.datetime | None = None) -> float:
        """The most a call can cost: every input token a cache miss, every allowed output token used."""
        r = self.rates(at)
        return input_tokens * r.input_cache_miss + max_tokens * r.output


def _time(s: str) -> dt.time:
    h, m = s.split(":")
    return dt.time(int(h), int(m))


def load(path: str | os.PathLike | None = None) -> ModelConfig:
    mode = os.environ.get("KREVU_MODEL", "scripted").strip().lower()
    fallback = DEFAULT_GROQ_PATH if mode == "groq" else DEFAULT_PATH
    p = Path(path or os.environ.get("KREVU_MODEL_CONFIG") or fallback)
    j = json.loads(p.read_text(encoding="utf-8"))
    per = float(j["prices"]["perTokens"])

    def rates(r: dict) -> Rates:
        return Rates(r["inputCacheHit"] / per, r["inputCacheMiss"] / per, r["output"] / per)

    retry = j.get("retry", {})
    return ModelConfig(
        provider=j["provider"], base_url=j["baseUrl"].rstrip("/"), model=j["model"],
        thinking_param=j.get("thinkingParam", "deepseek"),
        reasoning_in_completion=bool(j.get("reasoningTokensInCompletion", True)),
        timeout=float(j.get("timeoutSeconds", 120)),
        retry=RetryPolicy(int(retry.get("maxAttempts", 4)), float(retry.get("baseDelaySeconds", 1)), float(retry.get("maxDelaySeconds", 20))),
        agents={name: AgentSettings(bool(a.get("thinking", False)), int(a["maxTokens"]), a.get("reasoningEffort"))
                for name, a in j.get("agents", {}).items()},
        peak=rates(j["prices"]["peak"]), off_peak=rates(j["prices"]["offPeak"]),
        peak_days=frozenset(DAYS.index(d) for d in j["peakHoursUtc"]["days"]),
        peak_windows=tuple((_time(a), _time(b)) for a, b in j["peakHoursUtc"]["windows"]),
        gateway=(j.get("gateway") or None), images=bool(j.get("images", False)),
    )
