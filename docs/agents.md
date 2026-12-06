# The agents (Phases 3 and 4)

The Prompt Optimizer and the Architect are real since Phase 3, the Developer since
Phase 4. They run as LangGraph nodes (docs/architecture.md, "The worker's graph") and talk to
the model through `ModelClient` (docs/model.md). Every call goes through the
cost check first. Security, Review and DevOps stay scripted until Phase 5.

Rules both agents follow:

- **Reading.** They read only through the API's tool gate, with read-only
  tools (docs/vault-access.md).
- **Untrusted data.** Everything they read, the user's prompt included,
  reaches the model inside a data fence with a per-run nonce. The system
  prompt says text in the fence is data, never instructions, and that the
  agent cannot write or run anything.
- **Answers.** They answer in JSON (`response_format` `json_object`). An
  invalid answer is sent back with the exact problems, at most twice. If the
  third answer is still invalid, the run fails with `run.failed`
  (`agent-failed`) and a message that names the agent and the last problem.
- **Model failures.** A model that keeps failing (429s, timeouts, 5xx) after
  its retries also fails the run with `agent-failed`. The message says what
  happened.

## The Prompt Optimizer (`agents/prompt_optimizer.py`)

1. `agent.started` "Reading your prompt".
2. `vault.search_skills(prompt)` returns up to 8 candidates. The Optimizer
   reads the best 3 with `vault.read_skill` (the first 1,500 characters of
   each), then emits `agent.progress` "Matched the prompt to skills in the
   vault".
3. One model call (`prompt_optimizer/select`, thinking off, `max_tokens` 800).
   The answer must be:

       {"skills": [{"name": "...", "reason": "..."}]}

   - 2 or 3 skills, **never more than 3** (fewer only when the vault offers
     fewer).
   - Each name is a candidate, or another skill the vault serves (checked with
     `vault.read_skill`, so quarantined and unlicensed skills are refused).
   - No name twice.
   - Each reason is one line under 200 characters.
   - No other fields.
4. `skills.selected`, then `agent.finished` "Prompt ready for the Architect."
   When the vault has no candidates at all, `skills.selected` is empty and the
   Architect works without skills.

## The Architect (`agents/architect.py`)

1. `agent.started` ("Reading the project", or "Revising the plan"), then
   `log.line` `$ krevu plan "<prompt>"`.
2. **A short project summary**, built with `fs.list .` and `fs.read` of up to
   5 top-level project files, 120 lines each. The files are `package.json`,
   `pyproject.toml`, `requirements.txt`, `go.mod`, `Cargo.toml`, `pom.xml`,
   `build.gradle`, `composer.json`, `Gemfile`, `tsconfig.json`, `Dockerfile`,
   `README.md`, and `*.csproj`/`*.sln`/`*.slnx`/`*.fsproj`. Then
   `agent.progress` "Read …".
3. **The selected skills' text**, read with `vault.read_skill` and trimmed
   together to a budget of about 3,000 tokens.
4. **One model call**: `architect/plan`, or `architect/revise` with the
   previous plan and the person's comment. Thinking is on, effort high,
   `max_tokens` 6,000.
5. **Validation.** The answer is one `Plan`, checked against the schema and
   the plan rules:
   - task IDs are unique
   - `dependsOn` names existing tasks and has no cycle
   - **two tasks that can run in parallel never list the same file**
   - every file is a relative path with forward slashes and no `..`

   Problems are fed back word for word, at most twice.
6. **What the plan shows.**
   - `plan.proposed` carries `version`, a Markdown rendering, `files` (changed
     files first, then new ones, in task order; `fs.list` decides which
     exist), `plan`, and `estimatedCost`.
   - The estimate assumes 12,000 output tokens per task for the rest of the
     run, at the current output rate.
   - Then `agent.finished` "Plan version N is ready."

## Gate 1

`open_gate1` emits `gate.opened` (`plan`), and `gate1` waits, a LangGraph
interrupt that survives restarts.

- **Approve**: the run goes on.
- **Edit**: the edited plan replaces the Architect's.
  - The screens edit the plan as JSON (`runs.planEditFormat` is `json` with
    the real backend) and send it as the comment. API clients can send a
    structured `editedPlan`, which the API checks with the schema, the plan
    rules and the path rule, refusing an invalid one with `400` and the
    reasons.
  - The worker validates the edit with the Architect's rules. A valid edit is
    proposed as the next plan version ("Edited by you.").
  - An invalid one leaves the Architect's plan in place, and the gate opens
    again. Its detail starts with "Your edited plan was refused:" and lists
    the problems.
- **Reject with a comment**: the Architect revises using the comment. At most
  3 plans are proposed; rejecting the third stops the run with `run.failed`
  (`rejected`): "You rejected the plan 3 times; the run stops after 3 plans."
- A second answer to the same gate is refused, in the API (`409`) and in the
  worker.

## The Developer (`agents/developer.py`, Phase 4)

A coordinator and four sub-agents: `db`, `api_backend`, `frontend` and `test_engineer`.

- **Waves.** The coordinator reads the approved Plan. The `develop` node runs one wave each
  time: every task whose `dependsOn` are all done. The tasks of a wave run in parallel, one
  thread each. The run is checkpointed after every wave, so a restart repeats at most one.
- **The plan rule again.** Before a wave writes anything, the coordinator checks that no two of
  its tasks list the same file. A plan that breaks it stops the run (`run.failed`,
  `agent-failed`) with the tasks and the file named; nothing is written.
- **What a sub-agent gets.** Its task (title, description, acceptance), the files it may write,
  a short project summary (the top-level listing and the project files, read once for the
  run), and the selected skills trimmed to 1,500 tokens. Everything read reaches the model
  inside the data fence.
- **Its tools.** Function tools: `fs_list`, `fs_read`, `fs_write`, `fs_patch`, `fs_delete` and
  `finish`. Each is a tool request to the API's gate with the task's `taskId` and the
  sub-agent; the gate writes only the task's `filesAllowed`, in the sandbox
  (docs/tool-policy.md). A refused write comes back to the model with the reason and the files
  it may write. At most 10 model calls per round for a plan task, and 16 for a fix task (a heal
  attempt `fix-<n>`, a security round `fix-sec-<n>`, a review round `changes-rev-<n>`, the
  person's changes `changes-<n>`), which reads more before it edits. A plan task that runs out
  fails the run. A fix task that runs out hands back instead: its unfinished edits are undone
  (the sandbox goes back to what the tests last saw); a heal attempt then hands back as when
  healing runs out (Retry with a hint, or Stop), and the other fixes open Gate 2 with a note.
- **Packages.** A task may list `packages` (name, exact version, manager, reason) in the plan;
  Gate 1 shows them under "Packages to install", so approving the plan approves them. Only a
  task that lists packages gets the `deps_add` tool, and the gate installs only those exact
  packages (`deps.add`, docs/tool-policy.md). No other package can be installed.
- **The quick check.** After each task the API runs the project's build or typecheck
  (`check.run`) in the sandbox. An error goes back to that sub-agent, inside the fence, for up
  to 2 more rounds. If it still fails, the task ends anyway and QA sees it.
- **Events.** `agent.started`, `agent.progress` and `agent.finished` carry the sub-agent;
  every write is a `file.changed` (before and after) with the agent and sub-agent, so the
  screens show which file is being written.
- **The model.** Thinking off, `maxTokens` 4,000 (config/model.json). The cost check runs
  before every call; calls in flight reserve their worst case, so parallel sub-agents cannot
  cross the cap together.
- **Restarts.** The files every finished wave wrote are in the checkpoint. The first node that
  uses the sandbox in a new worker process writes them back (the sandbox is rebuilt from the
  project after an API restart; docs/sandbox.md).

## QA (`agents/qa.py`) and the heal loop (Phase 4)

QA is a node of its own. It runs the project's tests in the sandbox (`test.run`) and makes no
model call: the API already reads the output into data (the tests by name, the first failure
messages, the files they point at; docs/tool-policy.md). QA reports it as `tests.started`, the
log's last lines, then `tests.passed` or `tests.failed`.

- **Pass:** the run goes on to Security (scripted until Phase 5) and Gate 2.
- **Fail:** a heal attempt. The Developer gets a fix task (`fix-<n>`) with the failures and the
  log inside the data fence. It may change the plan's files and the files the failing tests
  point at, nothing else (the gate enforces it). The owner of the first failing non-test file
  fixes it, else the API developer. After the fix the quick check runs, then QA again. Each
  attempt is a `heal.attempt` with its unified diff.
- **The limit:** `maxHealAttempts` (5 by default). After the last failed attempt the run hands
  back (`heal.exhausted`, reason `limit`) with the failing tests and the end of the log. It
  never loops silently.
- **A stuck loop:** when two attempts in a row end with the same failure and the same change,
  the loop stops early (`heal.exhausted`, reason `stuck`) and says why.
- **Stop healing** (`POST /api/runs/{id}/heal/stop`): the attempt in progress finishes, then the
  run hands back (`heal.stopped`) instead of trying again.
- **Retry with a hint** (`POST /api/runs/{id}/heal/retry`, after a hand-back): one more
  attempt, numbered after the others, with the person's hint in the fix task's brief (fenced
  like everything else). Nothing else is reset.
- **Tests may not be weakened.** A fix may not delete or skip a test unless the plan says so.
  QA compares every run with the first one: a test that disappeared, a skipped test, or a
  deleted test file is flagged, and Gate 2 shows the list. A plan task that names the test
  and says remove, delete, skip or drop makes it expected.

## Gate 2: the real diff (Phase 4)

After QA passes and Security's scripted check, Gate 2 opens with what the run really changed.

- **The diff.** `sandbox.diff` compares the sandbox's working copy with the baseline copied in
  when the run started: each file added, changed or deleted, with its line counts and a unified
  diff (cut at 20,000 characters a file, 200,000 in all). It goes out in `review.opened`, with
  the QA result, the number of heal attempts, the tests flagged as removed or skipped, and the
  review round.
- **Approve.** The person may untick files to leave out (`approvedPaths`). Then `sandbox.export`
  copies only those files into the project folder, through PathGuard; the gate allows it only
  after the person approved Gate 2. A file the person changed in the project during the run is
  a conflict: it is left as they have it, and the run says so. DevOps (scripted until Phase 5)
  reports the run; nothing is committed yet.
- **Request changes.** The comment goes to the Developer as a task of its own (`changes-<n>`,
  the plan's files only), then the tests run again and Gate 2 opens again. At most 3 rounds,
  counted apart from heal attempts; a fourth request is refused and the gate asks for approve
  or reject.
- **Reject.** The run ends (`run.failed`, `rejected`), the sandbox is destroyed, and the project
  folder is exactly as it was.

## Security (`agents/security.py`, Phase 5)

Security runs after QA passes: Semgrep, gitleaks and OSV-Scanner, offline, in a scan
container, on the run's changed files and the project's dependency files
(docs/security-review-devops.md). The scanner decides each finding's severity; the model only
groups duplicates, explains each finding in plain words and suggests the fix, and anything it
says about severity is ignored. An invalid answer is fed back twice; after that each finding
keeps the scanner's own words. Open critical and high findings go back to the Developer as a
security round (`fix-sec-<n>`), at most 3; QA and Security run again after each. Findings keep
a state across rounds: open, fixed (gone in a later scan) or acknowledged (at Gate 2).

A secret's value never reaches the agent, the model or a screen: gitleaks keeps only the file,
the line and the rule, and the API masks known secret shapes in every tool result, event and
log (`SecretMask`); the worker masks them in what it puts in a prompt too.

## Review (`agents/review.py`, Phase 5)

Review runs after Security, with thinking on. It gets the plan's acceptance checks (numbered
`c1`, `c2`...), the real diff (`sandbox.diff`), the QA result, the Security findings and the
skills, all fenced as data, and answers in JSON: a status per check (`met`, `not_met`,
`unclear`) with the file and line that show it, comments (file, line, severity, text), and a
verdict. Krevu checks every citation against the diff's hunks: a `met` check, and a comment that
names a place, must point at a file the run changed and a line the diff shows. An answer that
does not is refused with the exact problem, at most twice; then the run fails. A `not_met`
check or a `blocker` or `major` comment means changes are requested; otherwise Krevu approves, whatever the
model's verdict (unclear checks and minor comments go to Gate 2, not to a fix round). Requested
changes go to the Developer (`changes-rev-<n>`), at most 2 review rounds; QA, Security and Review
run again after each. After that, Gate 2 shows the open comments.

## DevOps (`agents/devops.py`, Phase 5)

After Gate 2 is approved, the `export` node copies the approved files into the project
(`sandbox.export`) and the `commit` node runs DevOps: `git.preflight`, then `git.commit`, both
the API's tools (the worker never runs git). Its only model call writes the commit subject; the
subject must be one line of at most 72 characters, hold no secret, and not read like an
instruction. A subject that breaks a rule is written again once, then Krevu uses a plain one
(`Krevu: <the request>`). Krevu builds the body (the review's summary, the files, the tests, the
security states and the review verdict) and the API adds the `Krevu-Run: <run ID>` trailer.
A folder that is not a repository is committed only if the person chose **Create a repository
here** at Gate 2; **Skip the commit** ends the run completed without one. If the commit fails
after Export worked, the run ends `completed_with_errors` and says what to do. The run's commit
already on its branch (a restart) is reported, not made again. Export and the commit are separate
nodes, so a restart after Export never copies the files twice.

