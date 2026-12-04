# Phase 6 result: evaluations, tracing, CI and the first real run

Ten fixed evaluation tasks now run through the real API, the worker and the Docker sandbox, and
every one gets the result its pass rule expects. Every run has a trace and an audit export that
leak nothing. A CI workflow is written, with every action pinned. The live scripts cannot run by
accident. `scripts\test-all.ps1` is green with the Docker and git tests run. No API key was used:
`live-test.ps1`, `eval.ps1 -Live` and `first-real-run.ps1` were not run, and no run used
`KREVU_MODEL=deepseek`.

## Steps

| Step | What | Result | Commit |
|---|---|---|---|
| A | Scanner database age warning (30 days) and `rebuild-scan-image.ps1`; a reason of 3 to 200 characters per acknowledged finding (schema, API 400, worker, web, audit); the working-tree paragraph and the exact `git merge krevu/run-<id>` in the finished card | Done | f974d33 |
| 0 | `docs/eval-plan.md`: ten runnable, automatically checkable tasks | Done (see "Unexpected") | 06c198c |
| 1 | `eval/` harness (Python), the ten tasks, scripted and live modes, results and compare, the eval flag (403 unless `KREVU_EVAL=1` on an evaluation data folder) | Done | 371fd85 |
| 2 | `GET /api/runs/{id}/trace`, `GET /api/runs/{id}/audit`, `scripts\trace.ps1`, the Trace tab | Done | d2791ff |
| 3 | `.github/workflows/ci.yml`, `docs/ci.md`, the workflow check | Done (not yet run on GitHub) | 3791c08 |
| 4 | `scripts\first-real-run.ps1` | Done, not run | fa86827 |
| 5 | Tests 1 to 12 in `test-all` | Done; each test went in with the step it covers | in each commit above |

## Test counts

| Suite | End of Phase 5 | End of Phase 6 |
|---|---|---|
| Vault (pytest) | 101 | 101 |
| Contracts schema | 182 | 195 |
| CI workflow check (new) | — | 7 |
| C# contracts | 169 | 182 |
| C# API | 284 | 310 |
| Python worker | 362 (+6 live, deselected) | 377 (+6 live, deselected) |
| Eval harness (new) | — | 43 |
| Vitest | 105 | 115 |
| Playwright, mock | 23 | 24 |
| Playwright, real API | 6 | 6 (test 1 now also checks the Trace tab) |
| Evaluation batch, scripted (new) | — | 10 tasks |

Docker Desktop and git were available for the final run, so every Docker and git test ran,
along with the real-API Playwright tests and the batch: `ALL PASSED in 786.9 s`. The suites also
pass on a fresh clone (no test depends on an untracked file).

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
4. **The first real run** is ready (`scripts\first-real-run.ps1 -Confirm`, cap $0.25), as is
   `scripts\eval.ps1 -Live -Confirm` (total cap $2.00). In Phase 4 your key was refused with a 401;
   the script will say so again, without spending anything, if it still is.
