"""Tests for backend orchestration upgrades (wave handoffs and rate-limit model fallback)."""

from __future__ import annotations

import json

from krevu_worker.agents import developer
from krevu_worker.agents.context import AgentContext
from krevu_worker.model.base import ClientError, Completion, RateLimited, Usage
from krevu_worker.model.config import load as load_config
from krevu_worker.model.retry import FallbackModelClient
from krevu_worker.model.scripted import ScriptedModelClient


class _DummyTools:
    def call(self, *_args, **_kwargs):
        raise AssertionError("not used")


def test_developer_brief_includes_relevant_wave_handoffs():
    ctx = AgentContext(
        run_id="r_test",
        emit=lambda _t, _p: None,
        client=ScriptedModelClient({}),
        config=load_config(),
        tracker=type("T", (), {"cap": 2.0})(),
        tools=_DummyTools(),
        nonce="n123",
        check=lambda: None,
    )
    task = {
        "id": "ui",
        "title": "Build destination UI",
        "description": "Connect UI to API routes",
        "subagent": "frontend",
        "filesAllowed": ["index.html", "app.js"],
        "dependsOn": ["routes"],
        "acceptance": ["Page fetches /api/places"],
    }
    handoffs = [
        {"taskId": "db", "subagent": "db", "summary": "Created places table.", "files": ["src/db.ts"]},
        {"taskId": "routes", "subagent": "api_backend", "summary": "Added GET /api/places route.", "files": ["src/routes.ts"]},
    ]
    msgs = developer.brief(ctx, task, "(none)", "demo", handoffs=handoffs)
    content = msgs[1]["content"]
    assert "Completed earlier tasks in this run" in content
    assert "routes (API developer) -> files: src/routes.ts | Added GET /api/places route." in content


def test_fallback_model_client_switches_on_rate_limit_only():
    calls: list[str] = []

    class PrimaryRateLimited:
        def complete(self, *_args, **_kwargs):
            calls.append("primary")
            raise RateLimited("429 too many requests", status=429)

    class SecondaryOk:
        def complete(self, *_args, **_kwargs):
            calls.append("secondary")
            return Completion(text=json.dumps({"ok": True}), usage=Usage(10, 0, 5), model="backup")

    fallback_events: list[str] = []
    client = FallbackModelClient(
        PrimaryRateLimited(),
        SecondaryOk(),
        on_fallback=lambda e: fallback_events.append(e.kind),
    )
    out = client.complete([{"role": "user", "content": "hi"}], max_tokens=100)
    assert out.model == "backup"
    assert calls == ["primary", "secondary"]
    assert fallback_events == ["rate_limited"]

    class PrimaryBadKey:
        def complete(self, *_args, **_kwargs):
            raise ClientError("401 bad key", status=401)

    bad_client = FallbackModelClient(PrimaryBadKey(), SecondaryOk())
    try:
        bad_client.complete([{"role": "user", "content": "hi"}], max_tokens=100)
        raise AssertionError("Expected ClientError to propagate without fallback")
    except ClientError:
        pass
