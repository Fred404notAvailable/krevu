# Final Security Review (`docs/security-review-final.md`)

This document reviews every trust boundary in Krevu, the threat at that boundary, the implemented control, and the automated test proving the control. It also records findings from running the offline scanner suite over the Krevu repository itself.

## 1. Trust Boundaries

### 1.1 Browser -> API (`http://127.0.0.1:5317`)

- **Threats:** Cross-site request forgery (CSRF), cross-origin WebSocket hijacking, unauthorized local browser access when locked, arbitrary filesystem reads/writes outside registered project folders, secret exfiltration.
- **Controls:**
  - `Guards.cs` binds `127.0.0.1` only and enforces strict `Origin` allow-listing on HTTP requests and WebSocket upgrades (`KREVU_ALLOWED_ORIGINS`).
  - Optional single-user `PasscodeService.cs`: PBKDF2-SHA256 (`210,000` iterations, 16-byte per-install random salt, constant-time compare), exponential backoff lockout after failed guesses (`>= 5` -> `429`), 12-hour expiring session cookie/token checked across `/api/*`, WebSocket streams, `/ide/*`, and `/api/runs/*/preview/*`. CLI-only recovery via `--reset-passcode`.
  - `ProjectFilesService.cs` + `IPathGuard` (`PathGuard.cs`) confine every read/write/rename/move/delete inside the registered project folder and block `.git`, `.env`, private keys, symlink escapes, Windows device names, and `..`.
- **Proving Tests:**
  - `api/Krevu.Api.Tests/SecurityTests.cs` (`Origin` / CSRF checks)
  - `api/Krevu.Api.Tests/PartDPasscodeTests.cs` (passcode off by default, session enforcement, lockout, expiry, hash-only storage, `--reset-passcode`)
  - `api/Krevu.Api.Tests/PartCFeatureTests.cs` (project file confinement & secret blocking)
  - `api/Krevu.Api.Tests/PartHDataSafetyAndSecurityTests.cs` (`TrustBoundaries_RejectForeignOriginAndUnauthenticatedWorkerCalls`)

### 1.2 API -> Worker (`POST /internal/*`, Worker Subprocess)

- **Threats:** Spoofed internal commands/events, unauthorized worker tool invocation, prompt-injection or custom crew profiles widening tool permissions or altering policy.
- **Controls:**
  - Per-process random bearer token (`WorkerToken`) required by `Guards.cs` on all `/internal/*` routes; failed/missing tokens return `401`.
  - Strict JSON Schema contracts (`contracts/schema/*.schema.json`) validated in C# and Python Pydantic (`extra='forbid'`).
  - The API owns all persistent state, secrets, cost accumulation, `ToolPolicy` decisions, `ApprovalRule` matching (can never override `Denied` or enable network), `HookService` execution, and `CrewProfileService` validation.
  - `ToolGate` in `worker/krevu_worker/tools.py` AND `ToolPolicy.cs` enforce `BUILTIN_AGENT_TOOLS` intersection ceilings so crew profiles can only narrow tools, never widen them.
- **Proving Tests:**
  - `api/Krevu.Api.Tests/WorkerAuthTests.cs`, `api/Krevu.Api.Tests/PartHDataSafetyAndSecurityTests.cs`
  - `api/Krevu.Api.Tests/PartFCrewBuilderTests.cs`, `worker/tests/test_part_f_crew_builder.py`
  - `api/Krevu.Api.Tests/ContractRoundTripTests.cs`, Python contract schema suite (`217` tests)

### 1.3 API -> Docker (Sandbox, Terminal, Offline Scanners)

- **Threats:** Container network exfiltration during builds/tests/hooks, dependency confusion/typosquatting via `deps.add`, host workspace tampering, container escape/privileged execution, resource exhaustion.
- **Controls:**
  - Every run container launches via `DockerCli.cs` / `SandboxService.cs` with `--network none` for editing, `check.run`, `test.run`, `db.migrate`, `krevu-scan`, and Settings hooks.
  - Temporary allow-listed bridge (`krevu-egress-*` removed right after command completion) exists only for `deps.install` on packages explicitly approved at Gate 1 (`WorkTools.FindPackage`: exact version match and `OneEditApart` look-alike rejection).
  - Runs happen against an isolated sandbox copy, never directly on the host project folder; host updates happen only via `sandbox.export` after explicit human Gate 2 approval.
- **Proving Tests:**
  - `api/Krevu.Api.Tests/WorkToolsTests.cs`, `api/Krevu.Api.Tests/SandboxTests.cs`
  - `api/Krevu.Api.Tests/SecurityScanTests.cs`
  - `api/Krevu.Api.Tests/PartESmarterRunsTests.cs` (`HookService`, `db.migrate`, `docs.write`)

### 1.4 Embedded IDE & Live Preview Proxies (`/ide/*`, `/api/runs/{id}/preview/*`)

- **Threats:** Unauthenticated local access to `code-server` or live preview app, XSS/CORS leaks into Krevu session, race conditions between human IDE edits and agent edits.
- **Controls:**
  - Same-origin reverse proxies (`IdeProxy.cs` & `SandboxService.StartPreviewBridge`) require per-session random tokens, check `Origin`, and pass the active passcode session check when enabled.
  - Bound to localhost ephemeral ports with container-local teardown on run stop/finish.
  - `IdeSyncService.cs` pauses active agent writes on IDE dirty state and refuses agent overwrites on human-edited files until synchronized.
- **Proving Tests:**
  - `api/Krevu.Api.Tests/IdeSyncAndCompletionTests.cs`
  - `api/Krevu.Api.Tests/PartCFeatureTests.cs`
  - `web/e2e-real/ide-spike.spec.ts`

### 1.5 Attachment Extraction, Project Mapping & Prompt Fencing

- **Threats:** Zip bombs, SSRF/external macro execution in Office/PDF attachments, reading `.env` or secret files via `@mention` or project search, prompt injection overriding agent instructions.
- **Controls:**
  - `AttachmentService.cs`: size (`20 MiB`), count (`10`), and MIME allow-list checks; extraction runs inside offline `--network none` `krevu-sandbox-extract` container (`defusedxml`, bounded output).
  - `MentionService.IsSecretPath` and `ReadOnlyTools.SearchText` skip `.git` and secret-like files/patterns.
  - `as_data(source, text, nonce)` and `data_rule(nonce)` wrap untrusted file text, attachment text, search matches, approval hints, and crew profile instructions in per-run random `<KREVU_DATA nonce>` fences after system instructions.
- **Proving Tests:**
  - `api/Krevu.Api.Tests/AttachmentTests.cs`, `api/Krevu.Api.Tests/MentionTests.cs`
  - `worker/tests/test_security.py`, `worker/tests/test_part_e_step2.py`, `worker/tests/test_part_f_crew_builder.py`

### 1.6 MCP Host (`McpHost` / `McpGatePolicy`)

- **Threats:** Arbitrary MCP server execution, pre-Gate-1 network/browser probing, external URL navigation during visual check, unbounded response payloads.
- **Controls:**
  - Only human-approved Vault registry entries run, strictly inside the sandbox container alongside the dev server, allowed only post-Gate-1 (`DecideMcp`), and restricted to sandbox `localhost:<port>` targets with capped response/image storage (`McpGatePolicy.cs`).
- **Proving Tests:**
  - `api/Krevu.Api.Tests/McpTests.cs`, `vault-tools/tests/test_mcp_loader_and_config.py`

### 1.7 Git Operations (`GitTools`)

- **Threats:** Silent commits to main branch, credential prompts or pushes to remote origins, force history rewriting on undo, leaking secrets in commit bodies.
- **Controls:**
  - Zero `git push`, `git fetch`, or remote mutations anywhere in Krevu.
  - Commits run only after Gate 2 approval by `devops` on dedicated `krevu/run-<id>` branches (`GitTools.cs`), using Krevu's configured author, with non-force revert-branch undo (`RevertRunBranchAsync`).
- **Proving Tests:**
  - `api/Krevu.Api.Tests/GitToolsTests.cs`, `api/Krevu.Api.Tests/PartCFeatureTests.cs`

### 1.8 Credential Store & Secret Redaction

- **Threats:** API keys leaking into SQLite, logs, events, generated docs, git commits, or API responses; zip-slip during backup restore.
- **Controls:**
  - Keys are stored via `ISecretStore` (OS credential store: Windows DPAPI/Credential Manager) under `Krevu/model-key/<id>`; `GET /api/settings` returns masked metadata only (`key: ""`).
  - `Redactor.cs` / `SecretMask.cs` / Python `secrets.mask` scrub secret-shaped tokens across logs, `ToolAudit`, `PROJECT_MAP.md`, `API-NOTES.md`, and error messages.
  - `DataSafetyService.RestoreBackup` & `scripts/restore.ps1` validate every archive entry path against traversal before extraction.
- **Proving Tests:**
  - `api/Krevu.Api.Tests/KeyHandoffTests.cs`, `api/Krevu.Api.Tests/PartHDataSafetyAndSecurityTests.cs`
  - `api/Krevu.Api.Tests/SecretsTests.cs`

## 2. Repository Self-Scan Results (`krevu-sandbox-scan`, OSV DB `2026-12-03T22:04:54Z`)

Running offline scanners over clean production source (`api/Krevu.Api`, `worker/krevu_worker`, `web/src`, `web/package-lock.json`, `worker/requirements.txt`) plus full git history:

- **Semgrep (`krevu.yaml` + default rules):** `0` findings across `api/Krevu.Api`, `worker/krevu_worker`, `web/src`.
- **Gitleaks (production code):** `0` findings. *(Note: full-repo working-tree scan detects 13 synthetic dummy strings inside test fixtures in `GitToolsTests.cs`, `KeyHandoffTests.cs`, `SecurityScanTests.cs`, `test_fake_worker.py`, `test_security.py`, `test_mcp_loader_and_config.py` used specifically to assert secret redaction.)*
- **Gitleaks (full git history, ~18.99 MB diff):** `0` leaks found.
- **OSV-Scanner (offline DB `2026-12-03`):**
  - `worker/requirements.txt` and `api/Krevu.Api`: `0` vulnerabilities reported.
  - `web/package-lock.json`: `2` transitive packages listed:
    - `dompurify@3.4.15` (transitive dependency of `monaco-editor@0.57.0`): `GHSA-6688-9rhm-gjv2`, `GHSA-c6gr-qvv4-5v3f`, `GHSA-cg2g-xh64-v4q7`, `GHSA-mrv2-3pqr-j5jr`, `GHSA-p98j-92pf-mc4p`, `GHSA-qm7q-q8h9-jg8q`. Krevu does not invoke DOMPurify directly on untrusted HTML; monitor upstream `monaco-editor` releases.
    - `ws@8.22.2` (transitive dev-only dependency of `puppeteer-core@25.16.0`): `GHSA-37g9-w4hg-h9qr`. Not bundled into the browser runtime.
