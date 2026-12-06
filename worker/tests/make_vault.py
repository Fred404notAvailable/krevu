"""Builds a small skill vault (registry.db with FTS5, and _quarantine/) for end-to-end tests:
python worker/tests/make_vault.py <folder>. The same shape as api/Krevu.Api.Tests/VaultFixture.cs,
so a test never depends on what the real vault holds."""

from __future__ import annotations

import json
import sqlite3
import sys
from pathlib import Path

SKILLS = [
    # slug, description, body, license, validation, module status, quarantined
    ("api-design-principles", "REST API design: resources, status codes and errors.", "# API design\nUse nouns for REST resources.\n", "MIT", "valid", "selected", False),
    ("owasp-audit", "Check a web API's auth against the OWASP list.", "# OWASP audit\nCheck auth, injection and secrets.\n", "Apache-2.0", "valid-with-warnings", "selected", False),
    ("rest-quarantined", "A REST API skill that is quarantined.", "# quarantined", "MIT", "valid", "selected", True),
    ("rest-unlicensed", "A REST API skill without an allowed licence.", "# unlicensed", "AGPL-3.0", "valid", "selected", False),
]


MCP = [('microsoft-playwright-mcp-2', 'approved', 'npm', '@playwright/mcp', '0.0.84'),
       ('modelcontextprotocol-filesystem-mcp-2', 'approved', 'npm', '@modelcontextprotocol/server-filesystem', '2.2.0'),
       ('modelcontextprotocol-git-mcp-2', 'approved', 'pypi', 'mcp-server-git', '0.6.2'),
       ('upstash-context7-mcp-2', 'approved', 'npm', '@upstash/context7-mcp', '4.5.1'),
       ('modelcontextprotocol-fetch-mcp-2', 'selected', 'pypi', 'mcp-server-fetch', '2025.4.7')]


def make(folder: str) -> Path:
    root = Path(folder)
    (root / "_quarantine").mkdir(parents=True, exist_ok=True)
    db = root / "registry.db"
    if db.exists():
        db.unlink()
    c = sqlite3.connect(db)
    c.executescript("""
        CREATE TABLE skills (id INTEGER PRIMARY KEY, slug TEXT UNIQUE NOT NULL, name TEXT NOT NULL, description TEXT NOT NULL,
          body TEXT NOT NULL, frontmatter_json TEXT NOT NULL DEFAULT '{}', license TEXT, path TEXT NOT NULL DEFAULT '',
          content_sha256 TEXT NOT NULL DEFAULT '', validation_status TEXT NOT NULL);
        CREATE VIRTUAL TABLE skills_fts USING fts5(name, description, body, content='skills', content_rowid='id');
        CREATE TABLE skill_modules (slug TEXT NOT NULL, module_id INTEGER NOT NULL, rank REAL DEFAULT 0, score REAL DEFAULT 0,
          status TEXT DEFAULT 'candidate', PRIMARY KEY (slug, module_id));
    """)
    for i, (slug, desc, body, lic, valid, status, quarantined) in enumerate(SKILLS, start=1):
        c.execute("INSERT INTO skills (id, slug, name, description, body, license, validation_status) VALUES (?, ?, ?, ?, ?, ?, ?)",
                  (i, slug, slug, desc, body, lic, valid))
        c.execute("INSERT INTO skills_fts (rowid, name, description, body) VALUES (?, ?, ?, ?)", (i, slug, desc, body))
        c.execute("INSERT INTO skill_modules (slug, module_id, status) VALUES (?, 1, ?)", (slug, status))
        if quarantined:
            (root / "_quarantine" / slug).mkdir(exist_ok=True)
    # MCP approvals as the real registry has them today (docs/mcp-host.md): four approved, one pending.
    c.execute("CREATE TABLE mcp_servers (slug TEXT PRIMARY KEY, status TEXT, version TEXT, approved_version TEXT, snapshot_json TEXT)")
    for slug, status, rtype, ident, version in MCP:
        snap = json.dumps({"packages": [{"registryType": rtype, "identifier": ident, "version": version, "transport": {"type": "stdio"}}]})
        c.execute("INSERT INTO mcp_servers VALUES (?, ?, ?, ?, ?)", (slug, status, version, version if status == "approved" else None, snap))
    c.commit()
    c.close()
    return db


if __name__ == "__main__":
    print(make(sys.argv[1]))
