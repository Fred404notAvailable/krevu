"""Contract tests on the schema itself (Phase 1 step 5, tests 1, 2 and 6).

1. Every schema is valid against the JSON Schema 2020-12 meta-schema.
2. Every valid fixture validates; every invalid fixture is rejected, by the
   schema or by the plan rules (which JSON Schema cannot express).
6. Drift: regenerating into a temporary folder gives exactly the committed code.

Run with the worker venv:  worker\\.venv\\Scripts\\python -m pytest contracts\\tests
"""

from __future__ import annotations

import json
import shutil
import subprocess
import sys
from pathlib import Path

import pytest
from jsonschema import Draft202012Validator
from referencing import Registry, Resource

ROOT = Path(__file__).resolve().parents[2]
SCHEMA_DIR = ROOT / "contracts" / "schema"
FIXTURES = ROOT / "contracts" / "fixtures"
sys.path.insert(0, str(ROOT / "worker"))
from krevu_worker.plan_rules import plan_problems  # noqa: E402

SCHEMAS = {p.name: json.loads(p.read_text(encoding="utf-8")) for p in sorted(SCHEMA_DIR.glob("*.schema.json"))}
REGISTRY = Registry().with_resources((s["$id"], Resource.from_contents(s)) for s in SCHEMAS.values())

#: Fixture folder -> the schema (and definition) its files are checked against.
KINDS = {
    "run-event": ("run-event.schema.json", None),
    "command": ("command.schema.json", None),
    "tool": ("tool.schema.json", None),
    "plan": ("plan.schema.json", None),
    "run-summary": ("run-summary.schema.json", None),
    "project": ("project.schema.json", None),
    "attachment": ("attachment.schema.json", None),
    "chat": ("chat.schema.json", None),
    "settings": ("settings.schema.json", None),
}
# API bodies: a fixture folder "api.<Body>" is checked against $defs/<Body> in api.schema.json.
API = SCHEMAS["api.schema.json"]
KINDS.update({f"api.{name}": ("api.schema.json", name) for name in API["$defs"]})


def validator(kind: str) -> Draft202012Validator:
    file, name = KINDS[kind]
    schema = SCHEMAS[file] if name is None else {"$ref": f"{SCHEMAS[file]['$id']}#/$defs/{name}"}
    return Draft202012Validator(schema, registry=REGISTRY, format_checker=Draft202012Validator.FORMAT_CHECKER)


def plans_in(kind: str, doc: dict) -> list[dict]:
    """The plans a message carries, for the plan rules."""
    if kind == "plan":
        return [doc]
    if kind == "run-event" and doc.get("type") == "plan.proposed" and isinstance(doc.get("payload", {}).get("plan"), dict):
        return [doc["payload"]["plan"]]
    if kind in ("command", "api.ResolveGateRequest") and isinstance(doc.get("editedPlan"), dict):
        return [doc["editedPlan"]]
    return []


def problems(kind: str, doc: dict) -> list[str]:
    errors = [f"{'/'.join(map(str, e.absolute_path)) or '$'}: {e.message}" for e in validator(kind).iter_errors(doc)]
    if errors:
        return errors
    return [p for plan in plans_in(kind, doc) for p in plan_problems(plan)]


def fixtures(group: str) -> list[tuple[str, Path]]:
    return [(p.parent.name, p) for p in sorted((FIXTURES / group).glob("*/*.json"))]


# --- 1. meta-schema -------------------------------------------------------------

@pytest.mark.parametrize("name", SCHEMAS)
def test_schema_is_valid_json_schema(name):
    Draft202012Validator.check_schema(SCHEMAS[name])
    assert SCHEMAS[name]["$schema"] == "https://json-schema.org/draft/2020-12/schema"


def test_every_ref_resolves():
    def refs(node, base):
        if isinstance(node, dict):
            if "$ref" in node:
                yield base, node["$ref"]
            for v in node.values():
                yield from refs(v, base)
        elif isinstance(node, list):
            for v in node:
                yield from refs(v, base)
    for s in SCHEMAS.values():
        resolver = REGISTRY.resolver(base_uri=s["$id"])
        for base, ref in refs(s, s["$id"]):
            resolver.lookup(ref)   # raises if it does not resolve


# --- 2. fixtures ----------------------------------------------------------------

@pytest.mark.parametrize("kind,path", fixtures("valid"), ids=lambda x: x if isinstance(x, str) else x.name)
def test_valid_fixture_is_accepted(kind, path):
    assert problems(kind, json.loads(path.read_text(encoding="utf-8"))) == []


@pytest.mark.parametrize("kind,path", fixtures("invalid"), ids=lambda x: x if isinstance(x, str) else x.name)
def test_invalid_fixture_is_rejected(kind, path):
    assert problems(kind, json.loads(path.read_text(encoding="utf-8"))) != [], f"{path.name} should be rejected"


def test_every_message_type_has_a_valid_fixture():
    def types(file: str, union_name: str | None = None) -> set[str]:
        s = SCHEMAS[file]
        root = s["oneOf"] if "oneOf" in s else s["$defs"][s["$ref"].split("/")[-1]]["oneOf"]
        members = root if union_name is None else s["$defs"][union_name]["oneOf"]
        out = set()
        for m in members:
            target = s["$defs"][m["$ref"].split("/")[-1]]
            out.add(target["properties"]["type"]["const"])
        return out
    have = {kind: {json.loads(p.read_text(encoding="utf-8")).get("type") for k, p in fixtures("valid") if k == kind}
            for kind in ("run-event", "command", "tool")}
    assert types("run-event.schema.json") <= have["run-event"]
    assert types("command.schema.json") <= have["command"]
    assert types("tool.schema.json") <= have["tool"]
    assert {p.parent.name for _, p in fixtures("valid")} >= set(KINDS)


def test_every_invalid_category_is_covered():
    names = [p.stem for _, p in fixtures("invalid")]
    for category in ("missing-field", "wrong-type", "unknown-type", "plan-conflict"):
        assert any(n.startswith(category) for n in names), category


# --- 6. drift -------------------------------------------------------------------

GENERATED = [
    "web/src/api/generated/contracts.ts",
    "api/Krevu.Contracts/Contracts.g.cs",
    *[f"worker/krevu_worker/contracts/{p.name}" for p in sorted((ROOT / "worker/krevu_worker/contracts").glob("*.py"))],
]


def test_generated_code_matches_the_schema(tmp_path):
    shell = shutil.which("powershell") or shutil.which("pwsh")
    assert shell, "PowerShell is needed to run scripts/gen-contracts.ps1"
    r = subprocess.run([shell, "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(ROOT / "scripts" / "gen-contracts.ps1"),
                        "-OutRoot", str(tmp_path)], capture_output=True, text=True, encoding="utf-8", errors="replace")
    assert r.returncode == 0, r.stdout + r.stderr
    fresh = {str(p.relative_to(tmp_path)).replace("\\", "/") for p in tmp_path.rglob("*") if p.is_file()}
    assert fresh == set(GENERATED), "regenerating produced a different set of files"
    drift = [f for f in GENERATED
             if (tmp_path / f).read_text(encoding="utf-8") != (ROOT / f).read_text(encoding="utf-8")]
    assert drift == [], f"generated code is out of date; run scripts\\gen-contracts.ps1: {drift}"
