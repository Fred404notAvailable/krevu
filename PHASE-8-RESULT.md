# Phase 8 result: everyday use

Krevu now supports the everyday coding workflow: per-project guidance in `KREVU.md`, `@` file and folder mentions, sandboxed offline file attachments (documents and images), plain-text task templates with `/` slash commands, per-project approval rules audited with rule IDs, and a Cost Dashboard built from stored traces and cost records. `scripts\test-all.ps1` is green with Docker and git tests run.

The phase used no live API key: every test ran on the scripted model, and no live script (`live-test.ps1`, `eval.ps1 -Live`, `first-real-run.ps1`) was run.

## Steps

| Step | What | Result | Commit |
|---|---|---|---|
| 0 | Ground check (`docs/everyday-use.md`) comparing Phase 7 actuals against the Phase 8 plan | Done | `cae477c` |
| 1 | Project notes (`KREVU.md`): Monaco editor and unsaved "Generate from this project" draft in Settings; atomic writes; capped/fenced injection to Prompt Optimizer, Architect, Developer; write protection unless planned | Done | `6815153` |
| 2 | `@` file mentions: safe capped `GET /api/projects/{id}/files?query=`; autocomplete in `PromptBox`; hash-only `MentionRef` persistence; folder listing vs file read fenced as data; `..`, symlink, and secret refusal | Done | `9777dd6` |
| 3 | File attachments: max 10 files / 20 MB per prompt; offline `--network none` `krevu-sandbox-extract` extraction; `images: false` honest notice vs `images: true` multimodal `image_url`; `attachment.added` + trace names/sizes only; failed files do not fail the run | Done | `87026e9` |
| 4 | Task templates and `/` commands: 6 built-ins + custom `{placeholder}` plain-text templates in `<DataDir>/templates.json`; Settings CRUD + built-in Hide/Show; `/` menu fills prompt without auto-running | Done | `2e41029` |
| 5 | Approval rules: per-project rules in `<DataDir>/approval-rules.json` (Settings-only); single trailing `*` wildcard after ≥ 3 chars; `NeedsApproval` promotion only (never overrides `Denied`, network, workspace, or sandbox boundaries); `RuleId` in DB, `AuditExport`, and `RunTrace` | Done | `010813c` |
| 6 | Cost dashboard: `/runs` (and `/costs`) dashboard built from stored `RunSummary` + `RunTrace` records (total/agent/weekly spend, last 10 runs, agent shares, token split vs pre-split total-only, USD + optional INR rate); matching mock data | Done | `2232e29` |

## Test counts

| Suite | Before Phase 8 | After Phase 8 |
|---|---|---|
| Vault (pytest) | 101 | 101 |
| Contracts schema | 201 | 217 |
| CI workflow check | 7 | 7 |
| C# contracts | 188 | 204 |
| C# API | 377 | 388 |
| Python worker | 404 (+6 live, deselected) | 429 (+6 live, deselected) |
| Eval harness | 43 | 43 |
| Vitest | 126 | 137 |
| Playwright, mock | 25 | 25 |
| Playwright, real API | 7 | 8 |
| Scripted evaluation batch | 9 pass, 1 partial ($0.0127) | 9 pass, 1 partial ($0.0132, 0 fail, 0 skipped) |

Full suite run after Step 6: `ALL PASSED in 756 s` (Docker tests and git tests ran; `landing-form` stays `partial` by its own pass rule).

## Which Docker tests ran

All existing Docker tests continued to pass, plus Phase 8's new Docker tests:

- `AttachmentTests.DockerExtractsDocumentsImagesAdversarialFilesAndProtectsSecrets`: extracts `.txt`, `.md`, `.csv`, `.json`, `.pdf` (with `/OpenAction /JavaScript`), `.docx` (with fake `word/vbaProject.bin`), `.xlsx`, `.pptx`, and `.png` in `krevu-sandbox-extract` (`--network none`), cleanly fails a zip decompression bomb and corrupt PDF without failing the run, enforces host timeouts cleanly with zero leftover containers, and verifies stored keys and planted secrets appear in no event, trace, audit export, log line, or extracted `.txt` file.
- `ApprovalRuleTests.NeedsApprovalUsesMatchingRuleAuditedWithRuleIdInAuditAndTraceWhileDeniedStaysDenied`: runs with `GateBeforeWrite: true` against a real Docker sandbox (`WorkToolsTests.ApprovedOn`), confirming unapproved writes pause at `tool_needs_approval`, matching Settings rules promote allowed writes to `tool_result` recorded with `RuleId` in `ToolAudit`, `GET /api/runs/{id}/audit`, and `GET /api/runs/{id}/trace`, while unapproved paths remain `denied`.
- Playwright on the real API, test 11 (`web/e2e-real/everyday.spec.ts`): saves `KREVU.md`, `@`-mentions `@src/server.ts`, attaches `.txt` and `.pdf` files, starts a run against the C# API + Python worker + Docker extractor, and verifies `Project notes used`, `Mentioned paths`, and extracted `Attachments` in the Run panel.

## Extraction libraries (`sandbox/images/extract/Dockerfile`)

All extraction runs offline (`--network none`, `--read-only`, `--cap-drop ALL`, `--pids-limit 64`, `--memory 512m`) with pinned PyPI versions:

| Package | Version | Licence | Role |
|---|---|---|---|
| `pypdf` | `7.3.0` | BSD-3-Clause | PDF text extraction (`strict=False`, page cap) |
| `python-docx` | `1.2.0` | MIT | Word `.docx` paragraph/table extraction |
| `openpyxl` | `3.1.5` | MIT | Excel `.xlsx` read-only / `data_only=True` sheet extraction |
| `python-pptx` | `1.0.2` | MIT | PowerPoint `.pptx` slide text/table extraction |
| `defusedxml` | `0.7.1` | PSFL | XML entity/DTD bomb check before parsing OOXML archives |
| `lxml` | `6.2.1` | BSD-3-Clause | Dependency of `python-docx` / `python-pptx` |
| `pillow` | `13.0.0` | MIT-CMU | Image format check and `verify()` validation |
| `et-xmlfile` | `2.0.0` | MIT | Dependency of `openpyxl` |
| `typing-extensions` | `4.15.0` | PSF-2.0 | Dependency of `python-docx` / `python-pptx` |
| `XlsxWriter` | `3.3.5` | BSD-2-Clause | Dependency included in pinned extract image |

## Goldens and web tests that changed

- **No golden files changed** (`contracts/golden/*.json` untouched; all 5 `golden.test.ts` cases remain byte-for-byte identical).
- **`worker/tests/graph_harness.py` (`FakeTools`)** was updated to serve `files.text` and allow `files.image` prior to Gate 1 so mock worker runs match `WorkTools.cs`.
- **`web/src/api/mock/demoData.ts` & `mockRunEngine.ts`**: added `enrichTokenSplit` for recent demo runs and `stripTokenSplit` on the 12-day-old `Rate limit the API` run so the Cost Dashboard exercises both token-split runs and legacy pre-split total-only runs without altering golden behavior.
- **`web/src/App.tsx`**: `/runs` now renders `CostsPage` instead of `RunsStub` (and `/costs` routes to `CostsPage` as well). No existing Playwright or Vitest test needed editing; new Step 1–6 tests were added alongside.

## Unexpected

- Shell `http_proxy` / `https_proxy` variables (`127.0.0.1:64063`) caused `400 Direct IP access is not allowed` on local loopback worker HTTP calls during tests; `Program.cs` now disables proxying on the `"worker"` `HttpClient`, and test commands clear proxy env vars before execution.
- `MockRunEngine.cost()` previously emitted `cost.updated` without per-call token split (`call`); adding it globally changed frozen golden transcripts, so split enrichment was scoped cleanly to `seedDemoData` via `enrichTokenSplit`.
- `FakeTools` in `graph_harness.py` still listed `files.image` inside post-Gate-1 `WORK_TOOLS`, unlike `WorkTools.cs` which allows attachment/image inspection by `prompt_optimizer` and `architect` before Gate 1.
- Generating EF migrations via `dotnet ef` emits UTF-8 BOMs caught by `scripts/check-encoding.py`; generated `Migrations/*.cs` files must be saved without BOM.

## Needs your decision

1. **INR conversion rate (`prices.inrPerUsd`):** Neither `config/model.json` nor `config/model.aicredits.json` currently sets an INR rate, so the Cost Dashboard shows USD only unless `prices.inrPerUsd` (or top-level `inrPerUsd`) is added to the active model config. Confirm whether you want a default rate committed or left to local config.
2. **Multimodal image model support (`images: true`):** Both model configs keep `images: false` (so image attachments show `"an image is attached but this model cannot view it"` without sending image bytes). Enable `images: true` when using a vision-capable model endpoint.
