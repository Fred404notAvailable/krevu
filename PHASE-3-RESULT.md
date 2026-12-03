# Phase 3 result: the real worker, the first two agents and the model

Run on 2026-12-02 and 03. No API key was used and the model was never called;
every test uses the scripted model. No MCP server, licence or catalog entry
was changed.

**Phase 3 is done.**

- The Prompt Optimizer and the Architect run as real LangGraph nodes through
  the scripted model.
- The plan is validated, and Gate 1 works for approve, edit and reject.
- A run waiting at Gate 1 is approved after a worker or an API restart, and a
  mid-step run restarts from its last completed node.
- Cost is checked before every model call.
- The worker reads only through the API's gated read-only tools.
- The secret tests find the key nowhere.
- `scripts\test-all.ps1` is green (293 s).

## Steps

| # | Step | Result | Commit |
|---|---|---|---|
| 0 | Clean up what Phase 2 left open | Done | `8289b81` |
| 1 | The model client (scripted and DeepSeek) | Done | `00dc62b` |
| 2 | Cost control | Done | `f00706b` |
| 3 | The graph: checkpoints, resume, pause, raise the cap | Done | `c61b0d9` |
| 4 | Read-only tools in the API | Done | `9963cf0` |
| 5 | The Prompt Optimizer | Done | `6cbc92c` |
| 6 | The Architect and Gate 1 | Done | `47b41b1` |
| 7 | The key and the worker | Done | `62c7b24` |
| 8 | The optional live test | Done (written, not run, as asked) | `6cadbd0` |
| 9 | Tests in test-all | Done | `2d1f0e4` |

Two pieces landed earlier than their step:

- The **"raise the cap" command** (Step 2) needs the graph to continue a run,
  so it came with Step 3.
- The **two agents' code** came with Step 3, because the graph's nodes are
  the agents. Steps 5 and 6 added their focused tests, the docs and the
  Gate 1 edit path.

## Test counts

| Suite | Before Phase 3 | After |
|---|---:|---:|
| Vault (pytest) | 101 | 101 |
| Contracts schema (pytest) | 142 | **165** |
| C# Krevu.Contracts.Tests | 129 | **152** |
| C# Krevu.Api.Tests | 98 | **156** |
| Python worker (pytest) | 148 | **275** (+3 `live`, left out) |
| Vitest | 93 | 93 |
| Playwright on the mock | 23 | 23 |
| Playwright on the real API | 4 | **5** |

## The 15 C# runs (Step 0)

**15 of 15 passed** on the Step 0 code (`dotnet test Krevu.slnx`, run 15 times
in a row: 142 contract tests and 111 API tests each time).

Getting there found three real problems:

1. **The original flake was a bug in the supervisor, not in the tests.**
   - When the API shut down, `Process.Kill(entireProcessTree: true)` could
     throw `AggregateException` ("The handle is invalid") if a process in the
     worker's tree exited at the same moment.
   - That exception escaped `StopAsync`, so the shutdown failed. This is why
     `TheWorkerEndsWithTheApi` and `TheCostCapStopsTheRun` failed together in
     Phase 2.
   - The supervisor now catches it and falls back to a plain kill; the job
     object ends anything left.
2. **`NoResponseOrLogContainsTheKey` raced SQLite.** It listed the data folder,
   and SQLite removed its `-wal`/`-shm` files before the test opened them. A
   file that is gone can't hold the key, so the scan now skips it.
3. **The two named tests now wait on what they check** (the stop event and the
   run summary; the worker process's own exit) instead of fixed waits, and
   print the worker's output when they fail.

The first two batches showed 2 and then 1 failure; each was diagnosed and
fixed. A third batch was abandoned because I changed files while it ran. The
final batch, on the fixed code, passed 15 of 15.

## The vault registry (`docs/vault-access.md`)

- **The file.** `D:/krevu-vault/registry.db`, opened read-only (from
  `vault.data_dir`, or `KREVU_VAULT_DIR`).
- **What it holds.**
  - 4,189 skills with an FTS5 index (`skills_fts`).
  - Their text is in `skills.body`. The `path` column points outside the
    vault (`D:\UPS_project\DevCrew-Vault\...`), so the tools never read files.
  - `skill_modules.status`: `selected` 99, `candidate` 4,054, `alternate` 48,
    `unfilled` 1.
  - `validation_status`: valid 785, valid-with-warnings 3,300, invalid 104.
  - Licences: mostly MIT (3,757) and Apache-2.0 (226), 102 empty, a few AGPL,
    MPL and others.
  - `_quarantine/` holds 1,334 skill folders.
- **The 99 selected skills.** All are MIT or Apache-2.0, all valid or
  valid-with-warnings, and none is quarantined.
- **What the tools return.** Only skills that are selected in a module, carry
  an allowed licence (`allowed_licenses` in the config), are valid, and have
  no folder in `_quarantine/`. Anything else answers `not_found`, the same as
  a missing skill.

## Web tests that changed, and why

| Test | Why |
|---|---|
| `mockRunEngine.test.ts`, `mockContract.test.ts`, `golden.test.ts` | `chats.create`, `duplicate`, `summarize`, `projects.add` and `addDemo` are async now, so the tests `await` them; `resetDemoData` is optional. `golden.test.ts` also treats `run.stopped` as a run's end. |
| `fixtures.test.ts` | The exhaustive list of command types gained `pause_run`, `continue_run`, `raise_cap` and `recover_run`. |
| `contracts/golden/stop-at-plan.json`, `heal-exhausted.json` | Re-recorded from the mock: a stopped run ends with `run.stopped` (with `detail`) and no `run.failed` after it. The other three golden runs did not change. |
| `e2e-real/real.spec.ts` | New test 5 (plan from the real agents). The config now uses the graph engine and a fixed test vault. |

Other changed tests:

- `test_fake_worker.py`: `run.stopped` ends the run.
- `ApiTests`: a stop ends with `run.stopped`, and a write tool is denied
  rather than "needs approval".
- `UnitTests`: the Phase 3 tool table.
- `FakeWorkerTests` and `SupervisorTests`: the hardening above, and the
  scripted engine pinned for the golden runs.

## Ports and folders (new in Phase 3)

| What | Where |
|---|---|
| Worker checkpoints and cost ledger | `<data folder>/worker/checkpoints.db` (the API passes `KREVU_DATA_DIR`) |
| Model settings | `config/model.json` (docs/model.md) |
| Model mode | `KREVU_MODEL` = `scripted` (default) or `deepseek` |
| Worker engine | `KREVU_WORKER_ENGINE` = `graph` (default) or `fake` (the Phase 2 script) |
| Live test | `scripts\live-test.ps1`, needs `KREVU_DEEPSEEK_API_KEY` in the shell |

## Anything unexpected

- **Mangled characters from PowerShell.** Editing files with Windows
  PowerShell 5.1 (`Get-Content`/`Set-Content`) turned "·" into mojibake (an "A" with a circumflex before it) in two
  mock files and added byte-order marks to a few others. All were found and
  repaired before committing, and I no longer edit files that way.
- **LangGraph was already installed.** LangGraph 1.2.25 was in the worker's
  venv before this phase, though not in `requirements.txt`. It is now pinned
  there with every dependency (41 packages), from the venv's actual versions.
- **DeepSeek facts were re-checked on 2026-12-02** and match `docs/model.md`:
  `deepseek-flash`, $0.30 / $1.20 per million tokens at peak, half off-peak,
  peak Mon–Fri 01:00–04:00 and 06:00–10:00 UTC. Still unconfirmed: whether
  reasoning tokens are inside `completion_tokens` (it's a setting), and
  whether JSON mode works with thinking on (the Architect validates its answer
  either way).

## Decisions needed

1. **How the real agents compare with the golden runs.**
   - The mock's planning is narration with fixed costs and lines such as
     "Found Express 5". Real agents can't reproduce it.
   - For the Optimizer and the Architect, the comparison keeps the
     screen-relevant events: agents started and finished, `skills.selected`,
     the plan's version, files and content, and the gate. It leaves out their
     progress and log lines and every `cost.updated`. Everything after Gate 1
     must still match exactly.
   - The five Phase 2 scenarios through the API still run the Phase 2 script
     and match exactly.
   - Is this the comparison you want?
2. **Rejecting the plan: up to 3 plans.** The real Architect allows 3 plans
   (2 revisions); rejecting the third stops the run. The mock stops at the
   second rejection, so the `reject-twice` golden run differs on the graph
   engine by design.
3. **Editing the plan with the real backend means editing JSON.** The worker
   needs a structured plan, so with the real API the editor shows the plan as
   JSON. An invalid edit reopens the gate with the exact problems. The mock
   still edits Markdown. Should the editor get a structured form instead?
4. **The plan's cost estimate** assumes 12,000 output tokens per task at the
   current rate. It is a placeholder until real Developer agents give real
   numbers in Phase 4.
5. **Which key is used.**
   - The setup page still says "Anthropic API key", and the Settings list
     defaults to Anthropic (DeepSeek was added to the list).
   - With `KREVU_MODEL=deepseek` the API uses the newest key filed under
     DeepSeek, or else the newest key of any provider.
   - Should setup ask for a DeepSeek key, and should only DeepSeek keys count?
6. **Restarted steps can repeat events.** A node that did not finish runs again
   from its start after a restart, so its first events (for example
   `agent.started`) can appear twice in that run's history.
7. **Token counts are estimates.** Without a tokenizer, input tokens are
   counted as one per 3 UTF-8 bytes. That overestimates, which keeps the cost
   check on the safe side but can stop a run a little early near its cap.
8. **The scripted rest of the run is temporary.** Developer through DevOps,
   healing included, is still the fake worker's script
   (`graph/continuation.py`). "Stop healing" and "Retry with a hint" stay
   stubs until Phase 4.
9. **The live test has not been run.** Run it when you're ready:
   `scripts\live-test.ps1` with `KREVU_DEEPSEEK_API_KEY` set in the shell.
   It costs a few cents.
