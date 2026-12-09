# Part B Result — The Embedded IDE

Part B of `krevu-final-prompt.md` is complete on `main`, and work stops here as instructed pending approval before Part C.

## Step Status Table

| Step | Summary | Commit | Status |
| :--- | :--- | :--- | :--- |
| Step B1 | Pinned Open VSX extensions (`nromanov.dotrush` MIT for C#, `detachhead.basedpyright` MIT for Python, built-in TypeScript), built-in zero-dep `krevu-assist` extension, Krevu dark theme settings, stdio `krevu-ide-api-agent` bridge, `--extensions-dir /opt/krevu-extensions` lock-down | `1c66d77` | Done |
| Step B2 | Added optional `ideCompletionEnabled` contract + Settings field (off by default), gated worker completion endpoint (`/ide/complete` with `max_tokens=128`, `thinking=False`, pre-call `CostTracker` cap check, `KREVU_DATA` fence prompt-injection protection), bidirectional IDE/agent sync (`IdeSyncService`), `/tmp/.krevu-ide.token` (`0600`) + `/tmp/.krevu-agent-edited.json`, conflict pause (`run.paused` `user-edit`), and Developer prompt awareness (`user.edited` as data) | `85d1763` | Done |
| Step B3 | Added Workspace `IDE` tab (`IdePanel.tsx`, calm caption `"VS Code, running in the sandbox. Edits the sandbox copy."`) while preserving Monaco for Plan, Editor, and Gate 2 Diff; added Settings `IDE ghost-text completion` toggle, Vitest coverage (`ideTab.test.tsx`), and real-API Docker Playwright test (`ide-spike.spec.ts`) | `4ba079f` | Done |

## Test Counts (After Step B1 Baseline vs. Final Step B3)

All suites were executed via `scripts\test-all.ps1` with Docker running and `git` on `PATH` using the scripted model only (never live paid runs):

| Suite | Step B1 / Start Baseline | Step B3 Final | Result |
| :--- | :--- | :--- | :--- |
| Encoding check | Pass (0 errors) | Pass (0.3 s) | Passed |
| Vault tests (`pytest`) | 101 passed | 101 passed (5.8 s) | Passed |
| Contracts schema (`pytest`) | 217 passed | 217 passed (4.6 s) | Passed |
| CI workflow check | 7 passed | 7 passed (1.3 s) | Passed |
| C# `Krevu.Contracts.Tests` | 204 passed | 204 passed (1 s) | Passed |
| C# `Krevu.Api.Tests` | 389 passed | **392 passed** (+3) (223.9 s total C#) | Passed |
| Python worker (`pytest`) | 429 passed, 6 deselected | **434 passed**, 6 deselected (+5) (33 s) | Passed |
| Eval harness (`pytest`) | 43 passed | 43 passed (1.3 s) | Passed |
| Web typecheck + lint | 0 errors / 0 warnings | 0 errors / 0 warnings (1.7 s) | Passed |
| Vitest | 137 passed (26 files) | **139 passed** (27 files, +2) (1.7 s) | Passed |
| Playwright (mock API) | 25 passed | 25 passed (178.3 s) | Passed |
| Playwright (real API + Docker) | 9 passed | **10 passed** (+1) (170.3 s) | Passed |
| Evaluation batch (scripted) | 9 pass, 1 partial, 0 fail | 9 pass, 1 partial, 0 fail (`$0.0132`, 196.9 s) | Passed |

- **Docker tests:** Ran cleanly in both C# (`Category=Docker`) and real-API Playwright (`ide-spike.spec.ts` Parts A & B), leaving zero orphan sandbox or IDE containers after run stop.
- **git tests:** Ran cleanly (`Category=Git`, stack and graph runs).

## Recorded Licences (`docs/licences.md`)

1. `nromanov.dotrush` (`26.11.307`) — MIT (Open VSX, verified against `JaneySprings/DotRush`, SHA-256 `daaed53ff0d8de2bd2e7feeea845a4bfe40790800969657b8dbd6a311378e1d3`, VSIX `45,513,191` bytes). Rejected `muhammad-sammy/csharp` because its license pointed to `RuntimeLicenses/license.txt`.
2. `detachhead.basedpyright` (`1.40.2`) — MIT (Open VSX, verified against `DetachHead/basedpyright`, SHA-256 `9c87b0b992714ca2f98cb7e98bda621612f0ee96121a8e77ee7fcccce2f351`, VSIX `6,433,623` bytes).
3. Built-in TypeScript language features in `code-server` — MIT.
4. `krevu.krevu-assist` — In-repo MIT extension (`sandbox/extensions/krevu-assist/`), zero external npm runtime dependencies.

## Tests Added or Extended (Zero Relaxed Existing Assertions)

- `worker/tests/test_ide_complete.py` (5 tests): verifies `max_tokens <= 128`, `thinking=False`, zero tools, pre-call cost cap refusal (`CapReached`), secret masking, `KREVU_DATA` nonce fencing against injected comments inside prefix/suffix, and `user.edited` file list forwarding into `developer.brief`.
- `api/Krevu.Api.Tests/IdeSyncAndCompletionTests.cs` (3 tests): verifies `ideCompletionEnabled` defaults to `false`, pre-call cost cap block (`402`), secret masking, path normalization/traversal blocking, `user.edited` events & `TakeUserEditsForAgent`, and a real Docker + worker end-to-end test validating `/tmp/.krevu-ide.token` isolation, missing model key in IDE env, `127.0.0.1:8081` agent bridge (`401`/`403`/`200`), comment injection refusal, `/tmp/.krevu-agent-edited.json` marker, dirty-file conflict pause (`run.paused` reason `user-edit`), and zero leftover containers.
- `api/Krevu.Api.Tests/IdeSpikeTests.cs` (extended in Step B1): verifies `--extensions-dir /opt/krevu-extensions` lists all 3 extensions and refuses runtime extension installation.
- `web/src/features/workspace/ideTab.test.tsx` (2 tests): verifies Settings `IDE ghost-text completion` off-by-default toggle and Workspace `IDE` tab rendering alongside Monaco `Plan`, `Editor`, and `Diff`.
- `web/e2e-real/ide-spike.spec.ts` (extended in Step B3): real-API Docker Playwright test exercising Settings `IDE ghost-text completion` toggle, Workspace `IDE` tab mounting same-origin code-server workbench, calm caption, and Monaco `Diff` at Gate 2.

## Unexpected Findings During Implementation

- `code-server` does not automatically register an unpacked extension directory placed under `/opt/krevu-extensions`; packing `krevu-assist` into a `.vsix` during Docker build and running `--install-extension` fixed registration while preserving runtime `--read-only` root refusal of additional installs.
- `krevu-ide-api-agent` passes the session token in the top-level JSON `"token"` property over NDJSON stdio; updating `IdeProxy.AgentPump` to accept both top-level `"token"` and `x-krevu-ide-token` header entries resolved container-to-API bridge authentication cleanly.
- Running `KREVU_DEEPSEEK_API_KEY` mutation tests concurrently with `NoRealKeyTests` caused intermittent parallel contamination; putting `[Collection("ProcessEnvironment")]` on `IdeSyncAndCompletionTests` isolated environment-variable tests properly.

## Decision / Open Items

- **Part B complete — stopped before Part C.** Awaiting explicit instruction from the user before beginning Part C.
