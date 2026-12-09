"""The worker's link to the API (docs/architecture.md).

Both sides speak HTTP on 127.0.0.1 with the per-launch token from the API:

    worker  GET  /health      -> 200 when ready
    worker  POST /commands    <- WorkerCommand from the API; 202, acted on in the background
    API     POST /internal/events  <- each RunEvent; answers EventAck {seq}
    API     POST /internal/tool    <- ToolRequest; answers ToolResponse (blocking)

Nothing here logs the token.
"""

from __future__ import annotations

import hmac
import json
import sys
import threading
import urllib.error
import urllib.request
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from typing import Callable

from . import contract_io


class ApiClient:
    def __init__(self, base_url: str, token: str, timeout: float = 30):
        self.base = base_url.rstrip("/")
        self._token = token
        self.timeout = timeout

    def _post(self, path: str, body: dict, timeout: float | None = None) -> dict:
        req = urllib.request.Request(
            self.base + path, data=json.dumps(body, ensure_ascii=False).encode("utf-8"), method="POST",
            headers={"Content-Type": "application/json", "Authorization": f"Bearer {self._token}"})
        with urllib.request.urlopen(req, timeout=timeout or self.timeout) as res:
            return json.loads(res.read().decode("utf-8"))

    def post_event(self, event: dict) -> int:
        return self._post("/internal/events", event)["seq"]

    #: A tool call may build a sandbox image, install packages or run the tests: up to 25 minutes.
    TOOL_TIMEOUT = 1500.0

    def post_tool(self, request: dict) -> dict:
        return self._post("/internal/tool", request, self.TOOL_TIMEOUT)

    def post_project_tool(self, project_id: str, request: dict) -> dict:
        return self._post("/internal/project-tool", {"projectId": project_id, "agent": request["agent"],
                                                     "tool": request["tool"], "arguments": request["arguments"]})

    def get_user_edits(self, run_id: str) -> list[str]:
        try:
            req = urllib.request.Request(
                f"{self.base}/internal/runs/{run_id}/user-edits",
                method="GET",
                headers={"Authorization": f"Bearer {self._token}"},
            )
            with urllib.request.urlopen(req, timeout=self.timeout) as res:
                data = json.loads(res.read().decode("utf-8"))
            paths = data.get("paths") or []
            return [str(p) for p in paths if isinstance(p, str)]
        except Exception:
            return []

    def post_project_map(self, run_id: str, markdown: str) -> None:
        try:
            self._post(f"/internal/runs/{run_id}/project-map", {"markdown": markdown})
        except Exception:
            pass


class CommandServer(ThreadingHTTPServer):
    daemon_threads = True

    def __init__(self, port: int, token: str, on_command: Callable[[dict], bool],
                 on_draft_notes: Callable[[dict], dict] | None = None,
                 on_ide_complete: Callable[[dict], dict] | None = None):
        self.token = token
        self.on_command = on_command
        self.on_draft_notes = on_draft_notes
        self.on_ide_complete = on_ide_complete
        super().__init__(("127.0.0.1", port), _Handler)


class _Handler(BaseHTTPRequestHandler):
    server: CommandServer

    def _authorized(self) -> bool:
        given = self.headers.get("Authorization", "")
        return hmac.compare_digest(given.encode(), f"Bearer {self.server.token}".encode())

    def _answer(self, status: int, body: dict | None = None) -> None:
        data = json.dumps(body).encode() if body is not None else b""
        self.send_response(status)
        if body is not None:
            self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def do_GET(self):
        if not self._authorized():
            return self._answer(401, {"error": "unauthorized"})
        if self.path == "/health":
            return self._answer(200, {"status": "ok"})
        self._answer(404, {"error": "not_found"})

    def do_POST(self):
        # The body is read first, whatever the answer: a reply sent before the client finished sending makes
        # Windows abort the connection, and the client sees an error instead of the 401.
        length = min(int(self.headers.get("Content-Length", "0") or 0), 1 << 20)
        body = self.rfile.read(length) if length > 0 else b""
        if not self._authorized():
            return self._answer(401, {"error": "unauthorized"})
        if self.path == "/notes/draft":
            if self.server.on_draft_notes is None:
                return self._answer(404, {"error": "not_found"})
            try:
                req = json.loads(body.decode("utf-8")) if body else {}
                if not isinstance(req, dict) or not isinstance(req.get("projectId"), str):
                    return self._answer(400, {"error": "invalid_body", "message": "projectId is required"})
                return self._answer(200, self.server.on_draft_notes(req))
            except ValueError as e:
                return self._answer(400, {"error": "invalid_body", "message": str(e)[:500]})
            except Exception as e:
                return self._answer(500, {"error": "internal", "message": str(e)[:500]})
        if self.path == "/ide/complete":
            if self.server.on_ide_complete is None:
                return self._answer(404, {"error": "not_found"})
            try:
                req = json.loads(body.decode("utf-8")) if body else {}
                if not isinstance(req, dict) or not isinstance(req.get("prefix"), str):
                    return self._answer(400, {"error": "invalid_body", "message": "prefix is required"})
                return self._answer(200, self.server.on_ide_complete(req))
            except ValueError as e:
                return self._answer(400, {"error": "invalid_body", "message": str(e)[:500]})
            except Exception as e:
                if e.__class__.__name__ == "CapReached":
                    return self._answer(402, {"error": "cost_cap", "message": str(e)[:500]})
                return self._answer(500, {"error": "internal", "message": str(e)[:500]})
        if self.path != "/commands":
            return self._answer(404, {"error": "not_found"})
        try:
            command = contract_io.write(contract_io.read("command", body))
        except ValueError as e:
            return self._answer(400, {"error": "invalid_body", "message": str(e)[:500]})
        self._answer(202 if self.server.on_command(command) else 404, {})

    def log_message(self, fmt, *args):
        sys.stderr.write("http: " + (fmt % args) + "\n")


def serve_in_background(server: CommandServer) -> threading.Thread:
    t = threading.Thread(target=server.serve_forever, name="commands", daemon=True)
    t.start()
    return t
