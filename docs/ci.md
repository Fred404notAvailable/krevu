# Continuous integration (Phase 6)

`.github/workflows/ci.yml` runs **by hand only** (the Actions tab's Run workflow, or `gh workflow run CI`).
This was your decision after its first run: on a one-person project `scripts\test-all.ps1` is the
real gate and runs more than CI can, so CI is kept correct for a release or a new contributor
without spending Actions minutes on every push. It needs
no secret and uses none, it has read-only permissions (`contents: read`), every action is pinned
by commit SHA (the tag it came from is in a comment), and `KREVU_DEEPSEEK_API_KEY` is set to an
empty string for the workflow and for every job. `ci/tests/test_workflow.py` (run by
`scripts\test-all.ps1`) checks all of this against `ci/workflow.schema.json`.

## What runs where

Everything runs on GitHub's hosted `windows-latest` runner: the API uses Windows Credential
Manager and a Windows job object, and the scripts are PowerShell, so a Windows runner is the
one that runs the most of Krevu as it is. Python 3.13.13, Node 24.16.0 and the .NET SDK
11.0.100 are pinned in the workflow (the same versions this repository's test machine uses).

| Job | What it runs | Runs in CI |
|---|---|---|
| Encoding check | `scripts/check-encoding.py` | yes |
| Vault tests | `vault-tools` pytest | yes |
| Contracts schema and drift | `contracts/tests`: schemas, fixtures, and the drift check (the generated C#, TypeScript and Python match the schema) | yes |
| C# tests | `dotnet test api/Krevu.slnx`, with the git tests (`Category=Git`) | yes, **without** the Docker tests |
| Python tests | the worker's pytest suite | yes |
| Web typecheck | `npm run typecheck` | yes |
| Web lint | `npm run lint` (oxlint) | yes |
| Vitest | `vitest run` | yes |
| Playwright (mock) | `playwright test`, in the runner's Google Chrome, with the mock's run stretched 3 times (`KREVU_E2E_SLOWDOWN`) for the slower runner | yes |
| Evaluation harness | `eval/tests`: every check, the batch, the total cap, the results format | yes, **without** the batch itself |
| Result | prints each job's result, fails when any job did not pass | yes |

Dependencies are cached (pip by the requirements files, npm by `web/package-lock.json`, NuGet
by the project files). Each job uploads its test report
(JUnit XML, or TRX for C#) as an artifact, even when it fails. The evaluation job uploads the
committed summary format (`eval/fixtures/summary.scripted.json`) and a note that says the batch
did not run.

## What cannot run in CI, and why

Nothing here is marked as passed when it did not run.

- **The Docker tests** (C# `Category=Docker`: the sandbox, the scan image, the whole runs through
  the graph, the stack runs). The sandbox, the scanners and the test images are Linux containers.
  The hosted Windows runner has a Docker engine, but it runs Windows containers only and cannot
  run Linux ones (no nested virtualisation for WSL 2). The C# job therefore **stops the runner's
  Docker engine** first, so these tests skip and say "Docker is not running" in the report, instead
  of failing on images they could never run. A Linux runner has Linux containers, but the API's
  Windows parts (Credential Manager, the job object, the PowerShell scripts) do not run there, so
  moving the job would trade one gap for another.
- **Playwright on the real API** (`playwright.real.config.ts`). Every test in it starts a run on the
  graph engine, which needs the Docker sandbox; in CI they would all skip. The workflow does not
  run the config, rather than show a job of skipped tests.
- **The scripted evaluation batch** (`scripts\eval.ps1`). Each task runs its tests in the Docker
  sandbox, for the same reason. The harness itself (every check passing and failing, the batch, the
  total cap, the results format) does run. The job writes `eval-batch-NOT-RUN.txt` and a notice
  saying the batch did not run.
- **Anything live**: `scripts\live-test.ps1`, `scripts\eval.ps1 -Live`, `scripts\first-real-run.ps1`.
  They spend real money and need a key; CI has neither, by design.

All of these run in `scripts\test-all.ps1` on a machine with Docker Desktop (the live ones only by
hand, with `-Confirm`).

## When CI fails

The `Result` job lists every job with its result and ends with an error naming the jobs that did
not pass. Each job's report is in the run's artifacts (`report-<job>`).
