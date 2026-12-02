# Phase 2 result: the C# backend skeleton

Run on 2026-12-02. No API key was used and no model was called. No MCP server,
licence or catalog entry was changed. `m2-draft` was read only and not merged.

**Phase 2 is done.** All five whole-run scenarios go through the real API and the
fake worker process and produce the same events in the same order as the mock.
Reconnecting a stream loses nothing and repeats nothing. A restart keeps every
run's history and marks moving runs interrupted. The security tests pass, and
`scripts\test-all.ps1` is green (261.8 s).

The mock is still the web app's default backend. `VITE_API=real` switches it to
the API.

## Steps

| # | Step | Result | Commit |
|---|---|---|---|
| 0 | Settle the contract for the API (schema checks in C#, `Optional<T>`, `RunFailReason`, interrupted) | Done | `8d3e22e` |
| 1 | Architecture doc: ports, data folder, worker launch, endpoints, guards, logs | Done | `ce7002a` |
| 2 | API skeleton: SQLite (EF Core), append-only events, secrets, redacting JSON logs, worker supervisor in a job object | Done | `6f20d4c` |
| 3 | REST endpoints, internal worker endpoints, tool policy, run stream (WebSocket) | Done | `4c5200d` |
| 4 | Path confinement (`PathGuard`) | Done | `1378b22` |
| 5 | Fake Python worker that plays the mock's script; golden runs recorded from the mock | Done | `ee38c07` |
| 6 | Web client for the real API (`VITE_API=real`), reconnect with `afterSeq`, dev proxy | Done | `5adacf0` |
| 7 | `scripts\dev.ps1` | Done | `197a02b` |
| 8 | Test sweep added to `test-all` | Done | `db7de50` |

## "Done when", with the evidence

| Condition | Shown by |
|---|---|
| A full simulated run goes through the real API and the fake worker process, with the mock's events in the mock's order | `FakeWorkerTests.AWholeRunThroughTheApiAndTheWorkerPlaysTheMocksEvents` runs approve, reject-then-approve, reject-twice, stop-at-plan and heal-exhausted. Each starts the real Python worker under the supervisor and compares the stored events to `contracts/golden/*.json`. Those files are recorded from the web mock by `golden.test.ts`. Also checked by hand in the browser with `dev.ps1`, through plan, healing, review and Done |
| Reconnect loses and duplicates nothing | `ApiTests.StreamReplaysThenGoesLiveAndReconnectsWithoutGapsOrRepeats` (server), `stream.test.ts` (client: repeats dropped, gaps filled over REST, backoff), and Playwright real test 3 (reload mid-run, seq 1..n with no gaps, each activity step shown once) |
| Restart keeps history | `ApiTests.RestartMarksRunsInterruptedAndKeepsTheirEvents`, plus a page reload after Done in the browser check |
| Security tests pass | `SecurityTests` (below) |
| test-all is green | Last run: ALL PASSED in 261.8 s |

## Test counts

| Suite | Before Phase 2 | After |
|---|---:|---:|
| Vault (pytest) | 101 | 101 |
| Contracts schema (pytest) | 96 | **142** |
| C# (xUnit): Krevu.Contracts.Tests | 86 | **129** |
| C# (xUnit): Krevu.Api.Tests | none | **98** |
| Python worker (pytest: contracts and fake worker) | 88 | **148** |
| Vitest | 85 | **93** |
| Playwright on the mock | 23 | 23 |
| Playwright on the real API | none | **4** |

The C# total went from 86 to 227.

What the 98 API tests cover:

- **Unit:**
  - path confinement: `PathGuardTests`
  - tool policy: `ToolPolicyUnitTests`
  - body validation: `BodyValidationUnitTests` and `InvalidBodiesGet400`
  - seq: `ConcurrentEventsGetDistinctGaplessSeq` and `WorkerEventsGetIncreasingSeqAndMoveTheRun`. These need the database, so they run against the in-memory test server.
- **Integration** (WebApplicationFactory, in-memory secrets, a recording fake worker):
  - order and validation
  - gate resolve and reject
  - stop
  - WebSocket reconnect with `afterSeq`
  - restart → interrupted
  - the heal cap and the cost cap, which go through the real fake worker process over Kestrel
- **Security:**
  - `/internal/*` without the token, with a wrong token or with the wrong scheme → 401
  - with the right token but from a browser Origin → 403
  - another Origin (including `null` and look-alike hosts) → 403, with no CORS header
  - another Host → 400
  - after a key is stored, no response, log line, worker command or file in the data folder contains it, including error answers to bodies that carry it
- **Supervisor:**
  - start
  - restart after a crash
  - the worker ends with the API
  - a new token on every launch, never logged

## Web tests changed

No existing test was changed. New tests:

- `src/api/mock/golden.test.ts` records the mock's five golden runs. `UPDATE_GOLDEN=1` re-records them.
- `src/api/real/stream.test.ts` covers the reconnect logic.
- `e2e-real/real.spec.ts` and `playwright.real.config.ts` run the key end-to-end tests against the API:
  - setup saved on the server, and the key never returned
  - a whole run
  - reject with a reason
  - reload mid-run
  - stop

  The suite starts the API (which starts the worker) on port 5318 and the web app on port 4181. It uses a fresh temporary data folder and in-memory secrets.

The only changes to web source outside `src/api/` are from Step 0: `runView.ts` uses `RunFailReason`, and `RunPanel.tsx` gained the "Interrupted" title.

## Ports and data folder

| What | Where |
|---|---|
| API | `http://127.0.0.1:5317` (`KREVU_API_PORT`); listens on loopback only |
| Web dev server (`dev.ps1`) | `http://127.0.0.1:5173`; Vite forwards `/api` (WebSocket too) and `/health` to the API (`KREVU_API_URL`) |
| Worker | A free loopback port picked at each launch (`KREVU_WORKER_PORT`), plus a new token each launch (`KREVU_TOKEN`) |
| Data folder | `%LOCALAPPDATA%\Krevu` (`KREVU_DATA_DIR`): `krevu.db` (SQLite), `logs\api-yyyyMMdd.jsonl`, `projects\krevu-demo` |
| Secrets | Windows Credential Manager, as `Krevu/model-key/<id>`; in memory in tests |
| Allowed origins | 127.0.0.1 and localhost on 5317 and 5173 (`KREVU_ALLOWED_ORIGINS`) |
| Test-only | Playwright mock 4180; Playwright real API 5318 and web 4181; xUnit picks free ports |

To run it:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\dev.ps1
```

Options: `-ApiPort`, `-WebPort`, `-DataDir`, `-WorkerSpeed`.

## Anything unexpected

- **A real race in the contracts library, found by the tests.** `ContractSchemas` built its checking schemas lazily into one shared registry, and the registry is not thread-safe. When test classes ran in parallel, two first uses at once corrupted it: 21 tests failed with "Operations that change non-concurrent collections…" and "Overwriting registered schemas is not permitted". The API could hit the same race on two simultaneous first requests. Building now takes a lock, and built schemas are only read afterwards. After the fix there were 14 clean runs of the C# suite.
- **One unexplained failure.** One test-all run failed two C# tests at once:
  - `SupervisorTests.TheWorkerEndsWithTheApi`
  - `FakeWorkerTests.TheCostCapStopsTheRun`

  The quiet output showed no message. In 12 runs of the same command afterwards, and in the final test-all, it did not happen again. `test-all` now prints xUnit failure messages, so a repeat can be diagnosed. Both tests start Python processes, so a timing problem under load is the likely cause.
- **Cost cap.** As in the mock, the step that crosses the cap is still counted: cap $0.05, final cost $0.06. Then the run stops with `budget.reached` → `run.stopped(cost_cap)` → `run.failed`.
- **Symlinks need admin on this machine.** The path tests for links fall back to directory junctions, which are reparse points that `PathGuard` resolves the same way.
- **Monaco in the dev build.** On page unload, the dev server's console shows "TextModel got disposed before DiffEditorWidget model got reset". It comes from `@monaco-editor/react` under StrictMode, happens with either backend, and does not appear in the production build that Playwright tests.
- **Process notes.**
  - Step 7 (`dev.ps1` and a doc paragraph) was committed without its own test-all run. The full suite ran green in Step 8.
  - A stray `npx eslint` call during Step 6 downloaded eslint into the npm cache. The project's linter is oxlint, and nothing was installed into the project or globally.
  - A `vite preview` on port 4173, started at 20:21, was still running and was left alone.

## Decisions needed

1. **Make the screens' API interface async.**
   - The screens read synchronously, so the real client keeps a cache.
   - Three calls that must return a value use synchronous XHR: `chats.create`, `projects.add` and `projects.addDemo`.
   - This works locally, but it is a stopgap.
2. **Run actions without an endpoint yet.** In real mode these log a warning and do nothing:
   - pause and resume
   - stop healing
   - retry with a hint
   - roll back
   - edit a file mid-run
   - steer
   - raise the cap

   Which of these come in Phase 3?
3. **Chat housekeeping.** Rename, pin, archive, remove and restore only change the open tab. They need endpoints, or a `PATCH /api/chats/{id}`.
4. **Files edited in the editor** stay in the tab. Phase 2 has no endpoint that writes to a project folder, and the worker writes nothing.
5. **The model key at run start.**
   - The mock refuses to start a run without a key. The API does not check.
   - "Test key" says the key is saved but not checked with the provider.
   - Should the API check that a key exists before starting a run?
6. **Write gates** (`gateBeforeWrite`) are not played by the fake worker. Plan and review gates are.
7. **`run.stopped` vs `run.failed(stopped)`.** Both are emitted, as Step 0 decided. When should the screens move to `run.stopped` alone?
8. **Requests with no Origin header are accepted.** This covers curl, tests and the worker. Browsers always send Origin on cross-origin requests, so CSRF stays covered. Confirm this.
9. **Cost cap semantics.** Should the run stop when the next step *would* cross the cap, or after it does (as today, and as in the mock)?
10. **Interrupted runs** keep their events but cannot be resumed. Resuming is planned for Phase 3.
11. **"Reset demo data"** is not available against the real API.
