# Part E — Smarter Runs (`PART-E-RESULT.md`)

**Status:** Complete (E.1–E.8 verified on `main`)

## What Was Built

- **E.1 Existing-project map & read-only search** (`491c1ed`):
  - `architect.map_existing_project` maps existing projects before coding using `fs.search` (`ReadOnlyTools.SearchText`, ignoring `.git`/secrets) and emits `PROJECT_MAP.md` saved via `/internal/runs/{id}/project-map` and inspectable/promotable to `KREVU.md` via `/api/runs/{id}/project-map` and `/api/runs/{id}/project-map/save-notes`.
- **E.2 Test-first mode** (`491c1ed`):
  - `StartRunRequest.testFirst` -> `RunState.test_first` adds the `test_first` graph node to produce a failing QA baseline before `develop` runs. Exposed as the **Test-first** toggle (off by default) in `PromptBox.tsx`.
- **E.3 Offline dependency & licence checks** (`491c1ed`):
  - `config/licences.json`, `sandbox/scan/krevu-scan` (`collect_licences`), and `LicencePolicy.cs` classify permissive vs. copyleft/unknown licences offline in `SecurityScan.Normalise` and surface notices at Gate 1 (`architect.markdown`) and Gate 2.
- **E.4 Approval learning (opt-in, local-only)**:
  - `ApprovalLearningService.cs` persists `{ Kind, Decision, Skills, At }` outcomes locally under `db.Settings` (`RowKey = "approval-learning"`) only when `Settings.LearnFromApprovals` is enabled (off by default). Never stores file contents or prompts.
  - `RunService.StartAsync` forwards compact `approvalHints` to `prompt_optimizer.run`, fenced as `<KREVU_DATA ... source="approval.history">`. Clearable anytime via `DELETE /api/learning` or Settings -> Approvals -> **Clear learned hints**.
- **E.5 Database & documentation tools**:
  - `db.migrate` in `WorkTools.cs` runs Python `sqlite3` migrations inside the offline sandbox against relative `.db`/`.sqlite`/`.sqlite3` files and records applied IDs in `_krevu_migrations`.
  - `docs.write` is confined strictly to `README.md` or `API-NOTES.md` and applies `SecretMask.Text`.
- **E.6 Sandbox pre/post hooks**:
  - `HookService.cs` manages hooks strictly through Settings (`GET/POST /api/settings/hooks`, `DELETE /api/settings/hooks/{id}`) and rejects denied/network commands via `WorkTools.Denied`.
  - `ToolPolicy.cs` runs matching pre/post hooks inside `--network none`; hook failures never modify `ToolPolicy` decisions or bypass gates.
- **E.7 Optional Second Opinion & Docs generation**:
  - `StartRunRequest.secondOpinion` & `generateDocs` (checkboxes **Second opinion** and **Docs** in `PromptBox.tsx`, both off by default) optionally trigger a second review check in `runner.py` and write/export `API-NOTES.md` via `docs.write`.
- **E.8 Deterministic history compaction**:
  - `compact_history` in `worker/krevu_worker/agents/context.py` deterministically compacts long message lists while preserving the system prompt, plan summary & task IDs, loop counters, and every gate decision verbatim.

## Verification (`scripts\test-all.ps1`)

- All 13 suites passed (`ALL PASSED in 821.5 s`):
  - C#: `Krevu.Contracts.Tests` 204/204, `Krevu.Api.Tests` 402/402 (`PartESmarterRunsTests` 5/5)
  - Python: `worker` 441 passed (+6 live deselected, including `test_part_e_step2.py` 4/4), Vault 101/101, Contracts schema 217/217, CI workflow check 7/7, Eval harness 43/43
  - Web: typecheck pass, lint 0 warnings/0 errors, Vitest 142/142 (29 files), Playwright 25/25, Playwright (real API) 10/10
  - Scripted evaluation: 9 pass, 1 partial, 0 fail ($0.0133)
