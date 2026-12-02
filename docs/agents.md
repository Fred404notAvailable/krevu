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
