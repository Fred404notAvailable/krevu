# Everyday Use (Phase 8)

Ground check for Phase 8 (written after reading `PHASE-7-RESULT.md`, `PHASE-6-RESULT.md`,
`eval/results/`, `docs/tool-policy.md`, `contracts/schema/`, and the existing API/worker/web code).

## What Phase 7 left open

From `PHASE-7-RESULT.md` ("Needs your decision"):

1. **`content_sha256` in the vault registry:** empty for the four approved MCP servers; Krevu
   continues to pin each record's launch-identity hash in code (`McpRegistry.cs`). Phase 8 does not
   modify any MCP server, license, or catalog entry.
2. **Browser base image digest:** `node` 24 on `debian:bookworm-slim` pinned 2026-12-06.
3. **`images: false` in model configs:** both `config/model.json` and `config/model.aicredits.json`
   leave screenshot image input disabled (`"images": false`). Phase 8 Step 3 aligns with this:
   attached images are sent as image parts only when `"images": true` in the active model config.
4. **Context7:** approved in the vault registry, kept disabled in Krevu (needs internet + secret).
5. **Browser image size:** `krevu-sandbox-browser` (1.84 GB) builds on first use.

From `PHASE-6-RESULT.md`:

- No prompt caching through the AICredits gateway (`0` cached tokens reported across calls).
- Live evaluation batch (`scripts\eval.ps1 -Live -Confirm`) is ready and has not been run yet.

## Live evaluation status

- No live evaluation folders exist under `eval/results/` (only scripted runs:
  `2026-12-04-scripted*` and `2026-12-06-scripted*`).
- Latest scripted batch (`eval/results/2026-12-06-scripted-8/summary.json`): 9 pass, 1 expected
  `partial` (`landing-form`, which intentionally creates a stray `NOTES.md` failing `diff_inside`),
  total cost `$0.0127`.
- The Phase 6 real runs on AICredits (`PHASE-6-RESULT.md`, "After the phase") completed a Node
  to-do API run (17/17 tests passing, `$0.0216`) after fixes to Docker caching, Cloudflare
  User-Agent handling, Review fix call budgets, and ToolAudit trace counting.

## Existing contract & endpoint check

- **`attachment.added` is already in `contracts/schema/run-event.schema.json`:**
  - `AttachmentAddedEvent`: `contractVersion`, `type: "attachment.added"`, `runId`, `at`,
    `payload: AttachmentAddedPayload`, optional `origin`.
  - `AttachmentAddedPayload`: `{ "attachment": { "$ref": "attachment.schema.json#/$defs/Attachment" } }`.
  - `Attachment` (`contracts/schema/attachment.schema.json`, `additionalProperties: false`):
    required `id` (`Id`), `name` (`string`), `mediaType` (`string`), `sizeBytes` (`integer >= 0`).
  - To emit extraction status in Step 3 without breaking existing fixtures, `Attachment` (or
    `AttachmentAddedPayload`) gains optional `extractionStatus` (and optional `extractionError` /
    `extractedFileId`) fields.
- **`GET /api/projects/{id}/files` already exists (`Endpoints.cs`):**
  - Without `query`, it returns `ProjectFileList` (`{ files: [{ path, content }] }`) for the IDE.
  - Step 2 adds `?query=` support on `GET /api/projects/{id}/files?query=...` returning filtered
    mention candidates (files and folders, no file contents, `PathGuard`-checked, skipping forbidden
    roots, build outputs, `node_modules`, `.git`, binaries, and secret-like files), while leaving
    calls without `query` unchanged.
- **Run file store (`api/Krevu.Api/Mcp/RunFiles.cs`):**
  - Already stores run-scoped files under `<data>\runs\<runId>\files\f_<20 hex>.<ext>` and serves
    them at `GET /api/runs/{id}/files/{fileId}` (guarded by `X-Krevu-Client: web`). Step 3 reuses
    this for extracted attachment text and image previews, keeping original uploads in a separate
    run attachment store outside the project folder.

## Files each step will touch

### Step 1 — Project notes (`KREVU.md`)
- `contracts/schema/`: add `ProjectNotes`, `SaveProjectNotesRequest`, `DraftProjectNotesResponse`
  (or project notes endpoints in `api.schema.json`) and optional `projectNotes` fields on run
  events / start payload if needed; regenerate contracts (`scripts/gen-contracts.ps1`).
- `api/Krevu.Api/`: `Http/Endpoints.cs` (`GET/PUT /api/projects/{id}/notes`, `POST /api/projects/{id}/notes/draft`),
  `Services/ProjectNotesService.cs` (atomic temp-file + rename save, `PathGuard` check, size cap),
  `Services/ToolPolicy.cs` / `Services/WorkTools.cs` (confirm `KREVU.md` is blocked for agent writes
  unless listed in task `filesAllowed`), `Services/RunService.cs` (pass note snapshot/summary to worker or emit event).
- `worker/krevu_worker/`: `agents/prompt_optimizer.py`, `agents/architect.py`, `agents/developer.py`,
  `agents/context.py` (read `KREVU.md` via tool gate, cap to 4,000 tokens with visible marker, wrap
  with `as_data`, add guidance-only system prompt rule, support project-notes draft generation).
- `web/src/`: `api/interfaces.ts`, `api/real/realApi.ts`, `api/mock/*`, `features/settings/SettingsPage.tsx`
  (Monaco plain Markdown editor + Save + "Generate from this project"), `features/workspace/RunPanel.tsx`
  ("Project notes used" summary).

### Step 2 — `@` file mentions
- `contracts/schema/`: `api.schema.json`, `command.schema.json`, `run-event.schema.json` (mention
  candidate list, `mentions` reference array `{ path, kind, sha256? }` on `StartRunRequest` / `StartRun`,
  optional `run.started` metadata).
- `api/Krevu.Api/`: `Services/ProjectService.cs` / `Services/MentionService.cs` (`GET /api/projects/{id}/files?query=`
  with `PathGuard`, secret/binary/build-dir skip list, result cap, hash resolution without storing content),
  `Services/RunService.cs`, `Http/Endpoints.cs`.
- `worker/krevu_worker/`: `graph/runner.py`, `agents/prompt_optimizer.py`, `agents/architect.py`,
  `agents/developer.py` (resolve mentioned files via `fs.read` and folders via `fs.list`, fenced as data).
- `web/src/`: `features/workspace/PromptBox.tsx` (`@` autocomplete popover with search),
  `api/interfaces.ts`, `api/real/realApi.ts`, `api/mock/*`, `features/workspace/RunPanel.tsx`.

### Step 3 — File attachments
- `sandbox/images/extract/Dockerfile` (pinned Debian/Python digest + pinned extraction libraries for
  PDF, DOCX, XLSX, PPTX; `--network none`, non-root user, read-only rootfs, host-enforced timeout).
- `contracts/schema/`: `attachment.schema.json`, `api.schema.json`, `command.schema.json`,
  `run-event.schema.json` (extraction status, extracted run-file ID, image attachment rules).
- `api/Krevu.Api/`: `Services/AttachmentService.cs` (upload/stage outside workspace, count <= 10,
  size <= 20 MB, allow-listed types, sandboxed extraction runner via `DockerCli`, secret masking),
  `Mcp/RunFiles.cs`, `Http/Endpoints.cs` (`POST /api/chats/{id}/attachments` or `POST /api/attachments`),
  `Services/RunService.cs`, `Services/TraceService.cs`.
- `worker/krevu_worker/`: `model/base.py`, `model/deepseek.py`, `model/scripted.py`, `agents/context.py`,
  `agents/prompt_optimizer.py`, `agents/architect.py`, `agents/developer.py` (read extracted text run files
  as fenced data; include image parts only when `config.images == True`, otherwise honest notice).
- `web/src/`: `features/workspace/PromptBox.tsx`, `features/workspace/RunPanel.tsx`,
  `features/workspace/TracePanel.tsx`, `api/interfaces.ts`, `api/real/realApi.ts`, `api/mock/*`.

### Step 4 — Task templates and slash commands (optional)
- `contracts/schema/api.schema.json`, `api/Krevu.Api/Services/TemplateService.cs`, `Http/Endpoints.cs`,
  `web/src/features/workspace/PromptBox.tsx` (`/` menu + placeholder fill), `web/src/features/settings/SettingsPage.tsx`.

### Step 5 — Approval rules (optional)
- `contracts/schema/api.schema.json`, `contracts/schema/settings.schema.json`,
  `api/Krevu.Api/Data/KrevuDb.cs`, `api/Krevu.Api/Services/ApprovalRuleService.cs`,
  `api/Krevu.Api/Services/ToolPolicy.cs`, `api/Krevu.Api/Services/TraceService.cs`,
  `web/src/features/settings/SettingsPage.tsx`, `web/src/features/workspace/TracePanel.tsx`.

### Step 6 — Cost dashboard (optional)
- `contracts/schema/api.schema.json`, `api/Krevu.Api/Services/CostDashboardService.cs`,
  `api/Krevu.Api/Http/Endpoints.cs`, `web/src/features/costs/CostDashboardPage.tsx`,
  `web/src/App.tsx`, `web/src/features/shell/*`, `web/src/api/*`.
