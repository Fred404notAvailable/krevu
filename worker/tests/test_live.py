r"""The optional live test (Step 8): three fixed prompts through the real Prompt Optimizer and
Architect on the real model, up to Gate 1. Each plan must validate; tokens and cost are printed.

Never part of test-all (pytest.ini leaves out -m live). Skips itself when
KREVU_DEEPSEEK_API_KEY is not set. Run it with scripts\live-test.ps1.
The project and the vault are the in-memory ones from graph_harness: nothing on disk is read.
"""

from __future__ import annotations

import os

import pytest

from graph_harness import FakeTools, Harness
from krevu_worker.agents.architect import validate_plan
from krevu_worker.model import DeepSeekClient, RetryingClient, load_config

pytestmark = [
    pytest.mark.live,
    pytest.mark.skipif(not os.environ.get("KREVU_DEEPSEEK_API_KEY"), reason="KREVU_DEEPSEEK_API_KEY is not set"),
]

PROMPTS = {
    "todo-api": ("Build a REST API for a to-do list: create, list, complete and delete items, stored in SQLite.",
                 {"package.json": '{\n  "name": "todo-api",\n  "dependencies": { "express": "^5.0.0" }\n}\n', "README.md": "# todo-api\n"}),
    "landing-page": ("Build a landing page for a coffee shop with a hero, a menu section and a contact form.",
                     {"package.json": '{\n  "name": "coffee-site",\n  "dependencies": { "react": "^19.0.0", "vite": "^7.0.0" }\n}\n', "index.html": "<!doctype html>\n<div id=\"root\"></div>\n"}),
    "cli-tool": ("Build a command-line tool that renames photos by the date they were taken.",
                 {"pyproject.toml": '[project]\nname = "photo-rename"\nversion = "0.1.0"\n', "README.md": "# photo-rename\n"}),
}


@pytest.mark.parametrize("name", list(PROMPTS))
def test_a_real_run_up_to_gate_1(tmp_path, name, capsys):
    prompt, files = PROMPTS[name]
    config = load_config()
    h = Harness(tmp_path, cap=1.0, tools=FakeTools(project=files))
    h.client = RetryingClient(DeepSeekClient(config, os.environ["KREVU_DEEPSEEK_API_KEY"]), config.retry)
    h.run = h.new_run()
    h.start(prompt)
    h.wait(lambda ev: ev[-1]["type"] in ("gate.opened", "run.failed", "run.stopped"), timeout=600)
    last = h.events[-1]
    assert last["type"] == "gate.opened", last["payload"]
    import json
    plan = next(e for e in h.events if e["type"] == "plan.proposed")["payload"]["plan"]
    assert validate_plan(json.dumps(plan))[1] == []
    skills = next(e for e in h.events if e["type"] == "skills.selected")["payload"]["skills"]
    assert len(skills) <= 3
    cost = [e for e in h.events if e["type"] == "cost.updated"][-1]["payload"]
    h.run.stop()
    with capsys.disabled():
        print(f"\n[{name}] {len(plan['tasks'])} tasks, {len(skills)} skills, {cost['tokens']:,} tokens, ${cost['cost']:.4f}")
