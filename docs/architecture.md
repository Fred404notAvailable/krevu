# Architecture (Phase 2)

Three processes on one machine. The browser shows the app; the C# API owns
the data and every decision about tools; the Python worker runs the crew.

```
 browser (web app)                C# API (Krevu.Api)                 Python worker
 ─────────────────                ──────────────────                 ─────────────
  REST  /api/...      ───────▶    127.0.0.1:5317       ── commands ──▶  127.0.0.1:<random>
  WS    /api/runs/{id}/stream ◀── SQLite, secrets      ◀── events ───   POST /internal/events
                                  tool policy, audit   ◀── tools ────   POST /internal/tool
```

The web app keeps its mock backend and uses it by default. `VITE_API=real`
selects the HTTP + WebSocket client instead (Step 6).

## Decided

These were decided before Phase 2 and are recorded here as given.

| Topic | Decision |
|---|---|
| Browser to API | REST plus a WebSocket event stream. The client sends `afterSeq`; the API replays the stored events after it, then goes live. |
| API to worker | The worker is a child process of the API. Both sides speak HTTP on 127.0.0.1, each on a random port, with a per-launch token passed in environment variables. The API sends commands; the worker sends events and tool requests. A tool request is a blocking call. |
| Binding | The API listens on 127.0.0.1 only. `/internal/...` needs the token. WebSocket and CORS check `Origin`. |
| Order | The API gives every event a per-run, strictly increasing `seq`. |
| Restart | When the API starts, runs that were in progress are marked `interrupted` and keep their events. |

## How the decisions are carried out

**Ports.** The API listens on `http://127.0.0.1:5317` (`KREVU_API_PORT`
overrides it). It picks a free port for the worker when it starts it. The web
dev server stays on 5173 and proxies `/api` and `/health` (including the
WebSocket) to the API, so the browser sees one origin.

**Data folder.** `%LOCALAPPDATA%\Krevu\` (`KREVU_DATA_DIR` overrides it):
`krevu.db` (SQLite) and `logs\`. Model keys are not in it: they go to the
Windows Credential Manager (target `Krevu/model-key/<id>`).

**Worker launch.** The API starts `worker\.venv\Scripts\python -m krevu_worker`
with these environment variables:

| Variable | Meaning |
|---|---|
| `KREVU_API_URL` | `http://127.0.0.1:<api port>` |
| `KREVU_WORKER_PORT` | The port the worker listens on |
| `KREVU_TOKEN` | 32 random bytes, base64url, new on every launch |

Both directions send `Authorization: Bearer <token>`. The token is never
logged, stored or returned. The worker is put in a Windows job object with
"kill on job close", so it dies with the API even if the API is killed. If it
exits, the supervisor starts it again (1 s, 2 s, 4 s ... up to 30 s apart) with
a new port and token; `/health` says `restarting` meanwhile. Runs the worker was
playing when it died are marked `interrupted`.

**Commands (API → worker).** `POST /commands` on the worker with one
`WorkerCommand` (`start_run`, `resume_run`, `stop_run`); the worker answers
`202` at once and acts in the background. `GET /health` on the worker answers
`200` when it is ready.

**Events (worker → API).** `POST /internal/events` with one `RunEvent`. The
API validates it against the schema, gives it the next `seq` for its run in the
same database transaction that stores it, pushes it to the run's WebSocket
subscribers, and answers `EventAck {seq}`. The worker sends events one at a
time and in order, so the stored order is the order the worker produced.
Events are append-only; `(runId, seq)` is unique.

**Tool requests (worker → API).** `POST /internal/tool` with a `ToolRequest`;
the answer is a `ToolResponse`, and the worker waits for it. The API decides by
policy, writes an audit row for every request (allowed or not), and does not
run tools in Phase 2:

| Request | Answer |
|---|---|
| A read-only tool (`read_file`, `list_files`, `search`) on paths inside the project's workspace | `tool_result` with `{"executed": false}`: allowed, but not run in Phase 2 |
| Any path outside the workspace, or in or containing a forbidden root | `tool_error`, code `denied` |
| Anything else (writes, commands, network) | `tool_needs_approval` with a new gate; the worker waits for `resume_run` on that gate |

Paths are checked by the path confinement function (Step 4,
`Krevu.Api.Services.PathGuard`): `..` segments, UNC paths, device paths
(`\\?\`, `\\.\`, CON, NUL, COM1 ...), alternate data streams, drive-relative
paths and names ending in a dot or space are refused from the text alone; then
the path is canonicalized, every symbolic link and junction along it (and along
the workspace root) is followed, and the result must be inside the workspace,
compared case-insensitively. Forbidden roots come from
`vault-tools/devcrew.config.yaml` (`mcp.forbidden_roots`) plus the Krevu repo
and the vault data folder, which are always added, as the vault tools do. A
workspace may not be, be inside or contain a forbidden root; such a folder is
refused when opened as a project (`403`) and every path in it is denied.

**What the API writes itself.** The worker does not know which chat a run
belongs to, so the API writes `run.started` (seq 1) when it creates the run and
then sends `start_run`. The crew's messages in the chat ("Plan ready for your
review.", "Tests pass.", "Done. ...") are written by the API when the events
that cause them are stored, with the mock engine's words
(`ChatService.SayForEventAsync`). The run summary's phase, pause and cost
follow the events the same way the mock's do (`RunState`). If the worker cannot
be reached, Stop ends the run itself (`run.stopped`, then `run.failed`).

**Restart.** On start, before it accepts requests, the API finds every run
whose phase is not `done`, `failed` or `interrupted`, sets the phase to
`interrupted`, and appends one event to it: `run.failed` with reason
`interrupted`. Its earlier events are kept and replayed as usual.

**Origin and host checks.** Allowed origins are the API's own
(`http://127.0.0.1:5317`, `http://localhost:5317`) and the web dev server's
(`http://localhost:5173`, `http://127.0.0.1:5173`); `KREVU_ALLOWED_ORIGINS`
replaces the list. A REST request whose `Origin` is not on the list is refused
with `403`. A WebSocket upgrade must carry an allowed `Origin`; one without it
or with another is refused with `403`. The `Host` header must be `127.0.0.1`
or `localhost`, which stops DNS rebinding. `/internal/...` refuses any request
without the right token (`401`) before reading its body.

**Validation.** Every request body is checked against `contracts/schema`
(the C# contracts library embeds the schema files) before it is used. An
invalid body gets `400` with an `ApiError` (`invalid_body`, one line per
problem in `details`).

**Logs.** Structured (JSON lines) to `logs\api-<date>.jsonl` and the console.
A redacting layer replaces any value whose name contains `key`, `token`,
`secret`, `password` or `authorization`, and anything that looks like a bearer
token or an API key (`sk-...`), with `[redacted]`.

**Running it.** `scripts\dev.ps1` builds and starts the API (which starts the
worker), starts the web app with `VITE_API=real` on 5173, waits for `/health`
and prints the address. Vite forwards `/api` (WebSocket included) and `/health`
to the API (`KREVU_API_URL`). Ctrl+C stops both; the worker sits in the API's
job object and goes with it. Options: `-ApiPort`, `-WebPort`, `-DataDir`,
`-WorkerSpeed`. Without `VITE_API=real` the web app uses the mock, as before.

## The worker's graph (Phase 3)

`KREVU_WORKER_ENGINE=graph` (the default) plays each run as a LangGraph graph
(`worker/krevu_worker/graph/runner.py`):

    prompt_optimizer -> architect -> open_gate1 -> gate1 -approve/edit-> develop (waves) -> qa -> security -> review
                            ^-------- reject (at most 3 plans) --+                     heal, secfix, revfix: back to qa
                                                                  open_review -> review_gate -> export -> commit
                                                                  (changes: back to qa; roundcap: hand back)

- **Every node is real** (Phase 5): the Prompt Optimizer, the Architect, the Developer (`develop`
  and the fix nodes `heal`, `secfix`, `revfix`, `changes`), QA, Security, Review and DevOps
  (`commit`), on the model (docs/model.md) and the API's tools. docs/agents.md says what each
  does; docs/security-review-devops.md has the loops, their counters and the git rules. The
  Phase 2 fake engine (`KREVU_WORKER_ENGINE=fake`) is kept only for the Phase 2 scenarios; the
  graph uses nothing from it.
- **Real pauses.** `gate1`, `review_gate` and `handback` are LangGraph
  interrupts. The checkpoint is saved and the run's thread ends.
- **Checkpoints.** SQLite at `<data folder>/worker/checkpoints.db`, with one
  thread per run ID. The API passes `KREVU_DATA_DIR`. A per-run cost ledger
  sits in the same file.
- **Restarts.**
  - On an API restart or a worker crash, a run in the middle of a step is
    marked `interrupted` (`ResumePhase` remembers its phase) and flagged
    `RecoverPending`.
  - A run waiting at a gate or a hand-back is left as it is.
  - When a worker launch is ready, the API sends `recover_run` for both. A
    waiting run goes on waiting and can be answered. An interrupted run
    restarts from its last completed node, and its `run.resumed` puts it back
    in its phase.
  - A node that did not finish runs again from its start, so its first events
    can appear twice.
- **Stop, pause and the cap.** These are checked before every model call,
  every tool call and between scripted steps. A run stopped at its cap
  (`run.stopped` `cost_cap`) continues from where it stopped after `raise_cap`.
- **The model key** (`KREVU_MODEL=deepseek` only).
  - When the supervisor starts the worker, it reads the newest key for
    `config/model.json`'s provider from the credential store and sets
    `KREVU_DEEPSEEK_API_KEY` in the worker's environment.
  - It never inherits the variable from its own environment, and in scripted
    mode it never sets it.
  - Storing or removing a key starts the worker again at once.
  - The key is added to the log redactor. It is never in a command, event, log
    line, file or prompt.
- **The fake engine.** `KREVU_WORKER_ENGINE=fake` plays the Phase 2 script
  without checkpoints. The golden end-to-end tests use it.

## Endpoints

All bodies are in `contracts/schema/api.schema.json` unless named otherwise.

| Method and path | Body | Answer | `useApi()` |
|---|---|---|---|
| `GET /health` | | `HealthReport` | |
| `GET /api/projects` | | `ProjectList` | `projects.list` |
| `GET /api/projects/{id}` | | `Project` | `projects.get` |
| `POST /api/projects` | `OpenProjectRequest` | `Project` | `projects.add` |
| `POST /api/projects/demo` | | `Project` | `projects.addDemo` |
| `GET /api/projects/{id}/files` | | `ProjectFileList` | `projects.files` |
| `GET /api/chats` | | `ChatList` | `chats.list`, `chats.get` |
| `POST /api/chats` | `CreateChatRequest` | `Chat` | `chats.create` |
| `GET /api/chats/{id}` | | `Chat` (404 when removed) | (opening a chat) |
| `PATCH /api/chats/{id}` | `ChatPatch` | `Chat` | `chats.rename`, `pin`, `archive`, `remove` (`removed: true`), `restore` (`removed: false`) |
| `POST /api/chats/{id}/messages` | `AppendMessageRequest` | `Chat` | `chats.append` |
| `POST /api/runs` | `StartRunRequest` | `StartRunResult` | `runs.start` |
| `GET /api/runs` | | `RunList` | `runs.list` |
| `GET /api/runs/{id}` | | `RunSummary` | `runs.get` |
| `GET /api/runs/{id}/events?afterSeq=n` | | `EventList` | `runs.events` |
| `POST /api/runs/{id}/gates/{gateId}` | `ResolveGateRequest` | `204` | `runs.approve`, `runs.reject` |
| `POST /api/runs/{id}/stop` | | `204` | `runs.stop` |
| `GET /api/settings` | | `Settings` | `settings.get` |
| `PATCH /api/settings` | `SettingsPatch` | `Settings` | `settings.update` |
| `PUT /api/secrets/model-key` | `StoreModelKeyRequest` | `204` | `settings.addModelKey` |
| `POST /api/runs/{id}/pause` | | `202` | `runs.pause`: `pause_run`; the worker pauses before its next step (`run.paused`) |
| `POST /api/runs/{id}/continue` | | `202` | `runs.resume`: `continue_run` (`run.resumed`) |
| `POST /api/runs/{id}/cap` | `RaiseCapRequest` | `202` | `runs.raiseCap`: `raise_cap` with the new cap; a run stopped at its cap continues |
| `POST /api/runs/{id}/recover` | | `202` (409 unless interrupted) | `runs.recover`: `recover_run`; the run continues from its checkpoint |
| `DELETE /api/secrets/model-key/{id}` | | `204` | `settings.removeModelKey` |
| `POST /api/secrets/model-key/test` | `TestModelKeyRequest` | `TestModelKeyResult` | `settings.testModelKey`: with `KREVU_MODEL=deepseek`, one tiny call (`max_tokens` 1) with the typed or stored key; with the scripted model, nothing is called |
| `WS /api/runs/{id}/stream?afterSeq=n` | | `SequencedEvent` messages | `runs.subscribe` |
| `POST /internal/events` | `RunEvent` | `EventAck` | worker only |
| `POST /internal/tool` | `ToolRequest` | `ToolResponse` | worker only |

**The stream.** After the upgrade the API sends every stored event with
`seq > afterSeq`, oldest first, then each new one as it is stored, each as one
`SequencedEvent` text message. Replay and live hand over under one lock per
run, so no event is sent twice or skipped. The client remembers the last `seq`
it saw and reconnects with it.

**Not in Phase 2.** `useApi()` methods with no endpoint yet (pause, resume,
steer, stop healing, retry with a hint, roll back, edits during a run, raising
the cap, renaming, pinning, archiving and removing chats, testing a key,
checking Docker) keep working in the mock; the real client answers them
locally or reports them as not available.
