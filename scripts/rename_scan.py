"""Write docs/rename-references.md: every DevCrew path or identifier still in the repo.

Run from the repo root after any rename step:  python scripts/rename_scan.py
"""

from __future__ import annotations

import collections
import re
import subprocess
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "docs" / "rename-references.md"

# First match wins, so the narrow patterns come first.
RULES = [
    (r"BAM-DevCrew|bam-devcrew", "BAM-DevCrew"),
    (r"DevCrew-Vault\.zip|devcrew-login\.zip", "archives"),
    (r"DevCrew-Vault", "DevCrew-Vault"),
    (r"devcrew\.config\.yaml", "devcrew.config.yaml"),
    (r"devcrew_cfg|devcrew_config_path", "devcrew_cfg"),
    (r"devcrew\.watcher", "devcrew.watcher"),
    (r"DevCrew-MCP-Sync", "DevCrew-MCP-Sync"),
    (r"DevCrewMCPServersConfig", "DevCrewMCPServersConfig"),
    (r"devcrewIntroSeen", "devcrewIntroSeen"),
    (r"devcrew-[\w-]*prompt[\w ()]*\.md", "prompt files"),
    (r"devcrew-login", "devcrew-login"),
    (r"devcrew\.ai|devcrew-vault-project", "other"),
    (r"(?<![\w.-])devcrew(?![\w.-])", "devcrew"),
    (r"DevCrew|DEVCREW", "word"),
]

TIED = {
    "DevCrew-Vault": ("`DevCrew-Vault`: the vault data folder name",
        "**`registry.db` stores 4,189 skill paths as `DevCrew-Vault\\skills\\...`** (table `skills`, column `path`, and 34 `validation_messages`), relative to the old project root. Also `LEGACY_VAULT_DIRNAME` in `vault-tools/tools/config.py`, the tests' temporary `DevCrew-Vault` layouts, and report and prompt text.",
        "A migration rewrites `skills.path` (better: relative to `vault.data_dir`), the data folder is renamed, and `LEGACY_VAULT_DIRNAME` changes in the same commit."),
    "devcrew.config.yaml": ("`devcrew.config.yaml`: the vault config file name",
        "`CONFIG_FILENAME` in `config.py` (found by walking up from the current folder), `--config` help text, report text.",
        "Rename the file and the constant together."),
    "devcrew": ("`devcrew`: the crew id",
        "The default crew for MCP configs: `D:/krevu-vault/mcp/configs/devcrew/` and `devcrew.json` in the vault data; `--crew` defaults in `mcp_config.py` and `mcp_loader.py`; the tests.",
        "Rename the vault data folder and file and the defaults together."),
    "devcrew_cfg": ("`devcrew_cfg`, `devcrew_config_path`: Python names",
        "An attribute and a public keyword argument of `MCPSafeLoader` in `mcp_loader.py`.",
        "Any time, with every caller of `MCPSafeLoader(devcrew_config_path=...)`."),
    "devcrew.watcher": ("`devcrew.watcher`: a logger name", "Log filters or handlers may name it.", "Any time, with any log config that names it."),
    "DevCrew-MCP-Sync": ("`DevCrew-MCP-Sync`: an HTTP User-Agent", "Sent to the MCP registry and GitHub by `mcp_sync.py` and `ingest_registry.py`.", "Any time."),
    "DevCrewMCPServersConfig": ("`DevCrewMCPServersConfig`: a JSON Schema title", "`vault-tools/schemas/mcp_servers.schema.json`.", "Any time; nothing looks the schema up by title."),
    "devcrewIntroSeen": ("`devcrewIntroSeen`: an old web localStorage key",
        "`LEGACY_INTRO_SEEN_KEY` in `web/src/config.ts`: still read so people who saw the intro under the old name do not see it again. The web app's own \"no DevCrew\" checks exclude this one line.",
        "When that migration is no longer wanted."),
    "devcrew-login": ("`devcrew-login`: the old web app folder", "`D:\\UPS_workspace\\devcrew-login`, now `web/`; links in old reports and prompts.", "Text only; the folder is not part of the new layout."),
    "prompt files": ("`devcrew-*-prompt.md`: old prompt file names", "Files in `docs/vault/prompts/`, named in reports and report generators.", "Rename the files and every reference together."),
    "archives": ("Archive names", "`DevCrew-Vault.zip`, `devcrew-login.zip` in the old folders.", "Not in the repo; leave."),
    "BAM-DevCrew": ("`BAM-DevCrew`: a third-party MCP server", "`io.github.BAM-DevCrew/MAXential-Thinking-MCP` in `registry.db` (vault data, not the repo) and in any report generated from it. A text rename must skip it.", "**Never.** It is someone else's name."),
    "other": ("`devcrew.ai`, `devcrew-vault-project`", "Other identifiers in old docs.", "Text only."),
    "word": ("The word DevCrew kept on purpose",
        "The web app's rules and checks that DevCrew must not appear (`web/CLAUDE.md`, `web/e2e/m1.spec.ts`, `web/scripts/verify-krevu.mjs`, their recorded results), and the brand guide and UX plan saying Krevu replaced the working name DevCrew.",
        "Keep: they describe the rename itself."),
}


def main() -> None:
    tracked = [p for p in subprocess.run(
        ["git", "ls-files", "--cached", "--others", "--exclude-standard"],
        capture_output=True, text=True, cwd=ROOT,
    ).stdout.split("\n") if p]
    skip = {"docs/rename-references.md", "scripts/rename_scan.py"}
    groups: dict[str, list[tuple[str, str]]] = collections.OrderedDict((k, []) for k in TIED)
    for f in tracked:
        if f in skip:
            continue
        try:
            lines = (ROOT / f).read_text(encoding="utf-8").splitlines()
        except (UnicodeDecodeError, FileNotFoundError, IsADirectoryError):
            continue
        for i, text in enumerate(lines, 1):
            if "devcrew" not in text.lower():
                continue
            seen: set[str] = set()
            for pat, g in RULES:
                if g not in seen and re.search(pat, text):
                    groups[g].append((f, str(i)))
                    seen.add(g)
                    text = re.sub(pat, "", text)
    named = [p for p in tracked if "devcrew" in p.lower()]

    L = [
        "# Rename references (DevCrew to Krevu)", "",
        "Phase 0 renamed DevCrew to Krevu in text only: titles, headings, docs, report text, comments, help text and log messages. "
        "Every path, file name and identifier below still says DevCrew on purpose. Rename them in a later phase, one group at a time, "
        "together with the data and config that point at them.", "",
        "Generated by `python scripts/rename_scan.py` (a scan of every tracked file for devcrew in any case). Each group lists every `file:line`.", "",
        "## Summary", "",
        "| Group | References | Tied to | Safe to rename when |", "|---|---:|---|---|",
    ]
    for g, (title, tied, when) in TIED.items():
        L.append(f"| {title} | {len(groups[g])} | {tied} | {when} |")
    L += ["", "## Files whose own name contains DevCrew", ""] + [f"- `{p}`" for p in named] + [""]
    for g, (title, _, _) in TIED.items():
        refs = groups[g]
        L += [f"## {title} ({len(refs)})", ""]
        if not refs:
            L += ["None.", ""]
            continue
        byfile: dict[str, list[str]] = collections.OrderedDict()
        for f, n in refs:
            byfile.setdefault(f, []).append(n)
        L += [f"- `{f}`: {', '.join(ns)}" for f, ns in byfile.items()] + [""]
    OUT.write_text("\n".join(L), encoding="utf-8")
    print({g: len(r) for g, r in groups.items()})


if __name__ == "__main__":
    main()
