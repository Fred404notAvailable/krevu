"""Smoke test for the model connection (DeepSeek V4.1 Flash, model id deepseek-flash).

Three calls: a text prompt, a tool-call prompt and a small image prompt. For
each it prints the model id the API returned, the tokens used and the
estimated cost. See docs/model.md for where the prices come from.

The key comes only from the environment variable KREVU_DEEPSEEK_API_KEY; it is
never read from or written to a file. Standard library only (no pip install).

    $env:KREVU_DEEPSEEK_API_KEY = "<your key>"     # PowerShell, this window only
    python scripts/model-smoke.py

Options: --thinking turns thinking mode on (off by default, to keep the smoke
test cheap); --model to try another id.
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

BASE_URL = "https://api.deepseek.com"
MODEL = "deepseek-flash"
KEY_ENV = "KREVU_DEEPSEEK_API_KEY"

# USD per 1M tokens at peak; off-peak is half (docs/model.md, Models & Pricing).
PEAK = {"hit": 0.006, "miss": 0.30, "out": 1.20}
# Peak: 01:00-04:00 and 06:00-10:00 UTC, Monday to Friday. Chinese public
# holidays are off-peak too, but the list is not published in the docs, so on
# a holiday this overestimates.
PEAK_HOURS = set(range(1, 4)) | set(range(6, 10))


def is_peak(now: dt.datetime) -> bool:
    return now.weekday() < 5 and now.hour in PEAK_HOURS


def cost(usage: dict, now: dt.datetime) -> float:
    factor = 1.0 if is_peak(now) else 0.5
    hit = usage.get("prompt_cache_hit_tokens", 0)
    miss = usage.get("prompt_cache_miss_tokens", usage.get("prompt_tokens", 0) - hit)
    out = usage.get("completion_tokens", 0)
    return factor * (hit * PEAK["hit"] + miss * PEAK["miss"] + out * PEAK["out"]) / 1_000_000


def tiny_png(w: int = 64, h: int = 64, rgb: tuple[int, int, int] = (220, 30, 30)) -> bytes:
    """A solid-colour PNG, built here so the script needs no image file."""
    row = b"\x00" + bytes(rgb) * w
    raw = row * h

    def chunk(kind: bytes, data: bytes) -> bytes:
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)

    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(raw)) + chunk(b"IEND", b""))


def call(key: str, body: dict) -> dict:
    req = urllib.request.Request(
        BASE_URL + "/chat/completions",
        data=json.dumps(body).encode("utf-8"),
        headers={"Content-Type": "application/json", "Authorization": f"Bearer {key}"},
        method="POST",
    )
    try:
        with urllib.request.urlopen(req, timeout=120) as r:
            return json.loads(r.read().decode("utf-8"))
    except urllib.error.HTTPError as e:
        detail = e.read().decode("utf-8", "replace")[:500]
        raise SystemExit(f"HTTP {e.code} from DeepSeek: {detail}") from None
    except urllib.error.URLError as e:
        raise SystemExit(f"Could not reach {BASE_URL}: {e.reason}") from None


def report(name: str, res: dict, now: dt.datetime) -> float:
    u = res.get("usage") or {}
    msg = (res.get("choices") or [{}])[0].get("message") or {}
    c = cost(u, now)
    print(f"\n== {name} ==")
    print(f"  model returned : {res.get('model')}")
    print(f"  tokens         : prompt {u.get('prompt_tokens')} (cache hit {u.get('prompt_cache_hit_tokens', 0)}, miss {u.get('prompt_cache_miss_tokens', 0)}), "
          f"completion {u.get('completion_tokens')}, total {u.get('total_tokens')}")
    reasoning = (u.get("completion_tokens_details") or {}).get("reasoning_tokens")
    if reasoning:
        print(f"  reasoning      : {reasoning} tokens (see docs/model.md: whether these are inside completion_tokens is unconfirmed)")
    print(f"  estimated cost : ${c:.6f} ({'peak' if is_peak(now) else 'off-peak'} rates)")
    if msg.get("tool_calls"):
        for t in msg["tool_calls"]:
            print(f"  tool call      : {t['function']['name']}({t['function']['arguments']})")
    if msg.get("content"):
        print(f"  answer         : {msg['content'].strip()[:200]}")
    return c


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("--thinking", action="store_true", help="turn thinking mode on (default off)")
    ap.add_argument("--model", default=MODEL)
    args = ap.parse_args()

    key = os.environ.get(KEY_ENV, "").strip()
    if not key:
        print(f"Set {KEY_ENV} first (see docs/model.md). Nothing was sent.", file=sys.stderr)
        return 2

    thinking = {"thinking": {"type": "enabled" if args.thinking else "disabled"}}
    now = dt.datetime.now(dt.timezone.utc)
    total = 0.0

    # 1. Text
    res = call(key, {"model": args.model, "max_tokens": 200, **thinking, "messages": [
        {"role": "user", "content": "Reply with one short sentence: what is 17 times 3?"}]})
    total += report("1. Text", res, now)

    # 2. Tool call: the model should call get_weather; we do not answer it.
    tools = [{"type": "function", "function": {
        "name": "get_weather",
        "description": "Get the current weather for a city.",
        "parameters": {"type": "object", "properties": {"city": {"type": "string"}}, "required": ["city"]},
    }}]
    res = call(key, {"model": args.model, "max_tokens": 300, **thinking, "tools": tools, "messages": [
        {"role": "user", "content": "What is the weather in Lisbon right now? Use the tool."}]})
    total += report("2. Tool call", res, now)
    calls = ((res.get("choices") or [{}])[0].get("message") or {}).get("tool_calls") or []
    if not any(c["function"]["name"] == "get_weather" for c in calls):
        print("  WARNING: the model did not call get_weather")

    # 3. Image: a 64x64 red square, sent inline as base64.
    b64 = base64.b64encode(tiny_png()).decode("ascii")
    res = call(key, {"model": args.model, "max_tokens": 100, **thinking, "messages": [{"role": "user", "content": [
        {"type": "text", "text": "What single colour fills this image? Answer in one word."},
        {"type": "image_url", "image_url": {"url": f"data:image/png;base64,{b64}", "detail": "low"}},
    ]}]})
    total += report("3. Image", res, now)

    print(f"\nTotal estimated cost: ${total:.6f}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
