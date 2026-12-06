# Krevu

Krevu is a local coding workspace where a gated multi-agent crew plans changes, writes and tests code inside isolated Docker sandboxes, scans for security issues and licence obligations offline, and proposes reviewed changes for human approval before touching your project folder or local git branch.

## Core Principles

- **Human approval gates:** Nothing is written to a run without an approved plan (Gate 1), and nothing is copied to your project folder or committed to git without your approval of the diff (Gate 2).
- **Local and isolated by default:** The API binds `127.0.0.1` only. Build, test, database migration, security scan, and embedded IDE containers run offline (`--network none`), with network access allowed solely during Gate-1-approved `deps.install`.
- **Strict data boundaries:** Model keys reside in the OS credential store, never in prompts or logs. Project files, attachments, approval hints, and custom crew profile instructions are fenced as untrusted data.

## Quick Start (Windows / PowerShell)

1. Check prerequisites and install dependencies:
   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\install.ps1
   ```
   Pass `-NoStart` to prepare the environment without launching the UI immediately.

2. Start the API, worker, and web app together anytime:
   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\dev.ps1
   ```
   Open the printed URL (`http://127.0.0.1:5173`).

3. Run the verification suite (scripted model, zero live model spend):
   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\test-all.ps1
   ```

## Repository Layout

- `api/` — ASP.NET Core (.NET 10) API, EF Core SQLite store, Docker sandbox host, `PathGuard`, `ToolPolicy`, MCP host, reverse proxies.
- `worker/` — Python LangGraph agent runtime (`prompt_optimizer`, `architect`, `developer`, `qa`, `security`, `review`, `devops`).
- `web/` — React 19 + TypeScript + Vite web application (`Workspace`, `IDE`, `Costs`, `Crews`, `Settings`).
- `contracts/` — Canonical JSON Schemas and code generators for C#, TypeScript, and Python.
- `sandbox/` — Dockerfiles and offline runners (`extract`, `ide`, `scan`, `node`, `python`, `dotnet`).
- `eval/` — 10-task benchmark harness (scripted and live evaluation modes).
- `scripts/` — Setup, run, test, backup/restore, and uninstall scripts.
- `docs/` — User guide, operator guide, architecture, security review, decisions, and third-party licences.

## Documentation

- [User Guide](docs/user-guide.md) — First run, approval gates, costs, attachments, embedded IDE, and Crew Builder.
- [Operator Guide](docs/operator-guide.md) — Data directory, configuration profiles, logs, backups/restore, retention, and upgrading.
- [Final Security Review](docs/security-review-final.md) — Trust boundaries, controls, proving tests, and self-scan results.
- [Architecture Decisions](docs/decisions.md) — Recorded scope and design choices.
- [Third-Party Licences](docs/licences.md) — Recorded OSS licences across containers and dependencies.
