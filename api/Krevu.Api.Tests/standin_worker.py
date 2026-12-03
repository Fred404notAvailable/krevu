"""A stand-in worker for the supervisor tests: answers GET /health with the token, nothing else.

/health answers {"keySha256": ...}: the SHA-256 of KREVU_DEEPSEEK_API_KEY as it reached this
process (null without one), so a test can check the hand-off without the key ever being printed.
"""
import hashlib
import json
import os
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

TOKEN = os.environ["KREVU_TOKEN"]
PORT = int(os.environ["KREVU_WORKER_PORT"])
KEY = os.environ.get("KREVU_DEEPSEEK_API_KEY")


class Handler(BaseHTTPRequestHandler):
    def do_GET(self):
        ok = self.path == "/health" and self.headers.get("Authorization") == f"Bearer {TOKEN}"
        body = json.dumps({"keySha256": hashlib.sha256(KEY.encode()).hexdigest() if KEY else None}).encode() if ok else b""
        self.send_response(200 if ok else 401)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, *args):
        pass


print(f"stand-in worker on {PORT}, api {os.environ['KREVU_API_URL']}", flush=True)
ThreadingHTTPServer(("127.0.0.1", PORT), Handler).serve_forever()
