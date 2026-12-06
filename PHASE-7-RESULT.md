# Phase 7 result: the MCP host and the visual check

The API now hosts MCP servers for the crew, and loads only the ones a person approved in the vault's
registry. It reads that registry and never writes it. The one server enabled, Playwright, runs in a
browser sidecar inside the run's sandbox network, with no network of its own. Every call goes
through the API's tool gate, with per-agent allow-lists, argument checks and ToolAudit. A web project
now gets a real visual check before Gate 2: three screenshots, automatic facts, at most two bounded
fix rounds. Gate 2 shows the result in a Visual check panel. The LangGraph checkpoint warning is gone.
`scripts\test-all.ps1` is green, with the Docker and git tests run.

The phase used no API key: every test ran on the scripted model, and no live script was run.

## Steps

| Step | What | Result | Commit |
|---|---|---|---|
| A | LangGraph checkpoint allow-list (Krevu's own types only); `gateway` and `images` in the model configs; the provider line in Settings | Done | 5ac4102 |
| 0 | `docs/mcp-host.md`: what the registry says, the enable table, where servers run, the SDK, the rules | Done | 3499741 |
| 1 | The MCP host: read-only registry gate with pinned hashes, Krevu's tool list, sessions per run, the browser sidecar image | Done | 23631a7 |
| 2 | `mcp.call` in the tool gate: argument checks, caps, screenshots as run files, audited result summaries | Done | 76ba819 |
| 3 | The visual check node (`visual_check`, `visfix`, at most 2 rounds), `serve.start` / `serve.stop`, the `visual.*` events | Done | 5ada69f |
| 4 | The run-files endpoint, the Visual check panel at Gate 2, each agent's MCP tools in the trace, the mock's matching check | Done | ae127e1 |
| 5 | Tests 1 to 15 in `test-all` | Done. Most went in with the step they cover; the rest (cleanup at the cost cap, secrets through the real browser, the real-API web run) are in this commit | cdd8c1a |

## Test counts

| Suite | Before Phase 7 | After Phase 7 |
|---|---|---|
| Vault (pytest) | 101 | 101 |
| Contracts schema | 196 | 201 |
| CI workflow check | 7 | 7 |
| C# contracts | 183 | 188 |
| C# API | 312 | 377 |
| Python worker | 386 (+6 live, deselected) | 404 (+6 live, deselected) |
| Eval harness | 43 | 43 |
| Vitest | 116 | 126 |
| Playwright, mock | 24 | 25 |
| Playwright, real API | 6 | 7 |
| Scripted evaluation batch | 9 pass, 1 partial | 9 pass, 1 partial ($0.0127, unchanged) |

The last full run: `ALL PASSED in 1372 s`. The partial is `landing-form`, as in Phase 6, by its own pass rule.

## Which Docker tests ran

All of them; Docker Desktop was running. With Phase 7's own:

- `McpDockerTests`: Playwright runs in the sidecar and reaches only the sandbox's localhost (an external URL fails with no network); stop and an API restart leave nothing.
- `McpCallDockerTests`: `mcp.call` through `/internal/tool`, allowed, capped, stored and audited; refused calls audited too.
- `VisualDockerTests`: the dev server and the real browser measure a seeded page; a whole graph run whose visual round fixes a console error and horizontal scroll, then a stop that leaves no container.
- `RunEndDockerTests`: finished, stopped by you, stopped at the cost cap, so no sandbox and no sidecar left; an interrupted run keeps its sandbox.
- `McpSecretsDockerTests`: the key and a secret planted in the page reach nothing (see test 12).
- Playwright on the real API, test 7: a web project reaches Gate 2 with three screenshots drawn and the panel filled.

## The MCP SDK

**`ModelContextProtocol` 2.4.0** from NuGet, the official C# SDK of the Model Context Protocol project
(`https://csharp.sdk.modelcontextprotocol.io/`). Read from the NuGet registration index on 2026-12-06:
2.4.0 was published 2026-11-07. 2.4.1 came out 2026-12-04, two days before, so 2.4.0 is pinned.

## The enable table

| Server (approved in the registry) | Exposed to agents | Why |
|---|---|---|
| playwright (`@playwright/mcp` 0.0.84) | **Yes**: the QA agent, in the visual check, 8 tools | Runs in the browser sidecar with no network of its own; reaches only the project's dev server on the sandbox's localhost |
| filesystem (2.2.0) | No | Krevu's `fs.*` tools already do this, more strictly; a second path to the files would get around them |
| git (0.6.2) | No | The API's `git.*` tools use fixed command lines; a general git server could push or rewrite history |
| context7 (4.5.1) | No: approved, but off | Needs the internet and a secret; web research was left out |

The 20 `selected` (pending) and 59,500 `candidate` servers are never loaded.

## The browser image

`krevu-sandbox-browser`: **1.84 GB**. Node 24 on Debian bookworm-slim (pinned by digest), `@playwright/mcp`
0.0.84 from a committed lock file, Playwright's full Chromium build 1252. It is built on first use, like the
other sandbox images, so the first web run on a machine waits for that build.

## Goldens and web tests that changed

- **Goldens `approve.json` and `reject-then-approve.json`** (Step 3): the scripted story now has a
  `visual.finished` event that says why the check skipped (the demo is an API), and `counters.visual: 0`.
  Re-recorded; nothing else changed.
- **The mock** emits the same skipped event, so every mock run's Gate 2 shows one line saying why the
  visual check skipped. A prompt about a web page gets the full check, with stand-in screenshots.
- **The m1 screenshots** were re-recorded in Step 4 for that line. No existing Playwright or Vitest test
  needed changing.

## Unexpected

- **There was no Visual check placeholder at Gate 2** to replace; the panel was added.
- **The registry's `content_sha256` is empty** for all four approved servers. Krevu hashes each
  record's launch identity itself (type, package, version, transport) and pins those hashes in code.
- **Playwright's headless shell was not accepted** by the MCP server; the image installs the full
  Chromium build instead.
- **Chromium could not create its profile** on the read-only container until its home became a tmpfs
  owned by the sandbox user (uid 1000).
- **The test vaults had no MCP tables**, so Playwright was refused in tests; they now carry the four
  approved records and one pending. A browser that is refused or cannot start now skips the check
  without blaming the page.
- **The MCP tools per agent show in the Trace tab only.** In a real run the calls go straight to the tool
  gate and ToolAudit, not into the event stream, so they are known once the run's trace is read (a
  finished run). The live run panel shows the visual check's progress, not each MCP call.
- **Page text was masked only for key-shaped strings.** The secrets test showed the stored key itself
  must be masked too; MCP text results now go through the same redactor as the logs.

## Needs your decision

1. **Fill `content_sha256` in the registry?** It is a person's change in the vault. Until then Krevu's
   own pinned hashes do the job.
2. **The node base image digest is 5 days old** (pinned 2026-12-06). Fine to keep, or move to an
   older one if you prefer images with more time behind them.
3. **The model look stays off** (`images: false` in both configs). Turning it on sends the three
   screenshots to the model as images; whether DeepSeek V4.1 Flash through AICredits accepts image
   input is not confirmed. It would only add advisory notes.
4. **Context7** stays approved but off. Turning it on would need internet access for the sandbox and a
   secret.
5. **The 1.84 GB browser image** builds on first use. Building it ahead (in setup, say) would make the
   first web run start faster.
