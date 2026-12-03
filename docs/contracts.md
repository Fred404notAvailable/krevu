# Contracts

Every message between the web app, the C# API and the Python worker. Phase 1
makes `contracts/schema/` the one place a message is defined. This file starts
with what existed before Phase 1, read from the code (Step 1), and later
sections record the design and the generator choices.

## Decisions (Phase 1)

| Decision | Choice | Why |
|---|---|---|
| Where messages are defined | `contracts/schema/*.schema.json`, one file per concept; definition names are unique across files | One source of truth; flat names keep the generated code readable |
| Times | ISO 8601 in UTC with milliseconds and `Z` (`2026-12-02T09:30:00.000Z`, what JavaScript's `toISOString` writes) | The wire rule. One fixed form, so a message read and written back is byte-for-byte the same in every language |
| Contract version | `contractVersion: 1` on every stand-alone message (events; commands and tool messages from Step 3). Records sent inside a response (`RunSummary`, `Project`) do not carry it themselves | The wire rule; the envelope is what a reader checks first |
| "Reproduce today exactly" vs the wire rules | Every event keeps its name, its `type` and every payload field. Only the envelope changes: `at` becomes an ISO string and `contractVersion` is added | Both instructions hold: no event or field changed, and the wire rules apply |
| Web app internals | The run view parses `at` once per event and keeps epoch milliseconds inside, so no screen changed. The mock writes ISO times and the version, and upgrades events saved in the browser by older versions when it loads them | "Do not change what the web app looks like or does" |
| What the schema covers | Data that crosses between web, API and worker: run events, run summaries, start results, projects and files. The `useApi()` method signatures stay TypeScript (JSON Schema describes data, not methods). Sign-in, settings and chats are local to the web app today and stay hand-written until a later phase decides what the API stores | Do not invent messages nothing sends yet |
| Unions | `oneOf` plus an annotation `"discriminator": {"propertyName": "type"}`. The annotation is an OpenAPI keyword that JSON Schema validators ignore; the Python and C# generators use it to build discriminated unions | Every language picks the member by `type`, without guessing |

## The contract after Step 3

Schema files: `common`, `run-event`, `run-summary`, `project`, `plan`,
`attachment`, `command`, `tool`.

**The crew.** `AgentId` is `prompt_optimizer`, `architect`, `developer`,
`security`, `qa`, `review`, `devops`. `DeveloperSubagent` is `db`,
`api_backend`, `frontend`, `test_engineer`. `agent.started`, `agent.progress`,
`agent.finished`, `log.line` and `file.changed` carry an optional `subagent`.
Healing is a loop (QA reruns, the Developer patches), not an agent.

| Before | Now | In the simulated run |
|---|---|---|
| (none) | Prompt optimizer | Reads the prompt first, picks vault skills |
| Architect | Architect | Unchanged |
| API dev | Developer · `api_backend` ("API developer") | Writes auth and routes; patches during healing |
| DB dev | Developer · `db` ("DB developer") | Writes the schema, in parallel with the API developer |
| Auth dev | removed | Its file (`auth.ts`) is the API developer's |
| Tests (writing) | Developer · `test_engineer` ("Test engineer") | Writes the tests |
| Tests (running) | QA | Runs the tests; shows Healing while the heal loop runs |
| (none) | Security | Checks the change after the tests pass |
| Review | Review | Unchanged |
| (none) | DevOps | Commits after you approve the review |

The screens show the seven agents in run order (Prompt optimizer, Architect,
Developer, QA, Security, Review, DevOps); the schema keeps the order given in
the Phase 1 prompt. Events saved by older versions, with the old agent names,
are mapped to the new ones when the mock loads them.

**The plan.** `Plan` has `summary`, `risks[]` and `tasks[]`; each `PlanTask`
has `id`, `title`, `description`, `subagent`, `filesAllowed[]`,
`dependsOn[]` and `acceptance[]`. `plan.proposed` carries it as an optional
`plan` next to the Markdown. One rule JSON Schema cannot express is checked in
code: task IDs are unique, `dependsOn` names existing tasks without cycles,
and no two tasks that can run in parallel (neither depends on the other,
directly or not) list the same file. Code: `web/src/api/planRules.ts`,
`krevu_worker.plan_rules`, `Krevu.Contracts.PlanRules`.

**New events (9):** `skills.selected`, `tool.requested`, `tool.decided`
(`allowed`, `denied`, `needs_approval`), `tool.result`, `attachment.added`,
`security.findings`, `review.verdict`, `commit.created`, `run.stopped`
(`user` or `cost_cap`). `cost.updated` gains optional `cap` and `remaining`.

**Commands from the API to the worker** (`WorkerCommand`, a union on `type`):
`start_run` (run ID, prompt, attachments, a `ProjectRef` with a project ID and
an optional revision, never a raw path, and settings: `maxHealAttempts`,
absent means 5, and `costCap`), `resume_run` (run ID, gate ID, decision
`approve`, `edit` or `reject`, an optional `editedPlan` and `comment`) and
`stop_run`.

**Tool calls** (`ToolMessage`): the worker sends `tool_request` (run ID,
agent, optional subagent, tool name, arguments); the API answers with one of
`tool_result`, `tool_error` (`denied`, `not_found`, `invalid_arguments`,
`failed`, `timeout`) or `tool_needs_approval` (with the gate the person
answers). Transport is left to Phase 2.

**Decisions taken in Step 3**

| Decision | Choice | Why |
|---|---|---|
| Field names | **camelCase everywhere** (your decision after Phase 1). Field names the Phase 1 prompt gave in snake_case are camelCase in the contract: `filesAllowed`, `dependsOn`, `maxHealAttempts`, `costCap`, `projectId`, `editedPlan`, `mediaType`, `sizeBytes`. Enum values and `type` discriminators are values, not field names, and keep the prompt's spelling (`prompt_optimizer`, `api_backend`, `start_run`, `needs_approval`; `cost_cap` is also a `run.stopped` reason) | One convention for every field, matching the existing messages |
| Stopping | `run.stopped` is the new event that says a run was stopped and why. `run.failed` with reason `stopped` stays, so screens built on it keep working | "Keep the existing ones working" |
| Tool results in events | `tool.result` carries `ok`, a one-line `summary` and an `error`, not the full result; the full result is in the worker's `tool_result` message | Events go to the screens and are stored; a file's whole content does not belong in every event |
| Tool responses | Three message types (`tool_result`, `tool_error`, `tool_needs_approval`) in a union on `type`, rather than one message with a `status` field | The wire rule: unions use `type` |

## Phase 2, Step 0: what the API stores, and its bodies

New schema files: `chat`, `settings`, `api`.

- **Chats** (`chat.schema.json`): `Chat` (with its `messages[]` and `runIds[]`)
  and `ChatSummary` (the list row: no messages, plus `status`,
  `lastMessage`, `projectName`, `folderMissing`).
- **Settings** (`settings.schema.json`): `setupComplete`, `projectId` (null
  until a project is chosen), `costCap`, `models` (one model per agent, all
  seven required), `approvals`, and `modelKeys[]`, which lists keys by ID,
  provider and time added. **A settings message never carries a key.** Keys are
  written through `PUT /api/secrets/model-key` (`StoreModelKeyRequest`) and are
  never returned.
- **Runs** are stored as `RunSummary` plus their events. `RunPhase` gains
  `interrupted` and `RunFailReason` gains `interrupted`: a run that was in
  progress when the API stopped is marked so on the next start and keeps its
  events.
- **Plan**: already in the schema (`plan.schema.json`); the API stores it as
  part of the `plan.proposed` event and the gate.
- **Sign-in stays in the web app.** It is local to the browser and the API
  does not see it.
- **API bodies** (`api.schema.json`, `$defs` only, one fixture folder each
  under `contracts/fixtures/*/api.<Body>`): `ApiError`, `HealthReport`,
  `ProjectList`, `OpenProjectRequest`, `ProjectFileList`, `ChatList`,
  `CreateChatRequest`, `AppendMessageRequest`, `StartRunRequest`, `RunList`,
  `ResolveGateRequest`, `SequencedEvent`, `EventList`, `EventAck`,
  `AgentModelsPatch`, `SettingsPatch`, `StoreModelKeyRequest`.
  `docs/architecture.md` lists the endpoints that use them.
- `run-event.schema.json` now keeps its union in `$defs/RunEvent` (the root is a
  `$ref` to it), so other files can refer to it; no event changed.

| Decision | Choice | Why |
|---|---|---|
| `run.stopped` and `run.failed` | **Both stay.** The worker sends `run.stopped` when a run is stopped (by you or by the cost cap) and also `run.failed` with reason `stopped`, as the mock does. **Screens should move to `run.stopped` later**; when they have, `run.failed` with reason `stopped` can be retired in a new contract version | Phase 2 prompt, Step 0.4 |
| Absent vs null in a patch | In `SettingsPatch`, an absent field is left as it is and `projectId: null` clears the project (the setup screen's "Change" button). C# models such a field (optional and nullable) as `Optional<T?>`, which tells the two apart and writes back exactly what it read. TypeScript and Python already do | A patch must be able to clear a value |
| Schema checks in C# | `KrevuJson.Read` checks the raw JSON against the schema files, which are embedded in `Krevu.Contracts`, before reading it into a type (`ContractSchemas`, using JsonSchema.Net 9.7.1). C# types cannot say `minLength` or `minimum`; the schema can | Step 3 asks for every body to be validated against the schema, and the invalid fixtures (empty prompt, `seq` 0) showed the gap |
| Web app types | The web app keeps its own `Chat` and `Settings` types (times as epoch milliseconds, as today). The real API client converts at the edge | No screen changes in Phase 2 |

## Generators (Step 4)

`scripts\gen-contracts.ps1` regenerates all three from `contracts/schema/`.
Every generated file starts with a header saying it is generated and must not
be edited by hand.

| Language | Output | Generator | Why |
|---|---|---|---|
| TypeScript | `web/src/api/generated/contracts.ts` | [json-schema-to-typescript](https://github.com/bcherny/json-schema-to-typescript) 15.0.4, a web dev dependency, driven by `contracts/gen/gen_ts.mjs` | Tested: unions come out as plain TypeScript unions of interfaces with literal `type`s, which narrow correctly in `switch (e.type)`. The script merges the schema files first, so shared types (`AgentId`) are declared once |
| Python | `worker/krevu_worker/contracts/*.py` | [datamodel-code-generator](https://github.com/koxudaxi/datamodel-code-generator) 0.106.0 (pinned in `worker/requirements-dev.txt`), Pydantic v2 models | Tested: with the `discriminator` annotation every union is `Field(discriminator='type')`; `additionalProperties: false` becomes `extra='forbid'`. `--type-mappings date-time=string` keeps times as the exact ISO text, so a message read and written back is unchanged |
| C# | `api/Krevu.Contracts/Contracts.g.cs` | Our own, `contracts/gen/gen_csharp.py` | Tested NSwag/NJsonSchema 14.8 (`jsonschema2csclient`): it fails on 2020-12 `$defs` references across files, and it models polymorphism only as `allOf` inheritance, not `oneOf` unions. Quicktype could not be tested here (running a downloaded package was blocked). The prompt allows hand-written C# in that case; a small generator for exactly the schema subset we use is better, because the drift check then covers C# too. It emits sealed records, `[JsonPolymorphic]`/`[JsonDerivedType]` on `type`, `[JsonRequired]`, and enums with `[JsonStringEnumMemberName]`, and fails loudly on any schema construct it does not know |

Hand-written, next to the generated code (the same in each language, held to
the same fixtures):

- **Plan rules**: `web/src/api/planRules.ts`, `worker/krevu_worker/plan_rules.py`, `api/Krevu.Contracts/PlanRules.cs`.
- **Reading and writing**: `KrevuJson` (C#) and `krevu_worker.contract_io` (Python) read strictly (no type coercion, unknown fields are errors, the contract version must be 1) and apply the plan rules to every plan a message carries.
- `web/src/api/events.ts` keeps the one runtime list of event types, keyed by the generated `RunEventType` so the compiler rejects a list that misses one.

Two things the C# generator had to get right, found by the tests:

- A record has one base, but `ToolResult` is in two unions (`ToolMessage` and `ToolResponse`). Unions whose members are a subset of another nest (`ToolResult : ToolResponse : ToolMessage`), so both deserialize.
- A free-form object (tool `arguments`, `result`) is a `JsonObject`, not a `JsonElement`, so an array in its place is refused as the schema says.

## Before Phase 1 (read from the code)

Read from `web/src/api/` on 2026-12-02: `events.ts` (the `RunEvent` union),
`interfaces.ts` (the `Api` the screens call), `types.ts` (domain types) and
`mock/` (the only backend). Screens never import the mock; they call `useApi()`.

**How a screen sees an event.** Only two files touch `RunEvent` values: the
mock engine (`api/mock/mockRunEngine.ts`) writes them, and
`features/runs/runView.ts` folds them one by one into a `RunView`. Screens read
the `RunView`. So "screens" below means the files that read a `RunView` field
the event sets, found by searching for reads through a run view (`v.x`,
`view.x`, `cur.view.x`). `GateCard.tsx` also reads `plan.proposed` and
`file.changed` directly from `runs.events()`.

### The event envelope

| Field | Type | Notes |
|---|---|---|
| `type` | one of 25 strings | The discriminator, e.g. `run.started` |
| `runId` | string | |
| `at` | number | **Epoch milliseconds**, not an ISO string |
| `payload` | object | Shape depends on `type` |

No message carries a contract version.

### Events (25)

| Event | Payload fields | RunView fields it sets | Screens that read those fields |
|---|---|---|---|
| `run.started` | `{ chatId: string; projectId: string; prompt: string }` | activity, chatId, prompt, startedAt, status | palette/CommandPalette.tsx, workspace/EditorPane.tsx, workspace/RunPanel.tsx, workspace/WorkspaceTopBar.tsx, workspace/layout.ts, workspace/pipeline/PipelineGraph.tsx, workspace/pipeline/PipelineStrip.tsx, workspace/pipeline/model.ts, workspace/report.ts, workspace/terminalSummary.ts |
| `plan.proposed` | `{ version: number; markdown: string; estimatedCost: number; files: string[] }` | plan | workspace/EditorPane.tsx, workspace/GateCard.tsx, workspace/hooks.ts |
| `gate.opened` | `{ gateId: string; kind: GateKind; title: string; detail: string; estimatedCost: number; path?: string }` | activity, doing, gate, nodes, status | ide/IdePage.tsx, palette/CommandPalette.tsx, workspace/EditorPane.tsx, workspace/GateCard.tsx, workspace/RunPanel.tsx, workspace/WorkspacePage.tsx, workspace/WorkspaceTopBar.tsx, workspace/hooks.ts, workspace/layout.ts, workspace/pipeline/PipelineGraph.tsx, workspace/pipeline/PipelineStrip.tsx, workspace/pipeline/model.ts, workspace/report.ts, workspace/terminalSummary.ts |
| `gate.resolved` | `{ gateId: string; kind: GateKind; decision: 'approved' \| 'rejected'; reason?: string; edited?: boolean }` | activity, gate, nodes, status | as `gate.opened` |
| `agent.started` | `{ agent: AgentId; step: string }` | activity, doing, nodes, status | palette/CommandPalette.tsx, workspace/EditorPane.tsx, workspace/RunPanel.tsx, workspace/WorkspaceTopBar.tsx, workspace/layout.ts, workspace/pipeline/PipelineGraph.tsx, workspace/pipeline/PipelineStrip.tsx, workspace/pipeline/model.ts, workspace/report.ts, workspace/terminalSummary.ts |
| `agent.progress` | `{ agent: AgentId; message: string; tool?: string }` | activity, doing | workspace/RunPanel.tsx, workspace/pipeline/PipelineStrip.tsx, workspace/report.ts |
| `agent.finished` | `{ agent: AgentId; summary: string }` | activity, nodes | workspace/RunPanel.tsx, workspace/pipeline/PipelineGraph.tsx, workspace/pipeline/model.ts, workspace/report.ts |
| `log.line` | `{ agent?: AgentId; stream: 'stdout' \| 'stderr' \| 'system'; text: string }` | logs | workspace/TerminalPane.tsx, workspace/terminalSummary.ts |
| `file.changed` | `{ path: string; before: string \| null; after: string; agent: AgentId \| 'user' }` | files | workspace/WorkspacePage.tsx, workspace/report.ts, workspace/useCurrent.ts (and GateCard.tsx, from the event) |
| `tests.started` | `{ tests: string[] }` | activity, status, testRuns, tests | palette/CommandPalette.tsx, workspace/EditorPane.tsx, workspace/RunPanel.tsx, workspace/TerminalPane.tsx, workspace/WorkspaceTopBar.tsx, workspace/layout.ts, workspace/pipeline/PipelineGraph.tsx, workspace/pipeline/PipelineStrip.tsx, workspace/pipeline/model.ts, workspace/report.ts, workspace/terminalSummary.ts |
| `tests.failed` | `{ failed: FailedTest; results: TestResult[] }` | activity, doing, failedNode, failing, nodes, status, testRuns, tests | ide/IdePage.tsx, palette/CommandPalette.tsx, workspace/EditorPane.tsx, workspace/RunPanel.tsx, workspace/TerminalPane.tsx, workspace/WorkspaceTopBar.tsx, workspace/layout.ts, workspace/pipeline/PipelineGraph.tsx, workspace/pipeline/PipelineStrip.tsx, workspace/pipeline/model.ts, workspace/report.ts, workspace/terminalSummary.ts |
| `heal.attempt` | `{ attempt: number; max: number; path: string; diff: string; hint?: string }` | doing, handback, heal, status, testRuns | palette/CommandPalette.tsx, workspace/EditorPane.tsx, workspace/RunPanel.tsx, workspace/TerminalPane.tsx, workspace/WorkspacePage.tsx, workspace/WorkspaceTopBar.tsx, workspace/layout.ts, workspace/pipeline/PipelineGraph.tsx, workspace/pipeline/PipelineStrip.tsx, workspace/pipeline/model.ts, workspace/report.ts, workspace/terminalSummary.ts |
| `heal.exhausted` | `{ attempts: number; path: string; lastDiff: string }` | doing, handback, status | palette/CommandPalette.tsx, workspace/EditorPane.tsx, workspace/RunPanel.tsx, workspace/WorkspacePage.tsx, workspace/WorkspaceTopBar.tsx, workspace/layout.ts, workspace/pipeline/PipelineGraph.tsx, workspace/pipeline/PipelineStrip.tsx, workspace/pipeline/model.ts, workspace/report.ts, workspace/terminalSummary.ts |
| `heal.stopped` | `{ attempt: number }` | activity, doing, handback, status | as `heal.exhausted` |
| `rounds.exhausted` | `{ counters: RunCounters; history: DeveloperRound[]; detail: string }` | activity, doing, handback, status | workspace/RunPanel.tsx, workspace/terminalSummary.ts |
| `tests.passed` | `{ results: TestResult[] }` | activity, failedNode, failing, handback, nodes, testRuns, tests | ide/IdePage.tsx, workspace/EditorPane.tsx, workspace/RunPanel.tsx, workspace/TerminalPane.tsx, workspace/WorkspacePage.tsx, workspace/pipeline/PipelineGraph.tsx, workspace/pipeline/model.ts, workspace/report.ts, workspace/terminalSummary.ts |
| `review.opened` | `{ files: string[]; summary: string }` | review | workspace/GateCard.tsx |
| `run.paused` | `{ reason: 'user' \| 'user-edit' \| 'budget'; detail?: string }` | activity, pausedDetail, pausedReason, status | palette/CommandPalette.tsx, workspace/EditorPane.tsx, workspace/RunPanel.tsx, workspace/WorkspaceTopBar.tsx, workspace/layout.ts, workspace/pipeline/PipelineGraph.tsx, workspace/pipeline/PipelineStrip.tsx, workspace/pipeline/model.ts, workspace/report.ts, workspace/terminalSummary.ts |
| `run.resumed` | `{ note?: string }` | activity, budget, pausedDetail, pausedReason, status | as `run.paused` |
| `user.edited` | `{ path: string }` | activity, userEdits | workspace/RunPanel.tsx, workspace/report.ts |
| `steer.received` | `{ text: string }` | activity | workspace/RunPanel.tsx, workspace/report.ts |
| `files.reverted` | `{ paths: string[] }` | activity, files | workspace/RunPanel.tsx, workspace/WorkspacePage.tsx, workspace/report.ts, workspace/useCurrent.ts |
| `budget.reached` | `{ cost: number; cap: number }` | budget | workspace/RunPanel.tsx |
| `run.finished` | `{ stats: RunSummaryStats }` | activity, doing, finished, gate, status | ide/IdePage.tsx, palette/CommandPalette.tsx, workspace/EditorPane.tsx, workspace/GateCard.tsx, workspace/RunPanel.tsx, workspace/WorkspacePage.tsx, workspace/WorkspaceTopBar.tsx, workspace/hooks.ts, workspace/layout.ts, workspace/pipeline/PipelineGraph.tsx, workspace/pipeline/PipelineStrip.tsx, workspace/pipeline/model.ts, workspace/report.ts, workspace/terminalSummary.ts |
| `run.failed` | `{ reason: 'stopped' \| 'rejected' \| 'rolled-back'; message: string }` | doing, failure, gate, nodes, status | as `run.finished` |
| `cost.updated` | `{ cost: number; tokens: number }` | cost, tokens | workspace/GateCard.tsx, workspace/WorkspaceTopBar.tsx |

Every event also sets `lastAt`. Four `RunView` fields are set but read by no
screen: `chatId`, `startedAt`, `lastAt` and `tokens`.

### The API the screens call (`interfaces.ts`)

Reads are synchronous over a local cache; every part has `subscribe`.
`StartBlock` is `'docker' | 'no-key' | 'offline' | 'folder-missing'`.

| Interface | Method | Signature (abridged) | Called from |
|---|---|---|---|
| `auth` | `current` | `() => Session \| null` | `useSession` in `api/index.ts` |
| `auth` | `signIn` | `({ email, password, remember }) => Promise<SignInResult>` | components/auth/SignInForm.tsx |
| `auth` | `signOut` | `() => void` | settings/SettingsPage.tsx |
| `auth` | `oauthRedirect` | `(provider: 'github' \| 'google') => void` | components/auth/SignInForm.tsx |
| `auth` | `subscribe` | `(cb) => Unsubscribe` | `useSession` in `api/index.ts` |
| `settings` | `get` | `() => Settings` | chats/useOpenChat.ts, settings/SettingsPage.tsx, `useSettings` |
| `settings` | `update` | `(patch: SettingsPatch) => void` | chats/useOpenChat.ts, settings/SettingsPage.tsx, setup/SetupPage.tsx, workspace/OpenFolderDialog.tsx, workspace/WorkspaceTopBar.tsx |
| `settings` | `addModelKey` | `(provider, key) => void` | settings/SettingsPage.tsx, setup/SetupPage.tsx |
| `settings` | `removeModelKey` | `(id) => void` | settings/SettingsPage.tsx |
| `settings` | `testModelKey` | `(key) => Promise<{ ok, message }>` | settings/SettingsPage.tsx, setup/SetupPage.tsx |
| `settings` | `checkDocker` | `() => Promise<{ running }>` | setup/SetupPage.tsx, stubs/StubPage.tsx, workspace/PromptBox.tsx |
| `settings` | `resetDemoData` | `() => void` | settings/SettingsPage.tsx |
| `settings` | `subscribe` | `(cb) => Unsubscribe` | `useSettings` in `api/index.ts` |
| `projects` | `list` | `() => Project[]` | chats/ChatsDrawer.tsx, workspace/WorkspaceTopBar.tsx |
| `projects` | `get` | `(id) => Project \| undefined` | setup/SetupPage.tsx, workspace/useCurrent.ts |
| `projects` | `add` | `(folder) => Project` | setup/SetupPage.tsx, workspace/OpenFolderDialog.tsx |
| `projects` | `addDemo` | `() => Project` | setup/SetupPage.tsx, workspace/OpenFolderDialog.tsx |
| `projects` | `locate` | `(id, folder) => void` | workspace/OpenFolderDialog.tsx |
| `projects` | `files` | `(id) => ProjectFile[]` | workspace/useCurrent.ts |
| `projects` | `writeFile` | `(id, path, content) => void` | workspace/useCurrent.ts |
| `projects` | `subscribe` | `(cb) => Unsubscribe` | chats/ChatsDrawer.tsx, workspace/WorkspaceTopBar.tsx, workspace/useCurrent.ts |
| `chats` | `list` | `(filter?: ChatFilter) => ChatSummary[]` | chats/ChatsDrawer.tsx, palette/CommandPalette.tsx, workspace/WorkspaceTopBar.tsx |
| `chats` | `get` | `(id) => ChatSummary \| undefined` | chats/useOpenChat.ts, workspace/useCurrent.ts |
| `chats` | `create` | `({ projectId, prompt }) => Chat` | workspace/useStartRun.ts |
| `chats` | `append` | `(id, msg) => void` | workspace/RunPanel.tsx, workspace/useStartRun.ts |
| `chats` | `rename` | `(id, title) => void` | chats/ChatsDrawer.tsx, workspace/WorkspaceTopBar.tsx |
| `chats` | `pin` | `(id, pinned) => void` | chats/ChatsDrawer.tsx |
| `chats` | `archive` | `(id, archived) => void` | chats/ChatsDrawer.tsx |
| `chats` | `remove` | `(id) => void` | chats/ChatsDrawer.tsx, workspace/RunPanel.tsx, workspace/useStartRun.ts |
| `chats` | `restore` | `(id) => void` | chats/ChatsDrawer.tsx, workspace/RunPanel.tsx |
| `chats` | `duplicate` | `(id) => Chat` | chats/ChatsDrawer.tsx |
| `chats` | `exportMarkdown` | `(id) => string` | chats/ChatsDrawer.tsx |
| `chats` | `summarize` | `(id, mode: 'continue' \| 'new') => Chat` | workspace/RunPanel.tsx |
| `chats` | `subscribe` | `(cb) => Unsubscribe` | chats/ChatsDrawer.tsx, palette/CommandPalette.tsx, workspace/WorkspaceTopBar.tsx, workspace/useCurrent.ts |
| `runs` | `start` | `({ chatId, prompt }) => Promise<{ ok: true, runId } \| { ok: false, reason: StartBlock }>` | workspace/useStartRun.ts |
| `runs` | `get` | `(runId) => RunSummary \| undefined` | none outside `api/` |
| `runs` | `list` | `() => RunSummary[]` | runs/hooks.ts |
| `runs` | `events` | `(runId) => RunEvent[]` | runs/hooks.ts, workspace/GateCard.tsx |
| `runs` | `subscribe` | `(runId, cb: (e: RunEvent) => void) => Unsubscribe` | runs/hooks.ts |
| `runs` | `subscribeAll` | `(cb) => Unsubscribe` | runs/hooks.ts |
| `runs` | `approve` | `(runId, gateId, editedPlan?) => void` | palette/CommandPalette.tsx, workspace/GateCard.tsx, workspace/hooks.ts |
| `runs` | `reject` | `(runId, gateId, reason) => void` | workspace/GateCard.tsx |
| `runs` | `pause` | `(runId) => void` | palette/CommandPalette.tsx, workspace/WorkspaceTopBar.tsx |
| `runs` | `resume` | `(runId) => void` | palette/CommandPalette.tsx, workspace/RunPanel.tsx, workspace/WorkspaceTopBar.tsx |
| `runs` | `stop` | `(runId) => void` | palette/CommandPalette.tsx, workspace/RunPanel.tsx, workspace/WorkspaceTopBar.tsx |
| `runs` | `stopHealing` | `(runId) => void` | workspace/RunPanel.tsx |
| `runs` | `retryWithHint` | `(runId, hint) => void` | workspace/RunPanel.tsx |
| `runs` | `rollBack` | `(runId) => void` | workspace/RunPanel.tsx |
| `runs` | `userEdit` | `(runId, path, content) => void` | workspace/useCurrent.ts |
| `runs` | `steer` | `(runId, text) => void` | workspace/RunPanel.tsx |
| `runs` | `raiseCap` | `(runId, by) => void` | workspace/RunPanel.tsx |

### Domain types (`types.ts`)

| Type | Fields |
|---|---|
| `AgentId` | `'architect' \| 'apiDev' \| 'dbDev' \| 'authDev' \| 'tests' \| 'review'` (labels: Architect, API dev, DB dev, Auth dev, Tests, Review) |
| `GateKind` | `'plan' \| 'write' \| 'review'` |
| `FailedTest` | `name`, `message` (plain words), `quote` (the failing line, as printed) |
| `RunSummaryStats` | `filesChanged`, `testsPassing`, `testsTotal`, `cost`, `durationMs` |
| `TestResult` | `name`, `status: 'pass' \| 'fail' \| 'pending'`, `ms?` |
| `Session` | `userId`, `email`, `name` |
| `ModelKey` | `id`, `provider`, `key`, `addedAt` (epoch ms) |
| `DevSwitches` | `dockerDown`, `noModelKey`, `healingExhausted`, `slowMode`, `modelApiOffline` (booleans) |
| `Settings` | `setupComplete`, `modelKeys`, `projectId: string \| null`, `costCap` (USD per run), `models: Record<AgentId, string>`, `approvals: { gateBeforeWrite }`, `dev: DevSwitches` |
| `Project` | `id`, `name`, `folder`, `folderExists`, `branch` |
| `ProjectFile` | `path`, `content` |
| `ChatStatus` | `'running' \| 'needs-you' \| 'done' \| 'failed' \| 'idle'` |
| `ChatMessage` | `id`, `role: 'user' \| 'crew' \| 'system'`, `text`, `at` (epoch ms) |
| `Chat` | `id`, `title`, `projectId`, `createdAt`, `updatedAt` (epoch ms), `pinned`, `archived`, `messages`, `runIds` |
| `ChatSummary` | `Chat` plus `status`, `lastMessage`, `projectName`, `folderMissing` |
| `RunPhase` | `planning`, `plan-gate`, `building`, `write-gate`, `testing`, `healing`, `handback`, `review-gate`, `done`, `failed` |
| `RunSummary` | `id`, `chatId`, `projectId`, `prompt`, `phase: RunPhase`, `paused`, `startedAt`, `finishedAt?` (epoch ms), `cost` |

### Unknown or inconsistent

- **Event count.** The project deck and script say "15 typed events in four groups". The code has 25, and no grouping exists in the code: the four groups are unknown.
- **Commands to a worker, tool calls, attachments, skills, and plans with tasks** do not exist in the code. A plan is Markdown plus a file list (`plan.proposed`).
- **Who emits each event in the real system** is unknown: only the mock exists.
- **Times** are epoch milliseconds everywhere. The Phase 1 wire rule asks for ISO 8601 strings.

## Phase 3, Step 0: what changed

- **A stopped run ends with `run.stopped` alone.**
  - The mock, the fake worker and the API no longer send `run.failed` with
    reason `stopped` after it.
  - `RunStoppedPayload.detail` carries the sentence the chat and the run panel
    show: "You stopped the run." or "Stopped at your cost cap of $X.".
  - The API sets the run's phase to `failed` on `run.stopped`. The web app's
    `runView` shows the "Stopped" card from it.
  - `RunFailReason` keeps `stopped` only so runs stored before Phase 3 still
    read; both events in such a run are handled.
  - The golden runs `stop-at-plan` and `heal-exhausted` changed accordingly
    (re-recorded from the mock); the other three did not change.
- **`ChatPatch`** (`PATCH /api/chats/{id}`): `title`, `pinned`, `archived`,
  `removed`, at least one of them. A removed chat leaves every list and `GET`.
  `removed: false` restores it.
- **`TestModelKeyRequest` / `TestModelKeyResult`** (`POST
  /api/secrets/model-key/test`):
  - `called` says whether one tiny real call was made.
  - The message never holds the key or the provider's answer.
- **The real model needs a stored key.** With `KREVU_MODEL=deepseek`, starting a
  run without one answers `{ok: false, reason: "no-key"}`. With the scripted
  model no key is needed.
