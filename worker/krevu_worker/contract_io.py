"""Hand-written, not generated: how every Krevu message is read and written in Python.

    read("run-event", text)  -> a checked RunEvent model, or ValueError
    write(model)             -> the message as a JSON-ready dict

Reading is strict: no type coercion ("0.12" is not a number), unknown fields
are errors, and every plan the message carries must keep the plan rules
(krevu_worker.plan_rules), which JSON Schema cannot express.
"""

from __future__ import annotations

import json
from typing import Any

from pydantic import BaseModel, RootModel, ValidationError

from .contracts import api_schema
from .contracts.attachment_schema import Attachment
from .contracts.chat_schema import Chat
from .contracts.command_schema import WorkerCommand
from .contracts.plan_schema import Plan
from .contracts.project_schema import Project
from .contracts.run_event_schema import RunEvent
from .contracts.run_summary_schema import RunSummary
from .contracts.settings_schema import Settings
from .contracts.tool_schema import ToolMessage
from .plan_rules import plan_problems

#: Message kinds (the folder names in contracts/fixtures) and their root types.
ROOTS: dict[str, type[BaseModel]] = {
    "run-event": RunEvent,
    "command": WorkerCommand,
    "tool": ToolMessage,
    "plan": Plan,
    "run-summary": RunSummary,
    "project": Project,
    "attachment": Attachment,
    "chat": Chat,
    "settings": Settings,
}
# API bodies: "api.<Body>" -> api_schema.<Body>.
ROOTS.update({f"api.{name}": getattr(api_schema, name) for name in (
    "ApiError", "HealthReport", "ProjectList", "OpenProjectRequest", "ProjectFileList", "ChatList", "CreateChatRequest",
    "AppendMessageRequest", "StartRunRequest", "RunList", "ResolveGateRequest", "SequencedEvent", "EventList", "EventAck",
    "AgentModelsPatch", "SettingsPatch", "StoreModelKeyRequest", "ChatPatch", "TestModelKeyRequest", "TestModelKeyResult", "RaiseCapRequest", "RetryWithHintRequest",
    "RunTrace", "TraceTotals", "TraceAgent", "TraceSubagent", "TraceMcpTool", "TraceSpan", "TraceTool", "AuditExport", "AuditEntry",
    "ProjectNotes", "SaveProjectNotesRequest", "DraftProjectNotesResponse",
    "ProjectMentionEntry", "ProjectMentionList", "TraceAttachment",
    "TaskTemplate", "TaskTemplateList", "SaveTaskTemplateRequest",
    "ApprovalRule", "ApprovalRuleList", "SaveApprovalRuleRequest")})


def _plans(node: Any) -> list[Plan]:
    if isinstance(node, Plan):
        return [node]
    if isinstance(node, RootModel):
        return _plans(node.root)
    if isinstance(node, BaseModel):
        return [p for name in type(node).model_fields for p in _plans(getattr(node, name))]
    if isinstance(node, (list, tuple)):
        return [p for item in node for p in _plans(item)]
    return []


#: API bodies whose schema says minProperties: 1.
NEEDS_A_FIELD = {"api.ChatPatch"}


def read(kind: str, text: str | bytes | dict) -> BaseModel:
    """Read and check one message of the given kind. Raises ValueError when it breaks the contract."""
    raw = text if isinstance(text, (str, bytes)) else json.dumps(text)
    try:
        model = ROOTS[kind].model_validate_json(raw, strict=True)
    except ValidationError as e:
        raise ValueError(str(e)) from None
    problems = [p for plan in _plans(model) for p in plan_problems(plan)]
    # minProperties: 1 (the generated model does not check it).
    if kind in NEEDS_A_FIELD and not model.model_fields_set:
        problems.append(f"{kind[4:]} needs at least one field")
    if problems:
        raise ValueError("; ".join(problems))
    return model


def write(model: BaseModel) -> Any:
    """The message as plain JSON data: only the fields it was given, nothing added."""
    return model.model_dump(mode="json", by_alias=True, exclude_unset=True)
