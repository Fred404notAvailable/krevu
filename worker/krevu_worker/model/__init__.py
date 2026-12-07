"""The model client (docs/model.md): one interface, a scripted client for tests and OpenAI-compatible clients (DeepSeek, Groq).

make_client() picks one with KREVU_MODEL: "scripted" (the default), "deepseek", or "groq".
"""

from __future__ import annotations

import os

from .base import (ClientError, Completion, Message, ModelClient, ModelError, ModelTimeout, NetworkError, RateLimited,
                   ServerError, ToolCall, Usage, count_tokens, image_part)
from .config import DEFAULT_GROQ_PATH, ModelConfig, load as load_config
from .deepseek import DeepSeekClient
from .retry import RetryingClient
from .scripted import ScriptedModelClient

MODES = ("scripted", "deepseek", "groq")


def mode_from_env() -> str:
    mode = os.environ.get("KREVU_MODEL", "scripted").strip().lower() or "scripted"
    if mode not in MODES:
        raise ValueError(f"KREVU_MODEL must be one of {', '.join(MODES)}, not {mode!r}")
    return mode


def make_client(mode: str | None = None, config: ModelConfig | None = None, sleep=None) -> ModelClient:
    """The client for this worker, wrapped in retries. Keys come from KREVU_DEEPSEEK_API_KEY or KREVU_GROQ_API_KEY."""
    mode = mode or mode_from_env()
    if config is None:
        default_path = DEFAULT_GROQ_PATH if mode == "groq" and not os.environ.get("KREVU_MODEL_CONFIG") else None
        config = load_config(default_path)
    inner: ModelClient
    if mode == "deepseek":
        inner = DeepSeekClient(config, os.environ.get("KREVU_DEEPSEEK_API_KEY", ""), key_env="KREVU_DEEPSEEK_API_KEY")
    elif mode == "groq":
        key = os.environ.get("KREVU_GROQ_API_KEY") or os.environ.get("GROQ_API_KEY") or ""
        inner = DeepSeekClient(config, key, key_env="KREVU_GROQ_API_KEY")
    else:
        inner = ScriptedModelClient.from_env()
    kwargs = {"sleep": sleep} if sleep is not None else {}
    return RetryingClient(inner, config.retry, **kwargs)


__all__ = [
    "ClientError", "Completion", "DeepSeekClient", "Message", "ModelClient", "ModelConfig", "ModelError", "ModelTimeout",
    "NetworkError", "RateLimited", "RetryingClient", "ScriptedModelClient", "ServerError", "ToolCall", "Usage",
    "count_tokens", "image_part", "load_config", "make_client", "mode_from_env",
]
