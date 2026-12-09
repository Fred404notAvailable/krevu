"""Phase 8 Step 2 tests: @ file and folder mentions in the worker."""

from __future__ import annotations

from graph_harness import FakeTools, Harness, PROJECT
from krevu_worker.agents.context import AgentContext
from krevu_worker.agents.mentions import resolve_mentions
from krevu_worker.cost import CostTracker
from krevu_worker.model import ScriptedModelClient, load_config
from krevu_worker.tools import ToolGate


def test_folder_mention_gives_listing_only_and_file_mention_uses_fs_read():
    proj = dict(PROJECT)
    proj["src/extra.ts"] = "export const EXTRA = 'MUST_NOT_BE_READ_FOR_FOLDER_MENTION';\n"
    tools_backend = FakeTools(proj)
    gate = ToolGate(tools_backend, "run_mentions")
    cfg = load_config()
    ctx = AgentContext(run_id="run_mentions", emit=lambda _t, _p: None, client=ScriptedModelClient(),
                       config=cfg, tracker=CostTracker(cfg, 2.0, lambda _t, _p: None),
                       tools=gate, nonce="mnonce1")

    text = resolve_mentions(ctx, "architect", [
        {"path": "src", "kind": "folder"},
        {"path": "README.md", "kind": "file"},
    ])
    assert text is not None
    assert '<<<KREVU_DATA mnonce1 source="mention folder:src">>>' in text
    assert "server.ts" in text and "extra.ts" in text
    # Folder mention must NOT read every file inside the folder.
    assert "MUST_NOT_BE_READ_FOR_FOLDER_MENTION" not in text
    assert '<<<KREVU_DATA mnonce1 source="mention file:README.md">>>' in text
    assert [r["tool"] for r in tools_backend.requests] == ["fs.list", "fs.read"]


def test_mentions_flow_into_prompt_optimizer_architect_and_developer(tmp_path):
    h = Harness(tmp_path)
    prompt = "Update @src/server.ts and @src"
    h._emit({"contractVersion": 1, "type": "run.started", "runId": h.run_id, "at": "2026-12-06T00:00:00.000Z",
             "payload": {"chatId": "chat_1", "projectId": "prj_1", "prompt": prompt}})
    h.run.start({
        "contractVersion": 1, "type": "start_run", "runId": h.run_id, "prompt": prompt,
        "attachments": [],
        "mentions": [
            {"path": "src/server.ts", "kind": "file", "sha256": "abc123"},
            {"path": "src", "kind": "folder"},
        ],
        "project": {"projectId": "prj_1"}, "settings": {"costCap": h.cap},
    })
    assert h.answer("approve")
    h.gate(2)

    for agent in ("prompt_optimizer", "architect", "developer"):
        call = h.model_calls(agent)[0]
        user_text = call["messages"][1]["content"]
        assert f'<<<KREVU_DATA {h.run.nonce} source="mention file:src/server.ts">>>' in user_text
        assert f'<<<KREVU_DATA {h.run.nonce} source="mention folder:src">>>' in user_text
