"""@-mentioned project files and folders: read through the API tool gate, capped, and fenced as data.

A file mention is read with fs.read (subject to PathGuard, secret-file filtering, and the 64 KB cap).
A folder mention gives a listing via fs.list only, never expanding every file inside.
"""

from __future__ import annotations

from typing import TYPE_CHECKING, Any

from ..tools import as_data

if TYPE_CHECKING:
    from .context import AgentContext


def resolve_mentions(
    ctx: "AgentContext",
    agent: str,
    mentions: list[dict[str, Any]] | None,
    *,
    subagent: str | None = None,
) -> str | None:
    """Resolve mentioned files (fs.read) and folders (fs.list) as fenced data blocks."""
    if not mentions:
        return None
    parts: list[str] = []
    for m in mentions:
        path = str(m.get("path", "")).strip()
        kind = m.get("kind", "file")
        if not path:
            continue
        ctx.check()
        if kind == "folder":
            r = ctx.tools.fs_list(agent, path, subagent=subagent)
            if r.ok:
                entries = r.result.get("entries", [])
                body = "\n".join(f"{e['name']}{'/' if e.get('type') == 'dir' else ''}" for e in entries) or "(empty folder)"
                parts.append(as_data(f"mention folder:{path}", body, ctx.nonce))
            else:
                parts.append(as_data(f"mention folder:{path}", f"refused ({r.code}): {r.message}", ctx.nonce))
        else:
            r = ctx.tools.fs_read(agent, path, subagent=subagent)
            if r.ok:
                parts.append(as_data(f"mention file:{path}", str(r.result.get("text", "")), ctx.nonce))
            else:
                parts.append(as_data(f"mention file:{path}", f"refused ({r.code}): {r.message}", ctx.nonce))
    return "\n".join(parts) if parts else None
