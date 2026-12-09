"""Hides secrets in text before it goes into a prompt: the same high-confidence patterns as the API's
SecretMask (api/Krevu.Api/Services/SecretMask.cs). The API already masks every tool result and event; this
is the worker's own second line, for what the model itself wrote earlier in a conversation."""

from __future__ import annotations

import re

PATTERNS = [
    (re.compile(r"-----BEGIN (?:[A-Z]+ )*PRIVATE KEY-----[\s\S]*?(?:-----END (?:[A-Z]+ )*PRIVATE KEY-----|$)"), "private key"),
    (re.compile(r"\b(?:AKIA|ASIA|AGPA|AIDA|AROA|ANPA|ANVA)[0-9A-Z]{16}\b"), "AWS key"),
    (re.compile(r"\b[rs]k_(?:live|test)_[0-9A-Za-z]{16,}\b"), "Stripe key"),
    (re.compile(r"\b(?:gh[pousr]_[0-9A-Za-z]{30,}|github_pat_[0-9A-Za-z_]{40,})\b"), "GitHub token"),
    (re.compile(r"\bxox[abposr]-[0-9A-Za-z-]{10,}\b"), "Slack token"),
    (re.compile(r"\bAIza[0-9A-Za-z_\-]{35}\b"), "Google API key"),
    (re.compile(r"\b(?:sk-(?:proj-|ant-)?|gsk_)[A-Za-z0-9_\-]{20,}\b"), "API key"),
    (re.compile(r"\beyJ[A-Za-z0-9_\-]{10,}\.eyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}\b"), "JWT"),
    (re.compile(r"\b(?:hf_[A-Za-z0-9]{20,}|pypi-[A-Za-z0-9_\-]{20,})\b"), "API token"),
    (re.compile(r"(?i)\b(?:postgres(?:ql)?|mysql|mongodb(?:\+srv)?|redis|rediss|amqp)://[^/\s:@]+:[^/\s@]+@"), "database credentials"),
    (re.compile(r"(?i)\bAuthorization:\s*Bearer\s+[A-Za-z0-9._\-]{20,}"), "bearer token"),
]


def mask(text: str) -> str:
    for pattern, kind in PATTERNS:
        text = pattern.sub(f"[secret hidden: {kind}]", text)
    return text


def has_secret(text: str) -> bool:
    return any(p.search(text) for p, _ in PATTERNS)
