# Part A result: sandboxed IDE spike (`Go`)

Part A evaluated embedding `coder/code-server` (compared against `gitpod-io/openvscode-server`) inside Krevu's per-run Docker sandbox (`krevu-sandbox-ide`) behind an authenticated HTTP + WebSocket reverse proxy (`IdeProxy`), measured its resource footprint, proved host immutability and sandbox isolation, and verified rendering inside a real Chromium iframe on Krevu's origin. **Recommendation: Go** (awaiting your decision to proceed to Part B).

All checks ran on the scripted model (`scripts\test-all.ps1` passed after the final code change; no live API key or live script ran).

## Steps

| Step | What | Result |
|---|---|---|
| 1 | Read `PHASE-7-RESULT.md`, `PHASE-8-RESULT.md`, `docs/sandbox.md`, `docs/mcp-host.md` and wrote `docs/ide-spike.md` + `docs/decisions.md` | Done |
| 2 | Built pinned image `krevu-sandbox-ide` (`coder/code-server` v4.146.0, SHA-256 `cf7e82ca...`) after comparing primary repos/licences of `gitpod-io/openvscode-server` and `coder/code-server`; recorded permissive licences in `docs/licences.md` | Done |
| 3 | Implemented `SandboxService.EnsureIdeAsync` (`--network none`, `--read-only`, `--cap-drop ALL`, `no-new-privileges`, uid `1000:1000`, zero host mounts/ports) and `IdeProxy` (per-session 256-bit token, `Origin` & `Sec-Fetch-Site` validation, HTTP + WebSocket proxy over `docker exec -i krevu-ide-bridge`) | Done |
| 4 | Proved via `IdeSpikeTests`: SHA-256 host hashes unchanged before/after sandbox edit; terminal runs as `krevu` with outbound network failing; zero host paths/secrets leaked; containers and tokens die on run stop | Done |
| 5 | Measured image size (`1,509,191,068` bytes / ~1.41 GiB), warm startup (`994–2,130 ms`), ready memory (`58.1–99.15 MiB` / `2 GiB`), and real Chromium iframe rendering (`e2e-real/ide-spike.spec.ts`, `.monaco-workbench` visible in `10.4 s` end-to-end) | Done |
| 6 | Recorded **Go** recommendation in `docs/ide-spike.md` and stopped before Part B for your approval | Done |

## Test counts

| Suite | Before Part A | After Part A |
|---|---|---|
| Vault (pytest) | 101 | 101 |
| Contracts schema | 217 | 217 |
| CI workflow check | 7 | 7 |
| C# contracts | 204 | 204 |
| C# API | 388 | 389 |
| Python worker | 429 (+6 live, deselected) | 429 (+6 live, deselected) |
| Eval harness | 43 | 43 |
| Vitest | 137 | 137 |
| Playwright, mock | 25 | 25 |
| Playwright, real API | 8 | 9 |
| Scripted evaluation batch | 9 pass, 1 partial ($0.0132) | 9 pass, 1 partial ($0.0132, 0 fail, 0 skipped) |

Full suite run after all code edits: `ALL PASSED in 830.7 s` (Docker tests and git tests ran).

## Which Docker and git tests ran

- All existing Phase 4–8 Docker and git tests ran and passed cleanly.
- New Part A Docker tests:
  - `IdeSpikeTests.IdeRunsInIsolatedSandboxProxiedWithTokenAndOriginDiesWithRunAndMeasuresResources`: exercises real Kestrel HTTP + WebSocket proxying into `krevu-ide-<runId>` (`code-server` v4.146.0), `401` on missing/wrong token, `403` on foreign `Origin` / `Sec-Fetch-Site: cross-site`, `docker port` empty, `docker inspect` sandbox policy checks, outbound `fetch` blocked inside terminal under `--network none`, SHA-256 directory comparison before/after sandbox `/workspace` edits, secret/host-path absence across inspect/env/HTML/logs, and teardown + token revocation upon `/stop`.
  - Playwright real API `e2e-real/ide-spike.spec.ts`: embeds `code-server` inside a real Chromium same-origin `<iframe>` via `/api/runs/{id}/ide/session`, confirms `.monaco-workbench` mounts cleanly with `frame-ancestors` header, and stops cleanly.

## Licences recorded (`docs/licences.md`)

- `coder/code-server` **`4.146.0`**: **MIT** (verified directly from `coder/code-server` `LICENSE` on GitHub; latest release `v4.149.0` on 2026-12-06, pinned release `v4.146.0` on 2026-11-20).
- Compared alternative `gitpod-io/openvscode-server` (`openvscode-server-v1.109.5`, released 2026-02-20, last push 2026-09-24): **MIT** (`LICENSE.txt`), not used due to ~9.5-month release gap.
- Phase 8 pinned Python extraction dependencies (`pypdf`, `python-docx`, `openpyxl`, `python-pptx`, `defusedxml`, `lxml`, `pillow`, `et-xmlfile`, `typing-extensions`, `XlsxWriter`) also consolidated into `docs/licences.md`.

## Changed tests

- No existing tests or goldens changed. Added `api/Krevu.Api.Tests/IdeSpikeTests.cs` and `web/e2e-real/ide-spike.spec.ts`.

## Unexpected

- **`code-server` WebSocket close behavior:** connecting a test `ClientWebSocket` without VS Code's `reconnectionToken` query parameter caused `code-server` to drop the raw socket after HTTP `101 Switching Protocols` without sending a WebSocket Close frame; additionally, `IdeProxy.Pump` needed `WebSocketState.CloseReceived` in its destination-state guard and `krevu-ide-bridge` needed natural EOF draining (removing `process.exit(0)` on `sock.close`) so WebSocket close frames flush before exit.
- **Stop during active iframe session:** stopping a run mid-session tears down `krevu-ide-<runId>` immediately, closing the active Vite WS proxy tunnel cleanly on teardown (`write ECONNABORTED` logged harmlessly by Vite dev proxy after test assertion).

## Needs your decision

1. **Go/No-Go for Part B:** Part A is **Go** — confirm if you want to proceed with Part B (`continue with Part B` to build the workspace IDE tab, bidirectional file sync, optional gated completion extension, and pinned Open VSX language extensions for C#, TypeScript, and Python), or switch to the Monaco-only + Part C file endpoints fallback.
2. **Recorded defaults (`docs/decisions.md`):** confirm the recorded defaults (optional local passcode off by default, multi-user accounts out of scope, container-only terminal, C#/TS then Python language servers, pending MCP servers & skill swaps listed rather than auto-applied).
