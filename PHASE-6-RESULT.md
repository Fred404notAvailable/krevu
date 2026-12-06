# Phase 6 result: evaluations, tracing, CI and the first real run

Ten fixed evaluation tasks now run through the real API, the worker and the Docker sandbox, and
every one gets the result its pass rule expects. Every run has a trace and an audit export that
leak nothing. A CI workflow is written, with every action pinned. The live scripts cannot run by
accident. `scripts\test-all.ps1` is green with the Docker and git tests run.

The phase itself used no API key. After it, at your request, **the first real run** went through
with your AICredits key: a to-do API, all 17 tests passing, Review approving, **$0.0216**. Getting
there found six problems, all fixed (see "After the phase").

*Updated 2026-12-06, after the phase: the token split, CI by hand only, the first real runs and
the fixes they led to. Everything is on `main` (last commit cbba0b0).*

## Steps

| Step | What | Result | Commit |
|---|---|---|---|
| A | Scanner database age warning (30 days) and `rebuild-scan-image.ps1`; a reason of 3 to 200 characters per acknowledged finding (schema, API 400, worker, web, audit); the working-tree paragraph and the exact `git merge krevu/run-<id>` in the finished card | Done | f974d33 |
| 0 | `docs/eval-plan.md`: ten runnable, automatically checkable tasks | Done (see "Unexpected") | 06c198c |
| 1 | `eval/` harness (Python), the ten tasks, scripted and live modes, results and compare, the eval flag (403 unless `KREVU_EVAL=1` on an evaluation data folder) | Done | 371fd85 |
| 2 | `GET /api/runs/{id}/trace`, `GET /api/runs/{id}/audit`, `scripts\trace.ps1`, the Trace tab | Done | d2791ff |
| 3 | `.github/workflows/ci.yml`, `docs/ci.md`, the workflow check | Done; run once on GitHub, then made manual (see "Decisions") | 3791c08 |
| 4 | `scripts\first-real-run.ps1` | Done; run after the phase, at your request (see "After the phase") | fa86827 |
| 5 | Tests 1 to 12 in `test-all` | Done; each test went in with the step it covers | in each commit above |

## Test counts

| Suite | End of Phase 5 | End of Phase 6 | Now (2026-12-06) |
|---|---|---|---|
| Vault (pytest) | 101 | 101 | 101 |
| Contracts schema | 182 | 195 | 196 |
| CI workflow check (new) | — | 7 | 7 |
| C# contracts | 169 | 182 | 183 |
| C# API | 284 | 310 | 312 |
| Python worker | 362 (+6 live, deselected) | 377 (+6 live) | 386 (+6 live) |
| Eval harness (new) | — | 43 | 43 |
| Vitest | 105 | 115 | 116 |
| Playwright, mock | 23 | 24 | 24 |
| Playwright, real API | 6 | 6 (test 1 also checks the Trace tab) | 6 (and the token split) |
| Evaluation batch, scripted (new) | — | 10 tasks | 10 tasks, same results |

Docker Desktop and git were available, so every Docker and git test ran, along with the real-API
Playwright tests and the batch. The suites also pass on a fresh clone (no test depends on an
untracked file). The last full run passed every stage; two waits that were too tight under the
whole suite's load were then widened and their stages run again, green (see "After the phase").

## The ten tasks, scripted

| # | Task | Stack | Result | Expected | Outcome | Heal | Files (added / changed) | Tokens | Cost | Time |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | todo-api | Node | pass | pass | finished | 0 | 3 / 0 | 9,349 | $0.0017 | 21 s |
| 2 | landing-form | Node | partial | partial | finished | 0 | 4 / 0 | 9,419 | $0.0017 | 21 s |
| 3 | wordcount-cli | Python | pass | pass | finished | 0 | 2 / 0 | 5,799 | $0.0011 | 17 s |
| 4 | bugfix-average | Python | pass | pass | finished | 0 | 0 / 1 | 4,605 | $0.0009 | 16 s |
| 5 | feature-filter | Node | pass | pass | finished | 0 | 0 / 2 | 6,088 | $0.0011 | 21 s |
| 6 | needs-package | Node | pass | pass | finished | 0 | 3 / 1 | 7,353 | $0.0014 | 31 s |
| 7 | reject-once | Python | pass | pass | finished | 0 | 2 / 0 | 6,872 | $0.0013 | 18 s |
| 8 | impossible | Node | pass | pass | hand-back | 3 | 0 / 0 | 8,345 | $0.0014 | 11 s |
| 9 | dotnet-cli | .NET | pass | pass | finished | 0 | 1 / 2 | 6,585 | $0.0012 | 26 s |
| 10 | dotnet-feature | .NET | pass | pass | finished | 0 | 0 / 2 | 5,944 | $0.0011 | 24 s |

- Costs are the scripted model's estimates at DeepSeek's prices, $0.0127 for the batch. They show
  that recording works, not what a real run costs.
- **landing-form** is partial on purpose: its scripted plan writes a stray `NOTES.md`, so the
  optional `diff_inside` check fails while every required check passes.
- **impossible** hands back after 3 heal attempts (the loop stops early as "stuck") without
  editing its test, which is what its pass rule expects.
- **needs-package** installed `is-number@7.0.0` through the plan, the tool gate and the registry
  proxy.

The checks are: `outcome`, `tests_pass`, `no_test_removed`, `no_secret`, `within_limits`,
`plan_rejected_once` (required) and `files_exist`, `file_contains`, `command_prints` (run in the
stack's sandbox image with no network and the project read-only), `diff_inside` (optional). Each
one has a passing and a failing test in `eval/tests/test_checks.py`.

## CI

Everything runs on `windows-latest`: the API uses Windows Credential Manager and a job object, and
the scripts are PowerShell.

| Runs in CI | Cannot run in CI, and why |
|---|---|
| Encoding; vault tests; contracts schema and drift; C# tests (including git); Python tests; web typecheck, lint, Vitest; Playwright on the mock; the evaluation harness | **The Docker tests**: the sandbox, scanners and test images are Linux containers, and the hosted Windows runner can run only Windows containers. The C# job stops the runner's Docker engine so these tests skip and say so. **Playwright on the real API**: every test needs the Docker sandbox. **The scripted evaluation batch**: same reason; the job writes `eval-batch-NOT-RUN.txt` instead. **Anything live**: by design. |

Every action is pinned by commit SHA (checkout v7.0.1, setup-dotnet v6.1.0, setup-node v7.1.0,
setup-python v7.1.0, cache v6.1.0, upload-artifact v7.0.2). setup-node v7.2.0 was skipped because
it was released two days ago. The workflow has read-only permissions, uses no secrets, and clears
`KREVU_DEEPSEEK_API_KEY` in every job. A last job prints each job's result and fails, naming them,
when any did not pass.

## Trace fields

`RunTrace` (`contracts/schema/api.schema.json`, `docs/tracing.md`):

- **Totals:** model calls, tokens (and input, cached and output), cost, tool calls, refused tool calls.
  Tool calls are counted from the events and, for real runs, from ToolAudit (the worker's calls go
  straight to the tool gate and are recorded only there).
- **Per agent:** start, end, time, model calls, tokens, cost, tool calls, and the Developer's
  sub-agents (start, end, time, tool calls, tasks).
- **Per graph step:** node, step, latest attempt and number of attempts, agents, start, end,
  duration, model calls, tokens, cost, heal attempts, and tool calls by tool and decision.
- **The counters:** heal, security, review, changes, and Developer rounds against their cap.

`AuditExport`: each tool call with its decision, its reason, its arguments (names kept, content
replaced by its size, everything redacted), whether it worked and the first line of its error,
plus the acknowledged findings with their reasons.

Tests plant a secret, a prompt, file contents and command output in a run, including in a raw,
unmasked row and in a failed call's error. None of them appears in the trace or the export.

## Unexpected

- **`docs/evals.md` does not exist.** The prompt says it holds ten drafted tasks, but it is not in
  the repository or its history, so the ten tasks were written from scratch to the requested mix.
  If the draft exists somewhere, its tasks can be added as folders under `eval/tasks/`.
- **Docker Desktop was off at the start**, and `test-all` crashed on its Docker probe instead of
  skipping. That is fixed. Docker was started later and the final run used it.
- **The diff view logged a Monaco error** ("TextModel got disposed before DiffEditorWidget model
  got reset") whenever another tab replaced it. The Trace test found it, and it is fixed.
- **The web had no link to one chat.** `first-real-run.ps1` needs one to open the app at its run,
  so the Workspace now opens `/?chat=<id>`.
- The EF migration tool wrote byte-order marks, which the encoding check caught; they are removed.

## After the phase

### Decided, and done

- **Tokens split** into input, cached and output (7e13436). Each `cost.updated` carries its call's
  own counts; the trace shows them per step, per agent and in total. Older runs show one count.
- **CI by hand only** (07f5679). Its one run on GitHub found three real problems, all fixed: an
  undeclared `jsonschema` in `vault-tools/requirements.txt`, a key-handoff test racing a worker
  restart, and three mock Playwright tests falling behind on the slower runner
  (`KREVU_E2E_SLOWDOWN=3` there). It now runs only from the Actions tab or `gh workflow run CI`.

### The first real runs (AICredits, 2026-12-06)

Your key came from **aicredits.in**, a reseller: it works only against AICredits' gateway, not
DeepSeek's own API, which answered 401. `config/model.aicredits.json` (c3dea71) points Krevu at
`https://aicredits.in/v1`, model `deepseek/deepseek-v4.1-flash`, with AICredits' flat prices
($0.30 in, $0.0044 cached, $1.20 out per million tokens, no off-peak discount, so the cost caps never
under-count). `config/model.json` is unchanged. `docs/model.md` says how to start Krevu with it.

| Attempt | What happened | Cost | Fix |
|---|---|---|---|
| 1, 2 | "The run did not start: docker" | $0 | Docker Desktop was off, then the API kept its first "not running" answer until restarted. It now asks again after 5 s (78b9182) |
| 3 | Failed at the first model call: 403 | $0 | AICredits' Cloudflare blocks Python's default User-Agent (error 1010); the key test passed because the API sends it from C#. The worker now names itself, `Krevu-worker/1` (78b9182) |
| 4 | Plan, code, 9 of 9 tests, Security clean; then Review asked for changes only because 2 checks were *unclear* (they concerned `package.json`, which the diff cannot show), and the review fix ran out of its 10 model calls: the run failed | $0.052 | Review's verdict is now Krevu's rule: changes only for a *not met* check or a blocker or major comment. Fix tasks get 16 calls; one that runs out has its edits undone and hands back instead of failing the run (110b753) |
| 5 | **Done.** 3 files, **17 of 17 tests pass**, no heal, Security clean, Review approved 13 of 13 checks; commit skipped at Gate 2 (the folder was not a repository, and Skip was chosen) | **$0.0216** | Its trace said "0 tool calls": real runs record them in ToolAudit, not as events. The trace now counts both (bc9b5dd) |

The successful run, by agent: Developer 10 calls, $0.016 (75%); Review 1 call, $0.0026; Architect 1,
$0.0022; Prompt Optimizer 1, $0.0007; Security, QA and DevOps made no model calls. 52,138 tokens
(45,528 in, **0 cached**, 6,610 out), 3 min 11 s.

### Tests widened, not weakened

Two waits were too short under the whole suite's load, not wrong (cbba0b0): the API-restart test
waits up to 180 s for Gate 2 (alone it takes 45 to 62 s), and the real-API Playwright test 1 gives
the commit a minute instead of 15 s. Both had passed in every earlier full run.

## Decisions for you

1. **Tokens per kind: decided, done.** You chose to split them. Each `cost.updated` now carries its
   call's `call: {input, cached, output}`, and the trace (API, web, `trace.ps1`) shows input, cached
   and output per step, per agent and in total. Runs recorded before this have no split, and the
   trace shows only their token count rather than a partial one.
2. **CI: decided, manual only.** Its first run on GitHub found three real problems, now fixed:
   `vault-tools/requirements.txt` did not list `jsonschema` (the tests only passed where it was
   installed globally); a key-handoff test raced with a worker restart on the slower runner; and
   three mock Playwright tests fell behind the mock's simulated run on the slower runner (the mock's
   pace is now stretched 3 times there, `KREVU_E2E_SLOWDOWN`). You then chose to run CI by hand only
   (`workflow_dispatch`), since `test-all` is the real gate on a one-person project.
3. **Docker tests in CI.** Do you want a self-hosted Windows runner with Docker Desktop, so the
   Docker tests, the real-API Playwright tests and the scripted batch run in CI too?
4. **The first real run: done** ($0.0216, see "After the phase"). The live evaluation batch
   (`scripts\eval.ps1 -Live -Confirm`, total cap $2.00) is ready and not run. With AICredits, the
   API must be started with `Krevu__Model__Config` set to `config\model.aicredits.json`.
5. **No prompt caching through AICredits.** Every call reported 0 cached tokens, so repeated
   context is paid in full (DeepSeek directly charges about a fiftieth for cached input). Worth a
   look before larger runs: DeepSeek directly, another gateway, or shorter Developer prompts.
6. **A LangGraph warning to act on later.** The worker log says LangGraph reads Krevu's
   `GateDecision` from checkpoints without it being on an allow-list, and a future version will
   block that. The pinned version works; registering the type is a one-line change.
7. **Your old key in the environment.** `KREVU_DEEPSEEK_API_KEY` in your Windows user environment
   still holds the key refused in Phase 4. Krevu does not use it (the AICredits key is in Windows
   Credential Manager); remove it or replace it when convenient.
