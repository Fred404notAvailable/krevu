"""Phase 6 Step 5, test 10: the CI workflow files are valid and safe (docs/ci.md).

- Each file under .github/workflows parses as YAML and follows ci/workflow.schema.json (read-only permissions,
  the model key cleared in the workflow and in every job, a time limit per job, each step a pinned action or a
  command).
- Every action is pinned by a full commit SHA, with the tag it came from in a comment.
- No secret is referenced (no secrets.*, no GITHUB_TOKEN use), and no key-like string is written in.
- The jobs the phase asks for exist, the last job fails the run when any job failed, and the suites that cannot
  run in CI are named in docs/ci.md and not pretended to pass.
"""

from __future__ import annotations

import json
import re
import sys
from pathlib import Path

import pytest
import yaml
from jsonschema import Draft202012Validator

ROOT = Path(__file__).resolve().parents[2]
WORKFLOWS = sorted((ROOT / ".github" / "workflows").glob("*.y*ml"))
SCHEMA = json.loads((ROOT / "ci" / "workflow.schema.json").read_text(encoding="utf-8"))
sys.path.insert(0, str(ROOT / "worker"))
from krevu_worker.secrets import has_secret  # noqa: E402


def load(path: Path) -> dict:
    """The workflow as GitHub reads it: YAML 1.1 turns the bare `on:` key into True, GitHub keeps it as "on"."""
    data = yaml.safe_load(path.read_text(encoding="utf-8"))
    if True in data:
        data["on"] = data.pop(True)
    return data


def test_there_is_a_workflow():
    assert [p.name for p in WORKFLOWS] == ["ci.yml"]


@pytest.mark.parametrize("path", WORKFLOWS, ids=lambda p: p.name)
def test_the_workflow_follows_the_schema(path):
    errors = sorted(Draft202012Validator(SCHEMA).iter_errors(load(path)), key=lambda e: list(e.absolute_path))
    assert not errors, "\n".join(f"{'/'.join(map(str, e.absolute_path))}: {e.message}" for e in errors)


@pytest.mark.parametrize("path", WORKFLOWS, ids=lambda p: p.name)
def test_every_action_is_pinned_by_sha_with_its_tag_noted(path):
    text = path.read_text(encoding="utf-8")
    uses = re.findall(r"^\s*-?\s*uses:\s*(\S+)(.*)$", text, re.M)
    assert uses, "no actions found"
    for ref, rest in uses:
        assert re.fullmatch(r"[A-Za-z0-9_.-]+/[A-Za-z0-9_./-]+@[0-9a-f]{40}", ref), f"not pinned by SHA: {ref}"
        assert re.search(r"#\s*v\d+\.\d+\.\d+", rest), f"no tag comment for {ref}"
    # One SHA per action: the same action is never pinned to two different commits.
    pins: dict[str, set[str]] = {}
    for ref, _ in uses:
        name, sha = ref.split("@")
        pins.setdefault(name, set()).add(sha)
    assert all(len(v) == 1 for v in pins.values()), pins


@pytest.mark.parametrize("path", WORKFLOWS, ids=lambda p: p.name)
def test_no_secret_is_referenced_or_written_in(path):
    text = path.read_text(encoding="utf-8")
    assert "secrets." not in text and "secrets[" not in text
    assert "GITHUB_TOKEN" not in text and "github.token" not in text
    assert not has_secret(text)
    # Checkouts keep no credentials around for later steps.
    w = load(path)
    for job in w["jobs"].values():
        for step in job.get("steps", []):
            if str(step.get("uses", "")).startswith("actions/checkout@"):
                assert step.get("with", {}).get("persist-credentials") is False


def test_the_phase_jobs_exist_and_the_last_one_reports_failures():
    w = load(ROOT / ".github" / "workflows" / "ci.yml")
    assert w["on"] == {"workflow_dispatch": None}           # by hand only: test-all is the real gate
    jobs = w["jobs"]
    for need in ("encoding", "vault", "contracts", "csharp", "python", "web-typecheck", "web-lint", "vitest", "playwright", "eval"):
        assert need in jobs, need
    result = jobs["result"]
    assert result["if"] == "always()"
    assert set(result["needs"]) == set(jobs) - {"result"}
    script = result["steps"][0]["run"]
    assert "exit 1" in script and "::error" in script
    # Reports are uploaded even when a job fails.
    uploads = [s for j in jobs.values() for s in j.get("steps", []) if "upload-artifact" in str(s.get("uses", ""))]
    assert uploads and all(s.get("if") == "always()" for s in uploads)


def test_the_suites_that_cannot_run_in_ci_are_named_and_never_passed():
    w = load(ROOT / ".github" / "workflows" / "ci.yml")
    doc = (ROOT / "docs" / "ci.md").read_text(encoding="utf-8")
    for suite in ("Docker tests", "Playwright on the real API", "scripted evaluation batch", "live"):
        assert suite in doc, suite
    # The real-API Playwright config is not run (it would only skip); the batch is written up as not run.
    text = (ROOT / ".github" / "workflows" / "ci.yml").read_text(encoding="utf-8")
    assert "playwright.real.config.ts" not in text
    assert "eval-batch-NOT-RUN" in text
    assert "scripts/eval.ps1" not in text and "live-test.ps1" not in text and "first-real-run.ps1" not in text
    # The C# job stops Docker so the Docker tests skip rather than fail on Windows containers.
    assert any("Stop-Service docker" in s.get("run", "") for s in w["jobs"]["csharp"]["steps"])


def test_the_checks_catch_a_bad_workflow():
    """The same rules on a workflow that breaks them: a tag instead of a SHA, write permissions, the key
    not cleared in a job, a job without a time limit, and a step that is neither an action nor a command."""
    import copy
    good = load(ROOT / ".github" / "workflows" / "ci.yml")
    v = Draft202012Validator(SCHEMA)
    assert not list(v.iter_errors(good))
    cases = []
    w = copy.deepcopy(good); w["jobs"]["vault"]["steps"][0]["uses"] = "actions/checkout@v7"; cases.append(w)
    w = copy.deepcopy(good); w["permissions"] = {"contents": "write"}; cases.append(w)
    w = copy.deepcopy(good); del w["jobs"]["python"]["env"]["KREVU_DEEPSEEK_API_KEY"]; cases.append(w)
    w = copy.deepcopy(good); w["env"]["KREVU_DEEPSEEK_API_KEY"] = "sk-whatever"; cases.append(w)
    w = copy.deepcopy(good); del w["jobs"]["vitest"]["timeout-minutes"]; cases.append(w)
    w = copy.deepcopy(good); w["jobs"]["eval"]["steps"].append({"name": "nothing"}); cases.append(w)
    w = copy.deepcopy(good); w["jobs"]["eval"]["permissions"] = {"contents": "write"}; cases.append(w)
    for bad in cases:
        assert list(v.iter_errors(bad)), bad
    assert has_secret("token: ghp_" + "0123456789abcdefghijABCDEFGHIJabcdef12")
