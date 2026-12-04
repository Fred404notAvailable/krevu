"""Small text helpers shared by the graph's agents and the Phase 2 fake worker (which re-exports them)."""

from __future__ import annotations

import math
import re


class Stopped(Exception):
    """Stop arrived: the run ends at its next check."""


def title_from_prompt(prompt: str) -> str:
    """A chat's title from its first prompt (the web's titleFromPrompt)."""
    t = re.sub(r"[.?!]+$", "", re.sub(r"\s+", " ", prompt.strip()))
    short = re.sub(r"\s+\S*$", "", t[:45]) + "…" if len(t) > 48 else t
    return short[0].upper() + short[1:] if short else "New chat"


def money(x: float) -> str:
    """JavaScript's toFixed(2), for amounts shown to the person."""
    return f"{math.floor(x * 100 + 0.5) / 100:.2f}"
