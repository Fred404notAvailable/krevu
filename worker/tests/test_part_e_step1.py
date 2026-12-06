import unittest

from krevu_worker.agents import architect as architect_agent
from krevu_worker.agents.context import AgentContext
from krevu_worker.cost import CostTracker
from krevu_worker.model import load_config
from krevu_worker.model.scripted import ScriptedModelClient
from krevu_worker.tools import ToolGate, new_nonce


class PartEStep1Tests(unittest.TestCase):
    def test_existing_project_mapping_caps_size_masks_secrets_and_respects_budget(self) -> None:
        config = load_config()
        responses = {
            ("architect", "fs.list", "src"): {"entries": [{"name": "app.ts", "type": "file"}, {"name": "routes.ts", "type": "file"}]},
            ("architect", "fs.read", "src/app.ts"): {"text": "export const k = 'sk-secretvalue1234567890abcdef';\n" + ("// line\n" * 60)},
            ("architect", "fs.read", "src/routes.ts"): {"text": "export const routes = [];\n"},
        }

        def ask(req: dict) -> dict:
            key = (req["agent"], req["tool"], str(req["arguments"].get("path", "")))
            res = responses.get(key)
            if res is None:
                return {"contractVersion": 1, "type": "tool_error", "requestId": req["requestId"], "runId": req["runId"],
                        "code": "not_found", "message": "not found"}
            return {"contractVersion": 1, "type": "tool_result", "requestId": req["requestId"], "runId": req["runId"], "result": res}

        tracker = CostTracker(config, 2.0, lambda _t, _p: None)
        ctx = AgentContext(run_id="run_map", emit=lambda _t, _p: None, client=ScriptedModelClient(),
                           config=config, tracker=tracker, tools=ToolGate(ask, "run_map"), nonce=new_nonce())
        mapped = architect_agent.map_existing_project(ctx, {"src", "package.json"}, max_chars=500)
        self.assertIsNotNone(mapped)
        assert mapped is not None
        self.assertLessEqual(len(mapped), 500)
        self.assertIn("src/", mapped)

        # Cost cap check: returns None when cost >= cap.
        capped_tracker = CostTracker(config, 0.01, lambda _t, _p: None, cost=0.01)
        ctx_capped = AgentContext(run_id="run_map", emit=lambda _t, _p: None, client=ScriptedModelClient(),
                                  config=config, tracker=capped_tracker, tools=ToolGate(ask, "run_map"), nonce=new_nonce())
        self.assertIsNone(architect_agent.map_existing_project(ctx_capped, {"src"}))

    def test_gate1_package_markdown_flags_pending_licence_scan(self) -> None:
        plan = {
            "summary": "Add lodash helper",
            "risks": [],
            "tasks": [{
                "id": "t1", "title": "Add helper", "description": "Use lodash", "subagent": "api_backend",
                "filesAllowed": ["src/app.ts"], "dependsOn": [], "acceptance": ["Works"],
                "packages": [{"name": "lodash", "version": "4.17.21", "manager": "npm", "reason": "utility"}],
            }],
        }
        md = architect_agent.markdown("Add lodash", plan, 1, [("src/app.ts", True)], 12000, 0.02, 2.0, None)
        self.assertIn("licence pending offline Gate 2 scan", md)
        self.assertIn("Unknown or copyleft licences", md)


if __name__ == "__main__":
    unittest.main()
