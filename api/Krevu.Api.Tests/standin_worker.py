"""A stand-in worker for the supervisor tests: answers GET /health with the token, nothing else."""
import os
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

TOKEN = os.environ["KREVU_TOKEN"]
PORT = int(os.environ["KREVU_WORKER_PORT"])


class Handler(BaseHTTPRequestHandler):
    def do_GET(self):
        ok = self.path == "/health" and self.headers.get("Authorization") == f"Bearer {TOKEN}"
        self.send_response(200 if ok else 401)
        self.end_headers()

    def log_message(self, *args):
        pass


print(f"stand-in worker on {PORT}, api {os.environ['KREVU_API_URL']}", flush=True)
ThreadingHTTPServer(("127.0.0.1", PORT), Handler).serve_forever()
