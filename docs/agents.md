# The agents (Phase 3)

Two agents are real in Phase 3: the Prompt Optimizer and the Architect. They
run as LangGraph nodes (docs/architecture.md, "The worker's graph") and talk to
the model through `ModelClient` (docs/model.md). Every call goes through the
cost check first. After Gate 1 the run is still scripted until Phase 4.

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
