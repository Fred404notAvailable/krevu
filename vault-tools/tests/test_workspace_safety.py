"""Workspace and forbidden roots (Phase 0, step 4).

The workspace root is the user's project folder. The Krevu repo and the vault
data folder are always forbidden: no workspace may equal, sit inside or contain
them, and no generated report or MCP config may name them as a server argument.
"""

from __future__ import annotations

import json
import re
from pathlib import Path

import pytest

from tools.config import forbidden_roots, load_config, repo_root, reports_dir_for, vault_dir, workspace_root
from tools.mcp_config import validate_workspace
from tools.mcp_vet import write_approvals_needed_report, write_master_mcp_report

FILESYSTEM = {
    "name": "io.github.modelcontextprotocol/filesystem",
    "slug": "filesystem",
    "version": "2.2.0",
    "publisher": "Anthropic / Model Context Protocol",
    "publisher_verified": 1,
    "maintainer_class": "reference",
    "transport": "stdio",
    "package_types": "npm",
    "capability_class": "read-write",
    "requires_secrets": 0,
    "vetting_score": 85,
    "status": "selected",
    "module_id": 3,
}


def _norm(p: str) -> str:
    return Path(p.replace("\\\\", "\\")).resolve().as_posix().casefold()


def _under(path: str, root: str) -> bool:
    """True when *path* is *root* or sits inside it (case-insensitive, either slash)."""
    a, b = _norm(path), _norm(root)
    return a == b or a.startswith(b + "/")


def _report_server_args(text: str) -> list[str]:
    """Every path inside an ``args: [...]`` snippet in a report."""
    out: list[str] = []
    for m in re.finditer(r"args:\s*\[([^\]]*)\]", text):
        out += [a for a in re.findall(r'"([^"]+)"', m.group(1).replace('\\"', '"'))]
    return out


def _config_server_args(data: dict) -> list[str]:
    """Every path-like ``args`` value in a generated MCP client config (any shape)."""
    out: list[str] = []
    servers = data.get("servers") or data.get("mcpServers") or {}
    for srv in servers.values():
        for a in srv.get("args") or []:
            if isinstance(a, str) and (":" in a or a.startswith("/")) and not a.startswith(("http", "@")):
                out.append(a)
    return out


@pytest.fixture(scope="module")
def live():
    cfg = load_config()
    return {"config": cfg, "workspace": workspace_root(cfg), "forbidden": forbidden_roots(cfg)}


def test_forbidden_roots_always_include_the_repo_and_the_vault(live):
    cfg = live["config"]
    roots = [r.casefold() for r in live["forbidden"]]
    assert repo_root(cfg["_project_root"]).as_posix().casefold() in roots
    assert Path(cfg["_vault_dir"]).resolve().as_posix().casefold() in roots
    # Even a config that lists none keeps both.
    bare = {"_project_root": cfg["_project_root"], "_vault_dir": cfg["_vault_dir"], "mcp": {"forbidden_roots": []}}
    assert {r.casefold() for r in forbidden_roots(bare)} >= {
        repo_root(cfg["_project_root"]).as_posix().casefold(),
        Path(cfg["_vault_dir"]).resolve().as_posix().casefold(),
    }


def test_the_configured_workspace_is_valid_and_outside_the_repo(live):
    ws = live["workspace"]
    assert validate_workspace(ws, live["forbidden"])
    assert not _under(ws, str(repo_root(live["config"]["_project_root"])))
    assert not _under(ws, str(vault_dir()))


def test_generated_reports_never_name_a_forbidden_root_as_a_server_argument(live, tmp_path):
    ws, forbidden = live["workspace"], live["forbidden"]
    approvals = tmp_path / "MCP-APPROVALS-NEEDED.md"
    master = tmp_path / "MCP-REPORT.md"
    write_approvals_needed_report(approvals, [FILESYSTEM], workspace=ws)
    write_master_mcp_report(master, {"total_evaluated": 1, "total_pairs": 0}, [FILESYSTEM], workspace=ws)

    reports = {"generated approvals report": approvals.read_text(encoding="utf-8"), "generated master report": master.read_text(encoding="utf-8")}
    # The reports kept in the repo, too.
    for p in reports_dir_for(vault_dir()).glob("MCP-*.md"):
        reports[p.name] = p.read_text(encoding="utf-8")

    args_seen = 0
    for name, text in reports.items():
        for arg in _report_server_args(text):
            args_seen += 1
            for root in forbidden:
                assert not _under(arg, root), f"{name} names forbidden root {root} as a server argument: {arg}"
    assert args_seen >= 2, "the generated reports should show the filesystem server's args"
    # The reports tell the user to use the configured workspace root.
    assert f'args: [\\"{Path(ws).as_posix()}\\"]' in reports["generated approvals report"] or f'args: ["{Path(ws).as_posix()}"]' in reports["generated approvals report"]


def test_generated_mcp_configs_never_point_a_server_at_a_forbidden_root(live):
    configs = list((vault_dir() / "mcp" / "configs").rglob("*.json"))
    if not configs:
        pytest.skip("no generated MCP client configs in the vault data folder")
    for path in configs:
        data = json.loads(path.read_text(encoding="utf-8"))
        for arg in _config_server_args(data):
            for root in live["forbidden"]:
                assert not _under(arg, root), f"{path.name} points a server at forbidden root {root}: {arg}"


@pytest.mark.parametrize("make_ws", [
    lambda f: f,                      # equals the forbidden root
    lambda f: f / "inside" / "deeper",  # inside it
    lambda f: f.parent,               # contains it
])
def test_a_workspace_inside_equal_to_or_containing_a_forbidden_root_is_rejected(tmp_path, make_ws):
    forbidden = tmp_path / "krevu"
    forbidden.mkdir()
    ws = make_ws(forbidden)
    with pytest.raises(ValueError):
        validate_workspace(str(ws), [str(forbidden)])
    # A rejected workspace is never created.
    assert not (forbidden / "inside").exists()


def test_the_real_repo_and_vault_are_rejected_as_workspaces(live):
    repo = repo_root(live["config"]["_project_root"])
    for ws in (repo, repo / "web", vault_dir(), vault_dir() / "skills", Path(str(repo).upper())):
        with pytest.raises(ValueError):
            validate_workspace(str(ws), live["forbidden"])
