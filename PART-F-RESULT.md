# Part F — The Crew Builder (`PART-F-RESULT.md`)

**Status:** Complete (F.1–F.4 verified on `main`)

## What Was Built

- **F.1–F.2 Versioned Crew Profiles & Hard Policy Ceilings:**
  - `api/Krevu.Api/Services/CrewProfileService.cs`: manages versioned JSON crew profiles in `<DataDir>/crew-profile.json` and records each run's active profile ID (`GET /api/runs/{id}/crew`).
  - Hard limits enforced across schema, save validation, `ToolPolicy.HandleAsync`, and Python `ToolGate`:
    - Per-agent `allowedTools` can **only narrow** built-in role permissions (`BuiltInTools` / `BUILTIN_AGENT_TOOLS`), **never widen** them.
    - Tool gate, cost caps, Plan/Review gates, `PathGuard`, and sandbox rules are locked and never editable via profiles.
    - Non-default instructions & skill hints are injected into `prompt_optimizer` and `architect` strictly inside fenced `<KREVU_DATA ... source="crew.profile">` blocks after system rules.
  - Endpoints: `GET /api/crew`, `PUT /api/crew`, `POST /api/crew/reset`, `POST /api/crew/dry-run`, `GET /api/runs/{id}/crew`.
  - Contract schema: added `CrewAgentOverride` & `CrewProfileOverride` to `contracts/schema/command.schema.json` and regenerated C#, TS, and Python contracts (`scripts\gen-contracts.ps1`).
- **F.3 $0 Scripted Dry Run & Crew Builder UI:**
  - `web/src/features/crews/CrewsPage.tsx` (wired at `/crews` replacing `CrewsStub`): displays each built-in agent, editable instructions (data hint only), narrow-only tool checkboxes, comma-separated skill hints, diff view vs. built-in baseline, one-click **Reset to built-in**, and **$0 scripted dry run** preview.
- **F.4 Tests:**
  - C# `api/Krevu.Api.Tests/PartFCrewBuilderTests.cs` (`2/2`): rejects tool widening/unknown roles/empty instructions, verifies disk versioning + diff + $0 dry run + per-run profile tracking + runtime tool ceiling + `PathGuard` resistance to override prompts + reset.
  - Python `worker/tests/test_part_f_crew_builder.py` (`2/2`): verifies `ToolGate` never widens past `BUILTIN_AGENT_TOOLS`, honors narrowing before reaching API, and fences profile instructions as `<KREVU_DATA>`.
  - Web `web/src/features/crews/crews.test.tsx` (`1/1`): verifies Crew Builder route rendering, narrowing diff, widen rejection, $0 dry run, and reset.

## Verification (`scripts\test-all.ps1`)

- All 13 suites passed (`ALL PASSED in 797.4 s`):
  - Encoding check pass, Vault 101/101, Contracts schema 217/217, CI workflow check 7/7
  - C#: `Krevu.Contracts.Tests` 204/204, `Krevu.Api.Tests` 404/404 (`PartFCrewBuilderTests` 2/2)
  - Python: `worker` 443 passed (+6 live deselected), Eval harness 43/43
  - Web: typecheck pass, lint 0 warnings/0 errors, Vitest 143/143 (30 files), Playwright 25/25, Playwright (real API) 10/10
  - Evaluation batch (scripted): 9 pass, 1 partial, 0 fail ($0.0133) with built-in crew intact.
