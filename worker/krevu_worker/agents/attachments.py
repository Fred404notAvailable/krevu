"""Prompt attachments: read extracted text or images through the API tool gate, fenced as data.

- Extracted text files live in the run's file store (files.text) and are wrapped as data.
- Images go to the model as OpenAI image_url parts ONLY when config.images is True; otherwise
  the agent gets the honest notice ("an image is attached but this model cannot view it") and
  no image bytes or invented description.
"""

from __future__ import annotations

from typing import TYPE_CHECKING, Any

from ..tools import as_data

if TYPE_CHECKING:
    from .context import AgentContext

MAX_ATTACHMENT_CHARS = 12_000
MAX_TOTAL_CHARS = 24_000
CANNOT_VIEW_IMAGE = "an image is attached but this model cannot view it"


def resolve_attachments(
    ctx: "AgentContext",
    agent: str,
    attachments: list[dict[str, Any]] | None,
    *,
    subagent: str | None = None,
) -> tuple[str | None, list[dict[str, Any]]]:
    """Resolve run attachments into (fenced_text_block, image_parts)."""
    if not attachments:
        return None, []

    blocks: list[str] = []
    image_parts: list[dict[str, Any]] = []
    remaining = MAX_TOTAL_CHARS

    for att in attachments:
        name = str(att.get("name", "attachment"))
        media_type = str(att.get("mediaType", "application/octet-stream"))
        size_bytes = int(att.get("sizeBytes", 0))
        status = att.get("extractionStatus")
        file_id = att.get("extractedFileId")
        error = att.get("error")

        ctx.check()
        if status == "extracted" and file_id:
            r = ctx.tools.call(agent, "files.text", {"fileId": file_id}, subagent=subagent)
            if r.ok:
                raw = str(r.result.get("text", ""))
                limit = min(MAX_ATTACHMENT_CHARS, max(0, remaining))
                if len(raw) > limit:
                    raw = raw[:limit].rstrip() + "\n[... attachment truncated]"
                remaining = max(0, remaining - len(raw))
                blocks.append(as_data(f"attachment:{name}", raw, ctx.nonce))
            else:
                blocks.append(as_data(f"attachment:{name}", f"Attachment could not be read: {r.message}", ctx.nonce))
        elif status == "image":
            if getattr(ctx.config, "images", False) and file_id:
                r = ctx.tools.call(agent, "files.image", {"fileId": file_id}, subagent=subagent)
                if r.ok and r.result.get("base64"):
                    mime = str(r.result.get("mimeType") or media_type or "image/png")
                    image_parts.append({"type": "image_url", "image_url": {"url": f"data:{mime};base64,{r.result['base64']}"}})
                    blocks.append(as_data(f"attachment:{name}", f"Image attachment ({mime}, {size_bytes} bytes) included.", ctx.nonce))
                else:
                    blocks.append(as_data(f"attachment:{name}", CANNOT_VIEW_IMAGE, ctx.nonce))
            else:
                blocks.append(as_data(f"attachment:{name}", CANNOT_VIEW_IMAGE, ctx.nonce))
        elif status == "failed":
            blocks.append(as_data(f"attachment:{name}", f"Attachment could not be read: {error or 'extraction failed'}", ctx.nonce))
        else:
            blocks.append(as_data(f"attachment:{name}", f"Attachment ({media_type}, {size_bytes} bytes).", ctx.nonce))

    return ("\n".join(blocks) if blocks else None), image_parts


def with_images(user_text: str, image_parts: list[dict[str, Any]] | None) -> str | list[dict[str, Any]]:
    """Return plain string when there are no image parts, or multimodal content array when present."""
    if not image_parts:
        return user_text
    return [{"type": "text", "text": user_text}, *image_parts]
