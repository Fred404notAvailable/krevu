"""Step 1: the model client. No test here reaches the network: DeepSeekClient gets a fake transport."""

from __future__ import annotations

import datetime as dt
import json

import pytest

from krevu_worker.model import (ClientError, DeepSeekClient, ModelTimeout, RateLimited, RetryingClient,
                                ScriptedModelClient, ServerError, count_tokens, image_part, load_config, make_client)
from krevu_worker.model.config import RetryPolicy
from krevu_worker.model.deepseek import urllib_transport

KEY = "sk-unit-test-1f2e3d"
CONFIG = load_config()


class FakeTransport:
    def __init__(self, *answers):
        self.answers = list(answers)
        self.requests: list[dict] = []

    def __call__(self, url, headers, body, timeout):
        self.requests.append({"url": url, "headers": headers, "body": json.loads(body), "timeout": timeout})
        a = self.answers.pop(0) if len(self.answers) > 1 else self.answers[0]
        if isinstance(a, Exception):
            raise a
        status, payload = a
        return status, {"Retry-After": "2"} if status == 429 else {}, json.dumps(payload).encode()


OK = (200, {"model": "deepseek-flash", "choices": [{"message": {"content": '{"ok": true}', "reasoning_content": "hm"},
                                                     "finish_reason": "stop"}],
            "usage": {"prompt_tokens": 100, "prompt_cache_hit_tokens": 40, "prompt_cache_miss_tokens": 60,
                      "completion_tokens": 20, "completion_tokens_details": {"reasoning_tokens": 12}}})


def test_the_config_comes_from_the_file_not_the_code():
    assert CONFIG.model == "deepseek-flash" and CONFIG.base_url == "https://api.deepseek.com"
    assert CONFIG.agent("architect").thinking and not CONFIG.agent("prompt_optimizer").thinking
    assert CONFIG.agent("prompt_optimizer").max_tokens <= 2000 and CONFIG.agent("architect").max_tokens <= 8000


def test_peak_and_off_peak_rates():
    monday_2am = dt.datetime(2026, 11, 30, 2, 30, tzinfo=dt.timezone.utc)
    monday_5am = monday_2am.replace(hour=5)
    saturday_2am = dt.datetime(2026, 12, 5, 2, 30, tzinfo=dt.timezone.utc)
    assert CONFIG.is_peak(monday_2am) and not CONFIG.is_peak(monday_5am) and not CONFIG.is_peak(saturday_2am)
    assert CONFIG.rates(monday_2am).output == pytest.approx(2 * CONFIG.rates(monday_5am).output)


def test_cost_and_worst_case():
    from krevu_worker.model import Usage
    at = dt.datetime(2026, 11, 30, 2, 0, tzinfo=dt.timezone.utc)   # peak
    r = CONFIG.rates(at)
    u = Usage(input_tokens=1000, cached_input_tokens=400, output_tokens=200, reasoning_tokens=50)
    assert CONFIG.cost(u, at) == pytest.approx(400 * r.input_cache_hit + 600 * r.input_cache_miss + 200 * r.output)
    assert CONFIG.worst_case(1000, 800, at) == pytest.approx(1000 * r.input_cache_miss + 800 * r.output)
    assert CONFIG.worst_case(1000, 800, at) >= CONFIG.cost(u, at)


def test_deepseek_request_shape_and_answer():
    t = FakeTransport(OK)
    c = DeepSeekClient(CONFIG, KEY, transport=t, debug_file="")
    out = c.complete([{"role": "user", "content": [{"type": "text", "text": "hi"}, image_part(b"\x89PNG")]}],
                     tools=[{"type": "function", "function": {"name": "f", "parameters": {"type": "object"}}}],
                     response_format={"type": "json_object"}, max_tokens=300, thinking=True, reasoning_effort="high",
                     agent="architect", step="plan")
    req = t.requests[0]
    assert req["url"] == "https://api.deepseek.com/chat/completions"
    assert req["headers"]["Authorization"] == f"Bearer {KEY}"
    # A named User-Agent: some gateways block Python's default outright (AICredits: 403, Cloudflare 1010).
    assert req["headers"]["User-Agent"] == "Krevu-worker/1"
    assert req["timeout"] == CONFIG.timeout
    b = req["body"]
    assert b["model"] == "deepseek-flash" and b["max_tokens"] == 300 and b["stream"] is False
    assert b["thinking"] == {"type": "enabled"} and b["reasoning_effort"] == "high"
    assert b["response_format"] == {"type": "json_object"} and b["tools"][0]["function"]["name"] == "f"
    assert b["messages"][0]["content"][1]["image_url"]["url"].startswith("data:image/png;base64,")
    assert out.text == '{"ok": true}' and out.model == "deepseek-flash" and out.reasoning == "hm"
    assert (out.usage.input_tokens, out.usage.cached_input_tokens, out.usage.output_tokens, out.usage.reasoning_tokens) == (100, 40, 20, 12)
    assert KEY not in repr(c)


def test_thinking_off_is_sent_explicitly():
    t = FakeTransport(OK)
    DeepSeekClient(CONFIG, KEY, transport=t, debug_file="").complete([{"role": "user", "content": "x"}], max_tokens=10)
    assert t.requests[0]["body"]["thinking"] == {"type": "disabled"} and "reasoning_effort" not in t.requests[0]["body"]


def test_tool_calls_are_returned_untrusted():
    t = FakeTransport((200, {"choices": [{"message": {"content": None, "tool_calls": [
        {"id": "c1", "type": "function", "function": {"name": "fs.read", "arguments": '{"path": "a"}'}}]}}], "usage": {}}))
    out = DeepSeekClient(CONFIG, KEY, transport=t, debug_file="").complete([{"role": "user", "content": "x"}], max_tokens=10)
    assert out.text == "" and out.tool_calls[0].name == "fs.read" and out.tool_calls[0].arguments == '{"path": "a"}'


@pytest.mark.parametrize("status,error", [(429, RateLimited), (500, ServerError), (503, ServerError), (401, ClientError), (400, ClientError)])
def test_error_statuses(status, error):
    t = FakeTransport((status, {"error": {"message": f"bad key {KEY}"}}))
    with pytest.raises(error) as e:
        DeepSeekClient(CONFIG, KEY, transport=t, debug_file="").complete([{"role": "user", "content": "x"}], max_tokens=10)
    assert KEY not in str(e.value)   # the provider's message is not passed on
    if status == 429:
        assert e.value.retry_after == 2


def test_a_real_timeout_is_a_model_timeout():
    import http.server
    import threading

    class Slow(http.server.BaseHTTPRequestHandler):
        def do_POST(self):
            threading.Event().wait(2)

        def log_message(self, *a):
            pass

    server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Slow)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    try:
        with pytest.raises(ModelTimeout):
            urllib_transport(f"http://127.0.0.1:{server.server_address[1]}/chat/completions", {}, b"{}", 0.2)
    finally:
        server.shutdown()


def test_the_debug_file_is_off_by_default_and_never_holds_the_key(tmp_path, monkeypatch):
    monkeypatch.delenv("KREVU_MODEL_DEBUG_FILE", raising=False)
    c = DeepSeekClient(CONFIG, KEY, transport=FakeTransport(OK))
    assert c.debug_file is None
    path = tmp_path / "debug.jsonl"
    c = DeepSeekClient(CONFIG, KEY, transport=FakeTransport(OK), debug_file=str(path))
    c.complete([{"role": "user", "content": "the prompt"}], max_tokens=10, agent="architect", step="plan")
    text = path.read_text(encoding="utf-8")
    assert "the prompt" in text and KEY not in text


def test_retries_429_and_timeouts_with_backoff_then_gives_up():
    waits = []
    s = ScriptedModelClient({"a/s": [{"fail": "429"}, {"fail": "timeout"}, {"json": {"ok": 1}}]}, use_default=False)
    c = RetryingClient(s, RetryPolicy(4, 1.0, 20.0), sleep=waits.append, jitter=lambda: 0.0)
    assert c.complete([{"role": "user", "content": "x"}], max_tokens=10, agent="a", step="s").text == '{"ok": 1}'
    assert waits == [1.0, 2.0]

    waits.clear()
    s = ScriptedModelClient({"a/s": [{"fail": "500"}]}, use_default=False)
    with pytest.raises(ServerError):
        RetryingClient(s, RetryPolicy(3, 1.0, 1.5), sleep=waits.append, jitter=lambda: 0.0).complete(
            [{"role": "user", "content": "x"}], max_tokens=10, agent="a", step="s")
    assert waits == [1.0, 1.5] and len(s.calls) == 3     # capped delay, capped attempts


def test_retry_after_is_honoured_but_capped():
    waits = []
    s = ScriptedModelClient({"a/s": [{"fail": "429", "retryAfter": 99}, {"text": "ok"}]}, use_default=False)
    RetryingClient(s, RetryPolicy(4, 1.0, 20.0), sleep=waits.append).complete([], max_tokens=1, agent="a", step="s")
    assert waits == [20.0]


def test_client_errors_and_refusals_are_not_retried():
    t = FakeTransport((401, {}))
    c = RetryingClient(DeepSeekClient(CONFIG, KEY, transport=t, debug_file=""), RetryPolicy(4, 1, 2), sleep=lambda s: None)
    with pytest.raises(ClientError):
        c.complete([{"role": "user", "content": "x"}], max_tokens=10)
    assert len(t.requests) == 1
    s = ScriptedModelClient({"a/s": [{"fail": "refusal"}]}, use_default=False)
    out = RetryingClient(s, RetryPolicy(4, 1, 2), sleep=lambda s: None).complete([], max_tokens=5, agent="a", step="s")
    assert out.finish_reason == "content_filter" and len(s.calls) == 1


def test_scripted_answers_by_agent_and_step_and_injects_failures():
    s = ScriptedModelClient({"x/y": [{"fail": "malformed_json"}, {"fail": "empty"}, {"text": "last"}]})
    texts = [s.complete([], max_tokens=50, agent="x", step="y").text for _ in range(4)]
    with pytest.raises(json.JSONDecodeError):
        json.loads(texts[0])
    assert texts[1:] == ["", "last", "last"]   # the last answer repeats
    assert json.loads(s.complete([], max_tokens=50, agent="prompt_optimizer", step="select").text)["skills"][0]["name"] == "api-design-principles"
    with pytest.raises(KeyError):
        s.complete([], max_tokens=5, agent="nobody", step="nothing")
    assert [c["step"] for c in s.calls][:2] == ["y", "y"]


def test_scripted_usage_is_scripted_or_estimated():
    s = ScriptedModelClient({"a/s": [{"text": "x" * 30, "usage": {"input": 7, "cached": 2, "output": 5, "reasoning": 1}}, {"text": "y" * 30}]})
    u = s.complete([], max_tokens=50, agent="a", step="s").usage
    assert (u.input_tokens, u.cached_input_tokens, u.output_tokens, u.reasoning_tokens) == (7, 2, 5, 1)
    u = s.complete([{"role": "user", "content": "z" * 300}], max_tokens=50, agent="a", step="s").usage
    assert u.input_tokens == count_tokens([{"role": "user", "content": "z" * 300}]) and u.output_tokens == count_tokens([{"content": "y" * 30}])


def test_make_client_picks_by_setting(monkeypatch):
    monkeypatch.delenv("KREVU_MODEL", raising=False)
    monkeypatch.delenv("KREVU_MODEL_CONFIG", raising=False)
    assert isinstance(make_client().inner, ScriptedModelClient)
    monkeypatch.setenv("KREVU_MODEL", "deepseek")
    monkeypatch.setenv("KREVU_DEEPSEEK_API_KEY", KEY)
    assert isinstance(make_client().inner, DeepSeekClient)
    monkeypatch.setenv("KREVU_MODEL", "groq")
    monkeypatch.setenv("KREVU_GROQ_API_KEY", "gsk_unit_test_1234567890abcdef")
    groq_client = make_client().inner
    assert isinstance(groq_client, DeepSeekClient)
    assert groq_client.config.provider == "Groq"
    assert groq_client.config.base_url == "https://api.groq.com/openai/v1"
    assert groq_client.config.thinking_param == "none"
    monkeypatch.setenv("KREVU_MODEL", "gpt")
    with pytest.raises(ValueError):
        make_client()


def test_groq_request_omits_thinking_and_reads_prompt_tokens_details():
    from krevu_worker.model.config import DEFAULT_GROQ_PATH
    groq_cfg = load_config(DEFAULT_GROQ_PATH)
    payload = (200, {
        "model": groq_cfg.model,
        "choices": [{"message": {"content": '{"ok": true}'}, "finish_reason": "stop"}],
        "usage": {"prompt_tokens": 80, "prompt_tokens_details": {"cached_tokens": 25}, "completion_tokens": 15},
    })
    t = FakeTransport(payload)
    out = DeepSeekClient(groq_cfg, "gsk_unit_test_1234567890abcdef", transport=t, debug_file="").complete(
        [{"role": "user", "content": "hi"}], max_tokens=200, thinking=True, reasoning_effort="high"
    )
    req = t.requests[0]
    assert req["url"] == "https://api.groq.com/openai/v1/chat/completions"
    assert "thinking" not in req["body"] and "reasoning_effort" not in req["body"]
    assert out.usage.input_tokens == 80 and out.usage.cached_input_tokens == 25 and out.usage.output_tokens == 15


def test_token_estimate_overestimates_plain_text():
    text = "The Architect reads the project and proposes a plan. " * 20
    assert count_tokens([{"role": "user", "content": text}]) >= len(text) / 4


def test_deepseek_clamps_non_thinking_max_tokens_and_recovers_from_400():
    t = FakeTransport(
        (400, {"error": {"code": "invalid_request_error", "param": "max_tokens", "message": "Invalid max_tokens range"}}),
        OK,
    )
    out = DeepSeekClient(CONFIG, KEY, transport=t, debug_file="").complete(
        [{"role": "user", "content": "hi"}], max_tokens=16000, thinking=False
    )
    assert out.text == '{"ok": true}'
    assert t.requests[0]["body"]["max_tokens"] == 8192
    assert t.requests[1]["body"]["max_tokens"] == 4096


def test_deepseek_sanitizes_tool_history_and_strips_unsupported_reasoning():
    from krevu_worker.model.config import DEFAULT_GROQ_PATH
    groq_cfg = load_config(DEFAULT_GROQ_PATH)
    t_groq = FakeTransport(OK)
    msgs = [
        {"role": "user", "content": "write api"},
        {"role": "assistant", "content": "", "reasoning_content": "secret thinking",
         "tool_calls": [{"id": "", "type": "function", "function": {"name": "fs_write", "arguments": "{broken"}}]},
    ]
    DeepSeekClient(groq_cfg, KEY, transport=t_groq, debug_file="").complete(msgs, max_tokens=200)
    sent = t_groq.requests[0]["body"]["messages"][1]
    assert "reasoning_content" not in sent
    assert sent["tool_calls"][0]["id"].startswith("call_")
    assert sent["tool_calls"][0]["function"]["arguments"] == "{}"

    # DeepSeek config keeps reasoning_content normally, and strips + retries if a gateway rejects it with 400
    t_ds = FakeTransport(
        (400, {"error": {"code": "invalid_request_error", "message": "Unknown field reasoning_content"}}),
        OK,
    )
    DeepSeekClient(CONFIG, KEY, transport=t_ds, debug_file="").complete(msgs, max_tokens=200)
    assert "reasoning_content" in t_ds.requests[0]["body"]["messages"][1]
    assert "reasoning_content" not in t_ds.requests[1]["body"]["messages"][1]


def test_unrecoverable_400_surfaces_safe_code_only():
    t = FakeTransport((400, {"error": {"code": "invalid_api_key", "type": "invalid_request_error", "message": f"leaked {KEY}"}}))
    with pytest.raises(ClientError) as exc:
        DeepSeekClient(CONFIG, KEY, transport=t, debug_file="").complete([{"role": "user", "content": "x"}], max_tokens=100)
    assert "invalid_api_key" in str(exc.value)
    assert KEY not in str(exc.value)


def test_output_parse_failed_retries_with_deterministic_settings_and_succeeds():
    from krevu_worker.model.config import DEFAULT_GROQ_PATH
    groq_cfg = load_config(DEFAULT_GROQ_PATH)
    parse_err = (400, {"error": {"code": "output_parse_failed", "type": "invalid_request_error", "message": "Harmony parse failed"}})
    t = FakeTransport(parse_err, parse_err, OK)
    out = DeepSeekClient(groq_cfg, KEY, transport=t, debug_file="").complete(
        [{"role": "user", "content": "write student.ts"}],
        tools=[{"type": "function", "function": {"name": "fs_write", "parameters": {"type": "object"}}}],
        max_tokens=4000,
    )
    assert out.text == '{"ok": true}'
    assert t.requests[0]["body"]["temperature"] == 0.2
    assert t.requests[1]["body"]["temperature"] == 0.0
    assert t.requests[1]["body"]["parallel_tool_calls"] is False
    assert len(t.requests[2]["body"]["messages"]) == 2
