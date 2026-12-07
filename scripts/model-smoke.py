"""Smoke test for the model connection.

Three calls: a text prompt, a tool-call prompt and a small image prompt. Each
prints the HTTP status, the model the API returned, the tokens used and the
estimated cost. A refused call (for example images on a text-only model) is
reported and the next call still runs. See docs/model.md for models and prices.

Configuration comes only from environment variables; the key is never read
from or written to a file. Standard library only.

    LLM_BASE_URL   default https://api.orcarouter.ai/v1
    LLM_MODEL      default orcarouter/free
    LLM_API_KEY    the key for that provider

    Older names still work as fallbacks: KREVU_MODEL_BASE_URL, KREVU_MODEL_ID,
    KREVU_MODEL_API_KEY, KREVU_DEEPSEEK_API_KEY.

Providers (set all three variables together, each needs its own key):

    OrcaRouter, free   https://api.orcarouter.ai/v1          orcarouter/free
    OrcaRouter, paid   https://api.orcarouter.ai/v1          deepseek/deepseek-v4.1-flash
    NVIDIA NIM         https://integrate.api.nvidia.com/v1   deepseek-ai/deepseek-v4.1-flash  (hosted endpoint deprecated, see docs/model.md)
    DeepSeek direct    https://api.deepseek.com              deepseek-flash

    python scripts/model-smoke.py [--model ID] [--base-url URL] [--thinking]

Exit code 0 when the text call returned HTTP 200, 1 when it did not, 2 when
no key is set.
"""

from __future__ import annotations

import argparse
import base64
import datetime as dt
import json
import os
import struct
import sys
import urllib.error
import urllib.request
import zlib

DEFAULT_BASE_URL = "https://api.orcarouter.ai/v1"
DEFAULT_MODEL = "orcarouter/free"
DEEPSEEK_URL = "https://api.deepseek.com"

BASE_URL_ENVS = ("LLM_BASE_URL", "KREVU_MODEL_BASE_URL")
MODEL_ENVS = ("LLM_MODEL", "KREVU_MODEL_ID")
KEY_ENVS = ("LLM_API_KEY", "KREVU_MODEL_API_KEY", "KREVU_DEEPSEEK_API_KEY")


def first_env(names: tuple[str, ...]) -> tuple[str, str]:
    """(value, variable name) of the first variable that is set, or ("", "")."""
    for n in names:
        v = os.environ.get(n, "").strip()
        if v:
            return v, n
    return "", ""


# USD per 1M tokens at peak (cache hit, cache miss, output); off-peak is half.
# Peak is 01:00-04:00 and 06:00-10:00 UTC (DeepSeek: Monday to Friday only;
# OrcaRouter lists no weekday rule). Models not listed have no price on file.
V41_FLASH = {"hit": 0.006, "miss": 0.30, "out": 1.20}
FREE = {"hit": 0.0, "miss": 0.0, "out": 0.0}
PRICES = {
    "deepseek-flash": V41_FLASH,
    "deepseek/deepseek-v4.1-flash": V41_FLASH,
    "deepseek/deepseek-v4.1-flash-1017": V41_FLASH,
    "orcarouter/free": FREE,
    "deepseek/deepseek-v4-flash-free": FREE,
    "deepseek/deepseek-v4.1-flash-free": FREE,
}
PEAK_HOURS = set(range(1, 4)) | set(range(6, 10))


def is_direct(base: str) -> bool:
    return base.rstrip("/") == DEEPSEEK_URL


def is_peak(now: dt.datetime, base: str) -> bool:
    weekday_ok = now.weekday() < 5 if is_direct(base) else True
    return weekday_ok and now.hour in PEAK_HOURS


def cost(usage: dict, now: dt.datetime, base: str, model: str) -> float | None:
    price = PRICES.get(model)
    if price is None:
        return None
    factor = 1.0 if is_peak(now, base) else 0.5
    hit = usage.get("prompt_cache_hit_tokens", 0)
    miss = usage.get("prompt_cache_miss_tokens", (usage.get("prompt_tokens") or 0) - hit)
    out = usage.get("completion_tokens") or 0
    return factor * (hit * price["hit"] + miss * price["miss"] + out * price["out"]) / 1_000_000


def tiny_png(w: int = 64, h: int = 64, rgb: tuple[int, int, int] = (220, 30, 30)) -> bytes:
    """A solid-colour PNG, built here so the script needs no image file."""
    raw = (b"\x00" + bytes(rgb) * w) * h

    def chunk(kind: bytes, data: bytes) -> bytes:
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)

    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(raw)) + chunk(b"IEND", b""))


def call(base: str, key: str, body: dict) -> tuple[int, dict | str]:
    """POST /chat/completions. Returns (HTTP status, parsed JSON) or (status, error text); 0 = no response."""
    req = urllib.request.Request(
        base + "/chat/completions",
        data=json.dumps(body).encode("utf-8"),
        headers={"Content-Type": "application/json", "Authorization": f"Bearer {key}", "User-Agent": "Krevu-worker/1"},
        method="POST",
    )
    try:
        with urllib.request.urlopen(req, timeout=180) as r:
            return r.status, json.loads(r.read().decode("utf-8"))
    except urllib.error.HTTPError as e:
        return e.code, e.read().decode("utf-8", "replace")[:600]
    except urllib.error.URLError as e:
        return 0, f"could not reach {base}: {e.reason}"
    except TimeoutError:
        return 0, f"no answer from {base} within 180 s"


def report(name: str, status: int, res: dict | str, now: dt.datetime, base: str, model: str) -> float:
    print(f"\n== {name} ==")
    print(f"  HTTP status    : {status if status else 'no response'}")
    if not isinstance(res, dict):
        print(f"  error          : {res}")
        return 0.0
    u = res.get("usage") or {}
    msg = (res.get("choices") or [{}])[0].get("message") or {}
    c = cost(u, now, base, model)
    print(f"  model returned : {res.get('model')}")
    print(f"  tokens         : prompt {u.get('prompt_tokens')}, completion {u.get('completion_tokens')}, total {u.get('total_tokens')}")
    reasoning = (u.get("completion_tokens_details") or {}).get("reasoning_tokens")
    if reasoning:
        print(f"  reasoning      : {reasoning} tokens")
    if c is None:
        print(f"  estimated cost : unknown (no price on file for {model}; see docs/model.md)")
    else:
        print(f"  estimated cost : ${c:.6f} ({'free model' if PRICES.get(model) is FREE else ('peak' if is_peak(now, base) else 'off-peak') + ' rates'})")
    for t in msg.get("tool_calls") or []:
        print(f"  tool call      : {t['function']['name']}({t['function']['arguments']})")
    if msg.get("content"):
        print(f"  answer         : {msg['content'].strip()[:200]}")
    return c or 0.0


def main() -> int:
    env_base, base_from = first_env(BASE_URL_ENVS)
    env_model, model_from = first_env(MODEL_ENVS)
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("--base-url", default=env_base or DEFAULT_BASE_URL, help="API base URL (else LLM_BASE_URL, else %(default)s)")
    ap.add_argument("--model", default=env_model or DEFAULT_MODEL, help="model id (else LLM_MODEL, else %(default)s)")
    ap.add_argument("--thinking", action="store_true", help="turn DeepSeek thinking mode on (DeepSeek direct only; off by default there)")
    args = ap.parse_args()
    base, model = args.base_url.rstrip("/"), args.model

    key, key_from = first_env(KEY_ENVS)
    if not key:
        print(f"Set {KEY_ENVS[0]} (or {', '.join(KEY_ENVS[1:])}) first. Nothing was sent.", file=sys.stderr)
        return 2

    # DeepSeek's own thinking switch is only sent to DeepSeek directly. Through
    # a router or NIM the model keeps its default, so the token limits leave
    # room for reasoning before the answer.
    direct = is_direct(base)
    thinking = {"thinking": {"type": "enabled" if args.thinking else "disabled"}} if direct else {}
    room = 0 if (direct and not args.thinking) else 2000
    def src(value: str, flag: str, env_value: str, env_name: str, default: str) -> str:
        if flag in sys.argv[1:] or any(a.startswith(flag + "=") for a in sys.argv[1:]):
            return f"{value} (from {flag})"
        if env_name and value == env_value:
            return f"{value} (from {env_name})"
        return f"{value} (default)" if value == default else value
    print(f"Base URL : {src(base, '--base-url', env_base.rstrip('/'), base_from, DEFAULT_BASE_URL)}")
    print(f"Model    : {src(model, '--model', env_model, model_from, DEFAULT_MODEL)}")
    print(f"Key      : from {key_from}")

    now = dt.datetime.now(dt.timezone.utc)
    total, statuses = 0.0, {}

    def ask(name: str, body: dict) -> dict | str:
        body = {"model": model, **thinking, **body}
        body["max_tokens"] += room
        status, res = call(base, key, body)
        statuses[name] = status
        nonlocal total
        total += report(name, status, res, now, base, model)
        return res

    # 1. Text
    ask("1. Text", {"max_tokens": 200, "messages": [
        {"role": "user", "content": "Reply with one short sentence: what is 17 times 3?"}]})

    # 2. Tool call: the model should call get_weather; we do not answer it.
    tools = [{"type": "function", "function": {
        "name": "get_weather",
        "description": "Get the current weather for a city.",
        "parameters": {"type": "object", "properties": {"city": {"type": "string"}}, "required": ["city"]},
    }}]
    res = ask("2. Tool call", {"max_tokens": 300, "tools": tools, "messages": [
        {"role": "user", "content": "What is the weather in Lisbon right now? Use the tool."}]})
    if isinstance(res, dict):
        calls = ((res.get("choices") or [{}])[0].get("message") or {}).get("tool_calls") or []
        if not any(c["function"]["name"] == "get_weather" for c in calls):
            print("  WARNING: the model did not call get_weather")

    # 3. Image: a 64x64 red square, sent inline as base64.
    b64 = base64.b64encode(tiny_png()).decode("ascii")
    ask("3. Image", {"max_tokens": 100, "messages": [{"role": "user", "content": [
        {"type": "text", "text": "What single colour fills this image? Answer in one word."},
        {"type": "image_url", "image_url": {"url": f"data:image/png;base64,{b64}", "detail": "low"}},
    ]}]})

    print("\nSummary: " + ", ".join(f"{n} -> {s if s else 'no response'}" for n, s in statuses.items()))
    print(f"Total estimated cost: ${total:.6f}" + ("" if PRICES.get(model) is not None else " (unknown prices not counted)"))
    return 0 if statuses.get("1. Text") == 200 else 1


if __name__ == "__main__":
    sys.exit(main())
