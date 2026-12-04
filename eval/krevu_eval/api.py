"""The real API, started for one evaluation task, and a small REST client for it.

The harness drives runs exactly as the web app does: REST calls and the run's events. It starts the API
(the built Krevu.Api.dll, else `dotnet run`) with KREVU_EVAL=1 and a data folder under <data>\\eval\\, so the
API accepts `eval: true` (docs/eval-plan.md, "The eval flag"). The real model's key is never written to a
file: in live mode it goes to the API over HTTP into the in-memory secret store, as tests/test_live_e2e.py does.
"""

from __future__ import annotations

import json
import os
import shutil
import socket
import subprocess
import time
import urllib.error
import urllib.request
from pathlib import Path
from typing import Any

ROOT = Path(__file__).resolve().parents[2]
API_DLL = ROOT / "api" / "Krevu.Api" / "bin" / "Debug" / "net10.0" / "Krevu.Api.dll"


class ApiError(Exception):
    def __init__(self, status: int, body: str):
        super().__init__(f"HTTP {status}: {body[:300]}")
        self.status = status
        self.body = body


def free_port() -> int:
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


class Api:
    """A REST client for one API."""

    def __init__(self, base: str):
        self.base = base

    def call(self, method: str, path: str, body: dict | None = None, timeout: float = 60) -> Any:
        data = None if body is None else json.dumps(body).encode()
        req = urllib.request.Request(self.base + path, data=data, method=method, headers={"Content-Type": "application/json"})
        try:
            with urllib.request.urlopen(req, timeout=timeout) as r:
                text = r.read().decode()
                return json.loads(text) if text else None
        except urllib.error.HTTPError as e:
            raise ApiError(e.code, e.read().decode(errors="replace")) from None

    def events(self, run_id: str) -> list[dict]:
        return [e["event"] for e in self.call("GET", f"/api/runs/{run_id}/events")["events"]]


def clean_env(mode: str) -> dict[str, str]:
    """The environment the API gets: never the real key in scripted mode, and no inherited Krevu settings."""
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith("KREVU_") and not k.startswith("Krevu__")}
    env.pop("KREVU_DEEPSEEK_API_KEY", None)
    env["KREVU_MODEL"] = "deepseek" if mode == "live" else "scripted"
    return env


class ApiProcess:
    """One API, started for one task with its own evaluation data folder; stopped when the task ends."""

    def __init__(self, data_dir: Path, vault_dir: Path, mode: str, script: Path | None = None, key: str | None = None,
                 start_timeout: float = 240):
        self.data_dir, self.vault_dir, self.mode, self.script, self.key = data_dir, vault_dir, mode, script, key
        self.start_timeout = start_timeout
        self.proc: subprocess.Popen | None = None
        self.api: Api | None = None
        self.log = data_dir / "api.log"

    def __enter__(self) -> Api:
        self.data_dir.mkdir(parents=True, exist_ok=True)
        port = free_port()
        env = clean_env(self.mode)
        env.update({"KREVU_API_PORT": str(port), "KREVU_DATA_DIR": str(self.data_dir), "KREVU_EVAL": "1",
                    "KREVU_WORKER_ENGINE": "graph", "KREVU_VAULT_DIR": str(self.vault_dir), "Krevu__SecretStore": "memory"})
        if self.script is not None:
            env["KREVU_MODEL_SCRIPT"] = str(self.script)
        cmd = ["dotnet", str(API_DLL)] if API_DLL.exists() else ["dotnet", "run", "--project", str(ROOT / "api" / "Krevu.Api")]
        log = open(self.log, "wb")
        self.proc = subprocess.Popen(cmd, env=env, cwd=str(ROOT / "api" / "Krevu.Api"), stdout=log, stderr=subprocess.STDOUT)
        self.api = Api(f"http://127.0.0.1:{port}")
        until = time.monotonic() + self.start_timeout
        while True:
            if self.proc.poll() is not None:
                raise RuntimeError(f"the API exited at start (code {self.proc.returncode}); see {self.log}")
            try:
                if self.api.call("GET", "/health", timeout=5) is not None:
                    break
            except (OSError, ApiError):
                pass
            if time.monotonic() > until:
                raise RuntimeError(f"the API did not start in time; see {self.log}")
            time.sleep(0.5)
        if self.key:
            self.api.call("PUT", "/api/secrets/model-key", {"provider": "DeepSeek", "key": self.key})
            time.sleep(3)                       # the worker restarts with the key
        until = time.monotonic() + self.start_timeout
        while (self.api.call("GET", "/health") or {}).get("worker") != "running":
            if time.monotonic() > until:
                raise RuntimeError(f"the worker did not start in time; see {self.log}")
            time.sleep(0.5)
        return self.api

    def __exit__(self, *exc: object) -> None:
        if self.proc is not None:
            self.proc.terminate()
            try:
                self.proc.wait(30)
            except subprocess.TimeoutExpired:
                self.proc.kill()
                self.proc.wait(10)


def docker_up() -> bool:
    if not shutil.which("docker"):
        return False
    try:
        return subprocess.run(["docker", "version", "--format", "{{.Server.Version}}"], capture_output=True, timeout=20).returncode == 0
    except (OSError, subprocess.TimeoutExpired):
        return False


def sandbox_exec(stack: str, project: Path, command: str) -> tuple[int, str]:
    """Runs a task's own command (from its task.json, never from the model) in the stack's sandbox image: no
    network, the project read-only, no capabilities, limits, removed afterwards."""
    images = subprocess.run(["docker", "image", "ls", f"krevu-sandbox-{stack}", "--format", "{{.Repository}}:{{.Tag}}"],
                            capture_output=True, text=True, timeout=30).stdout.split()
    if not images:
        return 125, f"no krevu-sandbox-{stack} image"
    run = subprocess.run(
        ["docker", "run", "--rm", "--network", "none", "--read-only", "--tmpfs", "/tmp:rw,exec,size=256m", "--cap-drop", "ALL",
         "--security-opt", "no-new-privileges", "--memory", "1g", "--pids-limit", "256", "-e", "PYTHONDONTWRITEBYTECODE=1",
         "-e", "DOTNET_CLI_HOME=/tmp", "-e", "HOME=/tmp", "-e", "NUGET_PACKAGES=/tmp/nuget",
         "-v", f"{project}:/w:ro", "-w", "/w", "--entrypoint", "sh", images[0], "-c", command],
        capture_output=True, text=True, timeout=300)
    return run.returncode, (run.stdout + run.stderr)[-4000:]
