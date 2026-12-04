# Phase 5 result: Security, Review and DevOps

A scripted run now goes from the prompt to a commit on a new branch, and every agent is real:
Prompt Optimizer, Architect, Developer, QA, Security, Review and DevOps. `scripts\test-all.ps1` is
green, with the Docker and git tests run. No API key was used. `scripts\live-test.ps1` was not run,
and no run used `KREVU_MODEL=deepseek`.

## Steps

| Step | What | Result | Commit |
|---|---|---|---|
| A | Carry-overs: key guards (`test-all`, the C# module initializer, pytest, Playwright), `live-test.ps1` behind `-Confirm`/`-DryRun`, plan packages and `deps.add`, the demo story in one file | Done | b17ff1b |
| 0 | Policy: `docs/security-review-devops.md` | Done | 7f4cb87 |
| 1 | Scan image (Semgrep, gitleaks, OSV-Scanner, offline), `security.scan`, SecretMask, the real Security agent, up to 3 security rounds | Done | bc4a1c1 |
| 2 | The real Review agent: acceptance checks with cited lines checked against the diff, comments, up to 2 review rounds | Done | da7c5aa |
| 3 | Four separate loop counters and an overall cap of 12 Developer rounds (`rounds.exhausted`, hand-back with history) | Done | 19e71d9 |
| 4 | Gate 2 complete; Approve blocked while a critical finding in an exported file is open and not acknowledged (web, API 409, worker) | Done | dc05a0f |
| 5 | DevOps through `git.preflight`/`git.commit`; repository choice, dirty files and author checked at Gate 2; `completed_with_errors` | Done | c58ba26 |
| 6 | Stop and restart in Security, Review and DevOps; `graph/continuation.py` deleted; the graph uses nothing from the fake engine | Done | 471f101 |
| 7 | Web: Security and Review tabs, counters, commit result, repository choice and author at Gate 2 | Done | ceb4679 |
| 8 | Tests 1 to 15 in `test-all` | Done | e728909 |
| 9 | Live test extended with Security, Review and the commit (not run) | Done | 878c7ba |

## Test counts

| Suite | End of Phase 4 | End of Phase 5 |
|---|---|---|
| Vault (pytest) | 101 | 101 |
| Contracts schema | 172 | 182 |
| C# contracts | 159 | 169 |
| C# API | 224 | 284 |
| Python worker | 310 (+6 live, deselected) | 362 (+6 live, deselected) |
| Vitest | 98 | 105 |
| Playwright, mock | 23 | 23 |
| Playwright, real API | 6 | 6 (test 1 now also covers test 15) |

## Docker and git tests

Docker Desktop was running and git 2.54 was on the PATH, so every Docker test (C# `Category=Docker`, the
real-API Playwright tests) and every git test (C# `Category=Git`, plus the commits in the stack and graph
runs) ran. `test-all` now says which ran, for git as well as Docker. Without them they skip and say so.

## Scanners

All three scanners run offline, in a scan container with network `none`, from image
`krevu-sandbox-scan` (built from `sandbox/images/scan`, binaries checked by SHA-256):

- Semgrep 1.188.0, with Krevu's own rules (`sandbox/scan/rules/krevu.yaml`). Nothing is fetched.
- gitleaks v8.30.1. Only where a secret is and which rule found it are kept, never the value.
- OSV-Scanner v2.7.1, with offline databases for npm, PyPI and NuGet. They were downloaded when the
  image was built, at **2026-12-03T22:04:54Z**: about one day old when this was written. The date
  appears in every scan result and at Gate 2.

A scanner that cannot run is reported as **not run**, never as clean.

## Git behaviour

This is implemented in `api/Krevu.Api/Services/GitTools.cs`. The worker reaches it only through the
tool gate.

### What git runs with

- **The host's git, fixed command lines only.** Every call carries:
  - `-c core.hooksPath=<an empty Krevu folder>` (no hook runs)
  - `-c protocol.allow=never` (no transport, so no network; even a local `ls-remote` is refused)
  - `-c commit.gpgsign=false` and `-c tag.gpgsign=false`
  - `-c core.fsmonitor=false`, `-c core.autocrlf=false`, `-c init.templateDir=`
  - `-c safe.directory=<the project folder>`
- **Environment.**
  - Every inherited `GIT_*` variable is removed.
  - `GIT_CONFIG_GLOBAL` and `GIT_CONFIG_SYSTEM` point at an empty Krevu file, and `GIT_CONFIG_NOSYSTEM=1`. The person's global and system config are neither read nor written; a test checks `~/.gitconfig` by hash.
  - `GIT_TERMINAL_PROMPT=0`, `GIT_OPTIONAL_LOCKS=0`.
  - Each call has a 60-second limit.

### Gate 2 (`git.preflight`, read-only)

- It reports:
  - whether the folder is a repository of its own (a folder inside another repository counts as not one);
  - the branch and HEAD;
  - uncommitted changes in the files to export;
  - the run's branch, and whether the run's commit already exists;
  - whether Krevu's settings name the commit's author.
- **Not a repository:** Approve needs the person's choice, **Create a repository here** or
  **Skip the commit**.
- **Dirty files:** files to export with uncommitted changes are refused before Export, unless they
  are left out.
- **Author:** a missing author is asked for, then saved in Krevu's settings.
- **Enforced twice:** the web disables Approve, and the API checks again and answers 409.

### The commit (`git.commit`, DevOps only, after Gate 2)

- **Paths:** only the run's changed files can be named.
- **A temporary index**, never the person's: `read-tree HEAD`, `update-index --add --remove`,
  `write-tree`, then `commit-tree -p HEAD`.
- **The branch:** `update-ref refs/heads/krevu/run-<8 characters of the run ID> <sha> ""`, created
  only if it does not exist, so an existing branch is never moved.
- **Afterwards:** the exported files in the working tree go back to HEAD (`restore --worktree`), and
  files new in the run are removed. The person's branch, index and working tree end exactly as they
  were. The result says `git merge krevu/run-<id>`.
- **A repository Krevu just created:** the commit is the first one, on the run's branch, which is
  checked out, and the index matches it, so the files stay where they are.
- **The message:**
  - The model writes the subject only. It must be one line, at most 72 characters, with no secret
    and nothing that reads like an instruction. It is checked in the worker and again in the API, and
    regenerated once before a plain subject is used.
  - Krevu builds the body: the summary, the files, the tests, the security states and the review
    verdict. SecretMask is applied to the body.
  - The API adds `Krevu-Run: <run ID>` and drops any such line the body brought.
- **Idempotent:** if the run's branch already holds a commit with this run's trailer, it is reported
  (`created: false`) and no second commit is made. A branch of that name without the trailer is left
  alone (a conflict).
- **Export and the commit are separate graph nodes**, so a restart after Export never copies the files
  twice.
- **Export worked but the commit failed:** the run ends `completed_with_errors`, a new run phase,
  shown as "Done, with errors" with what to do.
- **Never:** push, fetch, pull, merge, rebase, reset, stash, force, delete a branch, switch the
  person's branch, or change their config.

## Web tests changed, and why

- **`e2e/density.spec.ts` (Step A):** a regex followed the demo story's new narration line.
- **The goldens, `contracts/golden/*.json`:**
  - Re-recorded in Step A, for the demo story in one file.
  - Re-recorded in Step 4, because the mock and the Phase 2 fake now emit the fuller Gate 2 events
    (`round`, `scanned`, `acceptance`, `counters`, `cost`, `blocking`).
  - Same events, same order; the schema still validates them.
- **`e2e-real/real.spec.ts`, test 1:**
  - The demo folder is not a repository, so Approve now waits for **Create a repository here** and
    the author, then the finished card shows the commit.
  - It also carries test 15: the finding fixed, every Gate 2 panel, and the Security and Review tabs.
  - Its timeout went from 90 s to 180 s.
- **`e2e-real/real.spec.ts`, test 3:** the tests share the demo folder, so test 1 has already made it
  a repository. Test 3 ticks **Skip the commit** only when the gate offers it.
- **`playwright.real.config.ts`:** it now writes a `KREVU_MODEL_SCRIPT` built from
  `contracts/demo-story.json`. The auth task adds a shell command that the real Semgrep scan flags
  (critical), and the security round writes the clean file back. Every real-API run therefore goes
  through one security round. The product's own default demo stays clean.
- **No mock Playwright test needed a change.**

## Unexpected

Three intermittent failures surfaced under full-suite load and were fixed at the cause:

- **The worker supervisor** could lose a key-change restart that arrived while a new worker was being
  launched, so that worker kept the old key. It now restarts a worker launched while a restart was
  pending.
- **The worker's command server** answered 401 before reading the request body, and Windows then
  aborted the connection. It now reads the body first.
- **The key-leak test** read SQLite's `-wal` file while it was being deleted and got access denied.
  It now retries briefly.

Other things that came up:

- The heal-loop goldens could no longer compare DevOps' events word for word. `test_graph.halves()`
  now compares only the commit's files, as it already did for the other real agents.
- The mock still names its narrated branch `krevu/run_<id>`. The real one is
  `krevu/run-<8 characters>`. Changing the mock would have meant re-recording the goldens again for
  cosmetic text, so I left it.

## Decisions for you

1. **The working tree after a commit into an existing repository.** As the Step 0 policy says, the
   exported files are committed on `krevu/run-<id>`, and the working tree goes back to HEAD. "Approve
   copies the files into your project" is true only for a moment: the change then lives on the run's
   branch until the person merges it. The alternative is to leave the exported files in the working
   tree as uncommitted changes, with the same commit on the branch. That is friendlier, but the
   person's branch would then look dirty. Which do you want?
2. **OSV database freshness.** The databases are baked into the scan image, now one day old. Should
   Krevu rebuild the image on a schedule, or warn at Gate 2 when they are older than some age (say
   30 days)?
3. **Acknowledging critical findings.** It is one checkbox per finding at Gate 2, recorded in
   `gate.resolved`. Do you want a typed reason as well?
4. **The live test** (`scripts\live-test.ps1 -Confirm`) is ready but was not run. Its worst case is
   still $9.00, because the caps did not change; the runs now include Security, Review and DevOps
   calls within those caps.
