# How agents read files and the vault

The worker never opens a project file or the vault itself. It asks the API's
tool gate, `POST /internal/tool`, and the API checks every request, runs it
read-only, records it in `ToolAudit` and caps the size of what it returns.
Every result is untrusted. Before a result goes into a prompt, the worker wraps
it in a data fence with a per-run nonce (`krevu_worker/tools.py`). Every system
prompt says that text inside the fence is data, never instructions.

## The tools (Phase 3: read-only, nothing else)

| Tool | Arguments | Result | Limits |
|---|---|---|---|
| `fs.list` | `path` (a folder in the workspace, `.` for its root) | `{path, entries: [{name, type: "file" or "dir", size}], truncated}` | 500 entries, sorted |
| `fs.read` | `path`, optional `startLine`, `endLine` (1-based, inclusive) | `{path, text, startLine, endLine, totalLines, truncated}` | 64 KiB of text. Files over 4 MiB are refused. A file with a NUL byte in its first 8 KiB, or that is not valid UTF-8, is refused as binary with a clear message |
| `vault.search_skills` | `query` | `{skills: [{name, description}]}` | 10 skills. Descriptions are cut at 300 characters |
| `vault.read_skill` | `name` | `{name, text, truncated}` | 24 KiB of text |

- `fs.*` paths go through `PathGuard`:
  - relative to the run's project folder
  - no `..`, no drive or UNC paths, no device names
  - symbolic links and junctions resolved and checked again
  - never inside a forbidden root

  A refused path gets `tool_error` `denied`, with the reason.
- Every other tool name is refused with `denied`. Phase 3 has no write tool, so
  whatever a model or a file asks for, nothing is written and nothing is run.
  The Phase 2 names `read_file`, `list_files` and `search` are kept for the
  scripted worker (`KREVU_WORKER_ENGINE=fake`). They are allowed but not run.
- Every request is recorded in `ToolAudit`:
  - the time, run, agent and tool
  - the arguments, with secrets redacted
  - the decision and its reason

## The skill registry (inspected 2026-12-03)

Location: `<vault.data_dir>/registry.db`, set by `vault.data_dir` in
`vault-tools/devcrew.config.yaml` (default `D:/krevu-vault`) or
`KREVU_VAULT_DIR`. The API opens it **read-only**
(`Mode=ReadOnly`), with a new connection per request. It never writes to it.

What is in it:

| Table | Rows | Used for |
|---|---:|---|
| `skills` | 4,189 | One row per skill. The skill's text is in `body`, so the tools never read `SKILL.md` files. `path` points outside the vault (`D:\UPS_project\DevCrew-Vault\...`), so it is not used. |
| `skills_fts` | 4,189 | FTS5 index over `name`, `description`, `body`, kept in step with `skills`. |
| `skill_modules` | 4,202 | Which catalog module a skill belongs to, and its `status`: `selected` 99, `candidate` 4,054, `alternate` 48, `unfilled` 1. |
| `skill_links`, `tech_tags`, `mcp_*` | | Not used by the tools. |

`validation_status`: `valid` 785, `valid-with-warnings` 3,300, `invalid` 104.
Licences: mostly MIT (3,757) and Apache-2.0 (226), then 102 empty, and a few
MIT-0, MPL-2.0, AGPL and others.

The 99 `selected` skills are all MIT or Apache-2.0, all `valid` or
`valid-with-warnings`, and none is in `_quarantine/`. The quarantine folder
holds 1,334 skill folders, none of them in the registry's selected set.

### What the tools return

A skill is returned only when **all** of these hold:

1. `skill_modules.status = 'selected'` for at least one module. This is the
   vault's approved set: catalog slots matched and kept by the vault tools.
2. Its licence is in `allowed_licenses` in `devcrew.config.yaml` (MIT,
   Apache-2.0, BSD-3-Clause, CC-BY-4.0). Empty and unknown licences are refused.
3. `validation_status` is `valid` or `valid-with-warnings`. Never `invalid`.
4. It has no folder in `<data_dir>/_quarantine/` (matched by slug).

`vault.search_skills` runs an FTS5 query: the words of the query, each quoted,
joined with OR, ranked by `bm25`. The results are filtered by the four rules,
and the first 10 are returned. `vault.read_skill` looks the name up by slug
(or by name when the slug differs) under the same rules, and answers
`not_found` for anything else. So it cannot tell a quarantined or unlicensed
skill from one that does not exist.
