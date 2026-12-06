# Run tracing and the audit export (Phase 6)

A trace shows where a run's time, model calls, tokens, money and tool calls went, per agent, per
Developer sub-agent and per graph step. It is built from data Krevu already stores; nothing new is
collected.

## Where it comes from

| Stored data | What the trace takes from it |
|---|---|
| The run's events, with their `origin` (graph node, step, attempt) | the steps, their agents, start and end times, heal attempts, the loop counters (`review.opened`, `rounds.exhausted`) |
| The cost records (`cost.updated`, one per model call, with the run's running totals and, from Phase 6 on, the call's own input, cached and output tokens) | model calls, tokens and cost: each call is the difference from the record before it; the split adds up each call's own counts |
| `tool.requested` / `tool.decided` events, and ToolAudit | tool calls per step and per agent, with the tool gate's decision |
| The run's row | its phase, start and end |

## `GET /api/runs/{id}/trace`

The contract is `RunTrace` in `contracts/schema/api.schema.json`:

- **Totals:** model calls, tokens, cost, tool calls, refused tool calls, and the tokens split into
  input (the cached ones included), cached and output. The cost is the sum of the
  cost records, which is the run's cost.
- **Per agent:** start, end, time spent (its steps added up), model calls, tokens, cost, tool calls,
  the Developer's sub-agents (start, end, tool calls, tasks), and (Phase 7) the MCP tools it called
  through the tool gate, as `mcpTools: [{server, tool, count}]`. Only names shaped like Krevu's
  catalog names (`^[a-z0-9_-]{1,64}$`) are listed; arguments and results never are.
- **Per step** (one row per graph step, in order): node, step, the latest attempt and how many
  attempts there were, the agents, start, end, duration, model calls, tokens, cost, heal attempts,
  and the tool calls by tool and decision. After a restart a step that ran twice is still one row:
  the times are the latest attempt's, the calls and the cost include every attempt (the money was
  spent).
- **The counters:** heal, security, review and change rounds, and the Developer rounds with their
  cap.

**The token split.** Each cost record carries its call's own `call: {input, cached, output}`
(input includes the cached part, as the provider reports it), and the trace adds them up per step,
per agent and in total. Runs recorded before this existed have records without it: for such a run
the trace shows only the token count and leaves the split out, rather than show a partial one.

One thing the stored data cannot say, so the trace does not guess:

- **The cost of each Developer sub-agent.** Sub-agents of one wave call the model at the same time,
  and a cost record does not say which call it was, so their calls and cost are counted with the
  Developer's. Their tool calls are counted per sub-agent.

## What a trace never holds

Names, sizes, counts, durations and costs only. The trace builder reads event types, timestamps,
numbers, tool names, decisions and the agent and sub-agent names; it never copies a free-text
field. So no prompt, model answer, file contents, command output, log line, reason text or secret
can reach it. A test runs a trace over a run whose events carry a planted secret, a prompt and file
contents, and checks that none of them is in it.

## The audit export: `GET /api/runs/{id}/audit`

The run's ToolAudit as JSON (`AuditExport`), for keeping or handing to someone:

- each tool call: when, the request ID, the agent and sub-agent, the tool, the gate's decision and
  its reason (first line, at most 200 characters), and whether the call worked (with the error's
  first line when it failed);
- its arguments under the same rule as the trace: paths, package names and versions and a few
  other short names are kept; anything that could hold content (file text, a patch, a command, a
  commit message, a query) becomes `{"size": n}` (or `{"count": n}` for a list);
- the critical findings accepted at Gate 2, with the person's reasons.

Every kept string goes through the API's redaction (sensitive names masked, the secret patterns of
`SecretMask` hidden), so a secret is hidden in the export even if a tool call failed while it was
in an argument or an error.

## `scripts\trace.ps1`

```
powershell -ExecutionPolicy Bypass -File scripts\trace.ps1 <runId> [-Audit]
```

Prints the totals, the counters, a table per agent and a table per step, and writes the JSON
(`krevu-trace-<runId>.json`; with `-Audit`, `krevu-audit-<runId>.json` too).

## In the web app

A finished run has a **Trace** tab beside Diff, Plan, Security and Review: a timeline of the steps
(one bar per step, its length the step's time) and the cost by agent, with each agent's MCP tools
under its row. The **Download audit** button saves the audit export.
