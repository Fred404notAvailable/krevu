r"""The optional live end-to-end test (Phase 4, Step 9; Phase 5, Step 9): one whole run per stack (Node,
Python, .NET) against the real model, through the real API, the worker's graph and the Docker sandbox:
the Developer, QA, Security (the real scanners), Review and DevOps. The project is a git repository on
main; both gates are approved (critical findings still open at Gate 2 are acknowledged, and printed), and
the run must end with one commit on krevu/run-<id> while main stays where it was. The test prints its
tokens, cost, heal attempts, the final diff size, the security findings, the review verdict, the loop
counters and the commit.

Never part of test-all (pytest.ini leaves out -m live). Skips itself when KREVU_DEEPSEEK_API_KEY is
not set, or when Docker is not running. Run it with scripts\live-test.ps1. The key goes to the API
over HTTP from the environment (the memory secret store); it is never written to a file.

Each run costs a few cents at DeepSeek's prices and takes a few minutes.
"""

from __future__ import annotations

import json
import os
import shutil
import socket
import subprocess
import sys
import tempfile
import time
import urllib.request
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[2]


def _docker() -> bool:
    try:
        return subprocess.run(["docker", "version", "--format", "{{.Server.Version}}"], capture_output=True, timeout=20).returncode == 0
    except (OSError, subprocess.TimeoutExpired):
        return False


pytestmark = [
    pytest.mark.live,
    pytest.mark.skipif(not os.environ.get("KREVU_DEEPSEEK_API_KEY"), reason="KREVU_DEEPSEEK_API_KEY is not set"),
    pytest.mark.skipif(not os.environ.get("KREVU_DEEPSEEK_API_KEY") or not _docker(), reason="Docker is not running"),
]

#: The three stacks: a prompt and a small to-do project, each with a test command the sandbox can run offline.
STACKS = {
    "node": ("Add 'remove' and 'done' to the to-do list in src/todo.js, with tests in test/todo.test.js (node:test).", {
        "package.json": '{ "name": "todo", "private": true, "type": "module", "scripts": { "build": "node --check src/todo.js", "test": "node --test --test-reporter=tap" } }\n',
        "src/todo.js": "export function add(list, text) {\n  return [...list, { text, done: false }];\n}\n",
    }),
    "python": ("Add remove(items, i) and done(items, i) to todo.py, with unittest tests in test_todo.py.", {
        "todo.py": "def add(items, text):\n    return items + [{\"text\": text, \"done\": False}]\n",
        "README.md": "# todo\n\nRun the tests with: python -m unittest discover -v\n",
    }),
    "dotnet": ("Add Remove and Done to the to-do list in src/Todo.cs, with checks in tests/TodoTests/Program.cs that print TAP (ok / not ok lines).", {
        ".krevu/sandbox.json": '{ "stack": "dotnet", "check": "dotnet build tests/TodoTests -nologo -v q -clp:ErrorsOnly", "test": "dotnet run --project tests/TodoTests -v q" }\n',
        "src/Todo.csproj": "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup><TargetFramework>net10.0</TargetFramework><Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>\n</Project>\n",
        "src/Todo.cs": "namespace Todo;\n\npublic sealed record Item(string Text, bool Done);\n\npublic static class List\n{\n    public static Item[] Add(Item[] items, string text) => [.. items, new Item(text, false)];\n}\n",
        "tests/TodoTests/TodoTests.csproj": "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>\n  <ItemGroup><ProjectReference Include=\"../../src/Todo.csproj\" /></ItemGroup>\n</Project>\n",
        "tests/TodoTests/Program.cs": "using Todo;\n\nvar ok = List.Add([], \"milk\").Length == 1;\nSystem.Console.WriteLine((ok ? \"ok\" : \"not ok\") + \" 1 - add\");\nSystem.Console.WriteLine(\"1..1\");\nreturn ok ? 0 : 1;\n",
    }),
}


def _free_port() -> int:
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


class Api:
    def __init__(self, base: str):
        self.base = base

    def call(self, method: str, path: str, body: dict | None = None):
        data = None if body is None else json.dumps(body).encode()
        req = urllib.request.Request(self.base + path, data=data, method=method, headers={"Content-Type": "application/json"})
        with urllib.request.urlopen(req, timeout=60) as r:
            text = r.read().decode()
            return json.loads(text) if text else None

    def events(self, run_id: str) -> list[dict]:
        return [e["event"] for e in self.call("GET", f"/api/runs/{run_id}/events")["events"]]


@pytest.fixture(scope="module")
def api():
    data = Path(tempfile.mkdtemp(prefix="krevu-live-"))
    sys.path.insert(0, str(ROOT / "worker" / "tests"))
    from make_vault import make
    make(str(data / "vault"))
    port = _free_port()
    env = {**os.environ, "KREVU_API_PORT": str(port), "KREVU_DATA_DIR": str(data), "KREVU_MODEL": "deepseek",
           "KREVU_WORKER_ENGINE": "graph", "KREVU_VAULT_DIR": str(data / "vault"), "Krevu__SecretStore": "memory"}
    # The key goes to the API over HTTP below, not through the API's environment.
    key = env.pop("KREVU_DEEPSEEK_API_KEY")
    proc = subprocess.Popen(["dotnet", "run", "--project", str(ROOT / "api" / "Krevu.Api")], env=env,
                            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    a = Api(f"http://127.0.0.1:{port}")
    try:
        for _ in range(240):
            try:
                if a.call("GET", "/health") is not None:
                    break
            except OSError:
                time.sleep(1)
        a.call("PUT", "/api/secrets/model-key", {"provider": "DeepSeek", "key": key})
        time.sleep(5)                                # the worker restarts with the key
        for _ in range(120):
            if a.call("GET", "/health").get("worker") == "running":
                break
            time.sleep(1)
        yield a, data
    finally:
        proc.terminate()
        try:
            proc.wait(30)
        except subprocess.TimeoutExpired:
            proc.kill()
        shutil.rmtree(data, ignore_errors=True)


def _wait(a: Api, run_id: str, type_: str, count: int = 1, minutes: float = 15) -> dict:
    until = time.monotonic() + minutes * 60
    while time.monotonic() < until:
        events = a.events(run_id)
        hits = [e for e in events if e["type"] == type_]
        if len(hits) >= count:
            return hits[count - 1]
        if events and events[-1]["type"] in ("run.failed", "run.stopped"):
            pytest.fail(f"the run ended: {events[-1]['payload']}")
        time.sleep(2)
    pytest.fail(f"timed out waiting for {type_}")


@pytest.mark.parametrize("stack", list(STACKS))
def test_a_whole_real_run(api, stack, capsys):
    a, data = api
    prompt, files = STACKS[stack]
    folder = data / "work" / stack
    for p, content in files.items():
        (folder / p).parent.mkdir(parents=True, exist_ok=True)
        (folder / p).write_text(content, encoding="utf-8")
    # A repository on main, made with the person's config left out (the test's own commit, not Krevu's).
    git_env = {**os.environ, "GIT_CONFIG_GLOBAL": os.devnull, "GIT_CONFIG_NOSYSTEM": "1", "GIT_TERMINAL_PROMPT": "0"}

    def git(*args: str) -> str:
        return subprocess.run(["git", "-c", "core.hooksPath=" + os.devnull, *args], cwd=folder, env=git_env, check=True,
                              capture_output=True, text=True).stdout.strip()

    git("init", "-q", "-b", "main")
    git("add", "-A")
    git("-c", "user.name=Live Test", "-c", "user.email=live@example.test", "commit", "-q", "-m", "the starting project")
    main_before = git("rev-parse", "main")
    project = a.call("POST", "/api/projects", {"folder": str(folder)})
    chat = a.call("POST", "/api/chats", {"projectId": project["id"], "prompt": prompt})
    start = a.call("POST", "/api/runs", {"chatId": chat["id"], "prompt": prompt})
    assert start["ok"], start
    run_id = start["runId"]
    gate1 = _wait(a, run_id, "gate.opened")
    a.call("POST", f"/api/runs/{run_id}/gates/{gate1['payload']['gateId']}", {"decision": "approve"})
    events = []
    while True:                                       # Gate 2, or a hand-back after healing ran out
        events = a.events(run_id)
        last = events[-1]["type"]
        if last == "gate.opened" and events[-1]["payload"]["kind"] == "review" or last in ("heal.exhausted", "rounds.exhausted", "run.failed", "run.stopped"):
            break
        time.sleep(3)
    heals = sum(e["type"] == "heal.attempt" for e in events)
    cost = [e for e in events if e["type"] == "cost.updated"][-1]["payload"]
    review = [e for e in events if e["type"] == "review.opened"]
    diff = review[-1]["payload"].get("diff", []) if review else []
    with capsys.disabled():
        print(f"\n[{stack}] {cost['tokens']:,} tokens, ${cost['cost']:.4f}, {heals} heal attempts, "
              f"diff: {len(diff)} files +{sum(d['added'] for d in diff)} -{sum(d['removed'] for d in diff)}, ended at {events[-1]['type']}")
    assert events[-1]["type"] == "gate.opened", events[-1]["payload"]
    findings = ([e for e in events if e["type"] == "security.findings"][-1:] or [{"payload": {"findings": []}}])[0]["payload"]
    verdict = [e for e in events if e["type"] == "review.verdict"][-1]["payload"]
    opened = review[-1]["payload"]
    critical = [f["id"] for f in findings["findings"] if f["severity"] == "critical" and f.get("state", "open") == "open"]
    with capsys.disabled():
        print(f"[{stack}] security: {len(findings['findings'])} findings "
              f"({', '.join(f['severity'] + ' ' + f.get('state', 'open') + ' ' + f.get('rule', '') for f in findings['findings']) or 'none'}), "
              f"not run: {findings.get('notRun') or 'none'}, OSV database {findings.get('osvDbDate', '?')}")
        print(f"[{stack}] review: {verdict['verdict']}, {sum(c['status'] == 'met' for c in verdict.get('acceptance', []))} of "
              f"{len(verdict.get('acceptance', []))} checks met, {len(verdict['comments'])} comments; counters {opened.get('counters')}")
        if critical:
            print(f"[{stack}] acknowledging {len(critical)} critical finding(s) still open: {critical}")
    a.call("POST", f"/api/runs/{run_id}/gates/{events[-1]['payload']['gateId']}",
           {"decision": "approve", "acknowledged": [{"id": i, "reason": "Accepted by the live test, which only measures."} for i in critical],
            "gitAuthor": {"name": "Live Test", "email": "live@example.test"}})
    finished = _wait(a, run_id, "run.finished")
    commit = [e["payload"] for e in a.events(run_id) if e["type"] == "commit.created"]
    with capsys.disabled():
        print(f"[{stack}] ended {finished['payload'].get('outcome', 'completed')}; commit: "
              f"{commit[0]['sha'][:7] + ' on ' + commit[0]['branch'] + ': ' + commit[0]['message'] if commit else 'none'}")
    assert "outcome" not in finished["payload"], finished["payload"]
    assert len(commit) == 1 and commit[0]["branch"].startswith("krevu/run-")
    assert git("rev-list", "--count", f"main..{commit[0]['branch']}") == "1"
    assert git("rev-parse", "main") == main_before and git("symbolic-ref", "--short", "HEAD") == "main"
    assert git("remote") == ""
