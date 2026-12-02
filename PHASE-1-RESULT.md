# Phase 1 result: the shared contract

Run on 2026-12-02. No API key was used and no model was called.

**Phase 1 is done.** The schema in `contracts/schema/` is the only place a
message is defined; TypeScript, C# and Python are generated from it; every
fixture passes in all three languages; the drift check is green; the web app
shows seven agents with all existing tests passing; and `scripts\test-all.ps1`
is green.

## Steps

| # | Step | Result | Commit |
|---|---|---|---|
| 1 | Read what exists: `docs/contracts.md` | Done | `a159a3c` |
| 2 | Schema as the source of truth; TypeScript generated | Done | `7969250` |
| 3 | Extend the contract (agents, plan, events, commands, tool calls) | Done | `fac40b2` |
| 4 | Generate TypeScript, C# and Python | Done | `67b4541` |
| 5 | Fixtures and contract tests | Done | `dd2855c` |
| 6 | Web app on the new crew and events | Done | `a886e9e` |
| 7 | `test-all.ps1` runs every step | Done | `6fa320f` |

## Generators

| Language | Generator | Why |
|---|---|---|
| TypeScript | json-schema-to-typescript 15.0.4 (web dev dependency) via `contracts/gen/gen_ts.mjs` | Tested: unions are plain TypeScript unions with literal `type`s that narrow in a `switch`; the schema files are merged first so shared types are declared once |
| Python | datamodel-code-generator 0.106.0 (pinned in `worker/requirements-dev.txt`), Pydantic v2 | Tested: `Field(discriminator='type')` on every union, `extra='forbid'`, and times kept as the exact ISO text so messages round-trip unchanged |
| C# | Our own `contracts/gen/gen_csharp.py` into `api/Krevu.Contracts` (net10.0, System.Text.Json) | NSwag/NJsonSchema 14.8 was tested and failed: it cannot resolve 2020-12 `$defs` references across files and has no `oneOf` unions. Quicktype could not be tested (running a downloaded package was blocked here). The prompt allows hand-written C#; a small generator is better, because the drift check then covers C# too. Records, `[JsonPolymorphic]` on `type`, `[JsonRequired]`, string enums |

Details and the reasons for every contract decision: `docs/contracts.md`.

## Test counts

| Suite | Before Phase 1 | After |
|---|---:|---:|
| Vault (pytest) | 101 | 101 |
| Contracts schema (pytest: meta-schema, fixtures, drift) | none | **96** |
| C# contracts (xUnit) | none | **86** |
| Python contracts (pytest) | none | **88** |
| Vitest | 71 | **85** (71 + 7 plan rules + 3 fixtures through the types + 4 mock-against-schema) |
| Playwright | 23 | 23 |

Fixtures: 57 valid (every one of the 34 events, 3 commands, 4 tool messages,
the plan, run summary, project, attachment) and 27 invalid (missing field,
wrong type, wrong value, unknown `type`, extra field, wrong version, plans with
parallel tasks writing one file, a cycle, an unknown dependency, no tasks).

## Web tests and screenshots that changed, and why

Every change follows the contract (step 2) or the new agent names (steps 3 and 6).

| File | Change | Why |
|---|---|---|
| `src/api/mock/mockRunEngine.test.ts` | Envelope test: `at` is an ISO string and `contractVersion` is 1 (was: `at` is a number) | Step 2 wire rules |
| `src/api/mock/mockRunEngine.test.ts` | Parallel build: Developer running with subagents `db` and `api_backend` (was: API, DB and Auth dev running) | New agents |
| `src/features/workspace/feed.test.ts` | Groups by Developer subagent (was: by `apiDev`, `dbDev`) | New agents |
| `e2e/m1.spec.ts` test 2 | `data-step` `build` → `developer`, `tests` → `qa`; the graph check looks for subagents `db` and `api_backend`; **new:** the strip is not clipped at 1440 px | New agents; the clipping check caught a real overflow (below) |
| `e2e/m1.spec.ts` test 5 | Feed group `API dev` → `API developer` | New agents |
| `e2e/m1.spec.ts` tests 6 and 10b | `data-step` `build` → `developer`; **new in 10b:** the phone strip shows "of 7" and is not clipped | New agents |
| `e2e/density.spec.ts` | `data-step` `build` → `developer`; "6 of 6 steps done" → "7 of 7" | New agents |
| `scripts/shoot-states.mjs` | Waits on `developer` (falls back to `build` for older builds) | New agents |
| `screenshots/m1/workspace-{gate-open,mid-run,failed-healing,finished}-{1440,390}.png` (8 files) | Re-shot | They show the pipeline and feed with the new agents. The other 6 shots in that folder show no agents and were left as they were |

**A layout problem found and fixed in step 6.** Seven agents with a state word
each needed 841 px; at 1440 px the strip ran into the Run panel. Now active
states are written out (Waiting and Done show in the particle cluster and are
read to screen readers), the first step is "Prompt" in the strip, "G for the
graph" shows from 1600 px, and spacing is 2 px tighter: 744 px, which fits from
1280 px. On a phone the strip shows the current step ("Developer · 3 of 7").

## Also found and fixed

- **A Phase 0 bug.** The root `.gitignore` pattern `runs/` (meant for run data) also matched `web/src/features/runs/`, so `runView.ts` (the reducer every screen reads) and `hooks.ts` were never committed. The patterns are now anchored (`/runs/`) and the folder is in git, identical to the original web app.
- **`RUN_EVENT_TYPES`** was a hand-kept list that silently missed the nine new events; it is now keyed by the generated type, so the compiler refuses an incomplete list.

## Needs your decision

1. **Field-name casing.** Existing messages are camelCase (`runId`, `estimatedCost`); the names your prompt gave for new concepts are snake_case (`files_allowed`, `depends_on`, `max_heal_attempts`, `cost_cap`), and I kept them. The envelope is the same everywhere. Pick one case before Phase 2 builds on it; renaming now is cheap (schema, regenerate, fixtures).
2. **Where Security runs.** The prompt lists `security` before `qa`; the simulated run checks security after the tests pass (Developer → QA → Security → Review → DevOps), so it reviews the healed code. The schema order is the prompt's; only the run order differs.
3. **`run.stopped` and `run.failed` (`stopped`).** Both exist, so today's screens keep working. Decide whether `run.failed` keeps the `stopped` reason once the screens use `run.stopped`.
4. **The C# generator is ours.** It is about 250 lines, fails loudly on anything it does not know, and is covered by the drift check and 86 tests. If you would rather use a published tool, quicktype is the one left to try (it needs permission to run a downloaded package).
5. **The parked M2 draft** (branch `m2-draft`): a real crew worker (LangGraph), a Docker sandbox that runs tests offline, and a scripted model, 16 tests. It predates this contract (old agent names, JSON lines over stdin/stdout as transport, which Phase 2 is meant to decide). Rebase it onto the contract in Phase 2, or keep it only as a reference.
6. **Python 3.12.** The generated code targets 3.12 or newer, but only 3.13 is installed; it was tested on 3.13 only.
7. **Still hand-written in TypeScript:** sign-in, settings and chats, which are local to the web app today, and the `useApi()` method signatures. Phase 2 decides which of them the API stores; they then move into the schema.
8. **`attachment.added`** is in the contract and the fixtures, but the mock never emits it: the app has no way to attach a file yet.

## Commands

```powershell
powershell -ExecutionPolicy Bypass -File scripts\gen-contracts.ps1   # after changing contracts/schema
powershell -ExecutionPolicy Bypass -File scripts\test-all.ps1        # everything, stops at the first failure
```

First-time setup of the worker venv (the contract tools live there):

```powershell
python -m venv worker\.venv
worker\.venv\Scripts\python -m pip install -r worker\requirements-dev.txt
```
