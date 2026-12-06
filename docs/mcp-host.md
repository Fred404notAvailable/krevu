# The MCP host (Phase 7)

The API hosts MCP servers for the crew, confined and approval-only. This page is written before
the code: it states what the vault's registry says today, which approved servers agents may use and
why, where servers run, and the rules every call follows.

## What the registry says (read 2026-12-06, read-only)

The registry is the vault's `registry.db` (`D:\krevu-vault\registry.db`, table `mcp_servers`),
opened read-only (`mode=ro`). Krevu reads it; nothing in Krevu writes it.

| Status | Count | Meaning |
|---|---|---|
| `approved` | 4 | approved by a person (`approved_by: catalog.yaml`, 2026-11-08) |
| `selected` | 20 | picked for review, **not approved**: pending |
| `candidate` | 59,500 | indexed from the public MCP registry, never reviewed |
| `retired` | 10 | withdrawn |

**Approved, with their pinned versions:**

| Slug | Server | Package | Version (= approved) | Licence | Transport | Capability | Secrets |
|---|---|---|---|---|---|---|---|
| `microsoft-playwright-mcp-2` | io.github.microsoft/playwright-mcp | npm `@playwright/mcp` | 0.0.84 | Apache-2.0 | stdio | read-write | none |
| `modelcontextprotocol-filesystem-mcp-2` | io.github.modelcontextprotocol/filesystem | npm `@modelcontextprotocol/server-filesystem` | 2.2.0 | MIT | stdio | read-write | none |
| `modelcontextprotocol-git-mcp-2` | io.github.modelcontextprotocol/git | PyPI `mcp-server-git` | 0.6.2 | MIT | stdio | read-write | none |
| `upstash-context7-mcp-2` | io.github.upstash/context7 | npm `@upstash/context7-mcp` | 4.5.1 | Apache-2.0 | stdio | read-only | **yes** |

**Pending (`selected`, 20), none of which the host loads:** fetch, memory, sequential-thinking,
time (modelcontextprotocol); neon; clickhouse; firebase; figma; cloudflare; stripe; exa; firecrawl;
axiom; comet-ml-opik; github-mcp-server; supabase; sentry; prisma; browserbase;
awslabs-server-for-oscal.

**A gap in the records: no command hash.** `content_sha256` is empty for all four approved servers.
So Krevu computes the hash itself: SHA-256 over the approved record's launch identity
(`registryType`, package `identifier`, `version`, transport, from the record's `snapshot_json`),
and pins the expected value in its own enable table (`McpCatalog` in the API). If the registry's
record changes (another version, another package, a status other than `approved`), the computed
hash no longer matches the pinned one and the server is refused. Filling `content_sha256` in the
registry is a person's decision; Krevu never writes it.

## Which approved servers agents may use

| Server | Enabled for agents | Why |
|---|---|---|
| **playwright** | **Yes**, for the visual check only | It runs in a browser sandbox image (`krevu-sandbox-browser`) with no network of its own: it shares the run sandbox's network namespace, which reaches only the sandbox's own `localhost`. |
| **filesystem** | No, not exposed | Krevu's gated `fs.*` tools already cover reading and writing the project, and are stricter (the plan's files only, `PathGuard`, ToolAudit). A second path to the same files would be a way around them. |
| **git** | No, not exposed | The API's `git.*` tools (`git.preflight`, `git.commit`) cover it with fixed command lines, no hooks, no transport and no user config. A general git server could push, fetch or rewrite history. |
| **context7** | No, approved but off | It needs the internet (documentation lookups), and web research was left out by decision. It also requires a secret. A setting `mcp.context7Enabled` exists, off by default, and does nothing in this phase. |

The enable table lives in code (`McpCatalog`), not in the registry: approval says a server may be
used; enabling says Krevu uses it, and for what.

## Where servers run

- **Never on the host.** A server runs as a process inside a container, over stdio, started with
  `docker exec -i`. The API talks to it through the exec stream with the official C# MCP SDK's
  stdio client.
- **Playwright** runs in a sidecar container from `krevu-sandbox-browser` (Node 24 on Debian
  bookworm-slim, pinned by digest; `@playwright/mcp` 0.0.84 and the Playwright build it pins,
  1.65.0-alpha-2026-10-30, from the committed `package-lock.json`; Playwright's full Chromium build
  1252, which the server drives, installed when the image is built, never at run time). The image is
  1.84 GB; Debian, not Alpine, because Playwright's browsers are built for glibc. The API builds
  it on first use and tags it by a hash of its files, like the other sandbox images. The sidecar joins the run sandbox's network namespace (`--network container:<sandbox>`), so
  `http://localhost:<port>` is the project's dev server in that sandbox and nothing else is
  reachable: the sandbox's network is internal, with no route out. Same policy as the sandbox:
  non-root, read-only root, `--cap-drop ALL`, `no-new-privileges`, memory, CPU and process limits.
  Chromium runs with `--no-sandbox`: the container is its sandbox (Chromium's own needs capabilities
  the container does not have). Its home is a tmpfs owned by the sandbox user.
- **Lifecycle.** A server starts on its first use in a run and stops when the run ends, is stopped,
  or its sandbox is destroyed. A crash, or a call that passes its time limit, returns a clear error to
  the agent and is audited. The sidecar is labelled like the sandbox (`krevu.sandbox=1`,
  `krevu.run`, `krevu.instance`), so the existing orphan cleanup removes it after a crash or restart.

## The SDK

**`ModelContextProtocol` 2.4.0** from NuGet: the official C# SDK of the Model Context Protocol
project (`https://csharp.sdk.modelcontextprotocol.io/`, NuGet authors `ModelContextProtocol`).
Read from `https://api.nuget.org/v3/registration5-gz-semver2/modelcontextprotocol/index.json` on
2026-12-06: 2.4.0 was published 2026-11-07 and is listed; 2.4.1 (2026-12-04) is two days old, so
2.4.0 is pinned, as with every other dependency.

## The rules

- **Registry gate.** At API start and at each run, the host reads the approved list. A server that is
  not `approved`, is unknown, or whose version or computed command hash differs from Krevu's pinned
  record is refused with a clear error and an audit row.
- **Per-agent allow-lists.** An agent may call a tool only if its role lists that server and tool.
  Each tool has a policy: `allow`, `needs_approval` or `deny`; a tool not listed is `deny`.
  `docs/tool-policy.md` holds the table.
- **Tool listing.** Each server's tool list is fetched once per run, names and argument schemas are
  checked, and every tool not on Krevu's allow-list for that server is dropped. A tool a server adds
  later is never callable.
- **Descriptions are untrusted.** A server's own tool and server descriptions never reach a model as
  instructions; Krevu writes its own one-line description for each allowed tool.
- **Arguments.** URLs only `http://127.0.0.1` or `http://localhost`, on the port of the project's own
  dev server in that sandbox; never `file:`, `data:`, `javascript:` or another host. A path argument
  must pass `PathGuard` against the sandbox root.
- **Results.** Text is capped in size; at most 6 images per call, each capped in bytes. Images and
  large outputs are written to the run's files and returned as references (an ID), never put in an
  event, a prompt, a trace or a log as raw bytes.
- **Everything a server returns is untrusted data**: page text, console output, network failures,
  screenshots. It is wrapped as data in every prompt and never changes a decision.
- **Audit.** Every call goes through the API's tool gate (`/internal/tool`, tool `mcp.call`) and
  ToolAudit: the agent, the server and tool, an argument summary (content replaced by its size), the
  decision and a result summary, redacted.

## The visual check (Phase 7, Step 3)

A graph node, `visual_check`, between QA and Security (`worker/krevu_worker/agents/visual.py`). It
calls nothing directly: every step is a tool request to the API's gate, as the QA agent.

- **Only for a web front end.** `serve.start` starts the project's own dev server
  (`.krevu/sandbox.json` `serve` and `port`) or, when the plan has a frontend task and names none,
  Krevu's static file server (`public/` if there is one, else the project) on `127.0.0.1:4173`, in
  the sandbox, in its own process group, offline. It waits until the port listens (read from
  `/proc/net`). With neither, nothing starts and the check is skipped with the reason, which the
  event and the trace show. The dev server is always stopped (`serve.stop`) when the check ends.
- **Three widths.** Through `mcp.call` to Playwright: open the page, then at 390, 768 and 1280 px
  resize, run Krevu's `page-facts` check, and take a full-page screenshot (a run file, by ID). Then
  the console errors, the failed requests, and close the page.
- **Facts.** HTTP status, title, console errors (without the browser's own `favicon.ico` request),
  failed requests (status 400 or more, or failed), a blank page, horizontal scroll at 390 px, images
  without alt text.
- **Automatic failures:** a blank page, a status over 399 (or no load), a console error, horizontal
  scroll at 390 px. They go back to the Developer as a **visual round** (`visfix`, task
  `fix-vis-<n>`, counted in `counters.visual` and as a Developer round), at most **2**; QA and the
  visual check run again after each. After 2 rounds, what is still failing is `open` and Gate 2
  shows it. Missing alt text is shown, never a failure.
- **When the browser itself is refused or cannot run** (not enabled, not approved, the sidecar fails),
  the check is skipped and says so; the page is not blamed and no visual round starts. The details go
  to the log only.
- **The optional model look** runs only when the active model config says `"images": true` (both
  shipped configs say `false`): the three screenshots go to the model as image parts (`files.image`
  hands the worker the bytes for that call only) with the facts as data. Its observations are shown
  as advisory: never a failure, never counted, never a verdict.
- **Events:** `visual.started` (round, widths, port) and `visual.finished` (round, skipped and why,
  the screenshots by ID, the facts, the failures, what is open, any observations). Everything the page
  says is untrusted data: parsed, cut and shown, and wrapped as data in the fix brief and the look.
- **Stop, restart, cleanup** as for the other nodes: the node runs again from its start after a
  restart (`serve.start` replaces a server left running); the dev server lives in the sandbox and the
  browser in its sidecar, so both go when the run ends, is stopped, reaches its cost cap, or the API
  restarts.

## In the web app (Phase 7, Step 4)

- **Gate 2's Visual check** (in the gate card, under the review): the three screenshots (390, 768,
  1280 px), each opening larger on click; the automatic facts, each marked pass or fail (missing alt
  text is marked info); the failures still open after the visual rounds; and the model's
  observations, labelled **Advisory**. A skipped check says why, in Krevu's words.
- **Screenshots** come from `GET /api/runs/{id}/files/{fileId}`. It serves a file only by its Krevu
  ID (`f_` and 20 hex digits), only from that run's own folder, and only to a request with the header
  `X-Krevu-Client: web` (the web app fetches the bytes and shows an object URL; a bare `<img src>` from
  any page is refused, and CORS lets no other origin send the header). Any other ID, another run's
  file, a path or traversal answers 404.
- **The MCP tools each agent used** are in the Trace tab, under the agent's cost row.
- **The mock** runs the same check for a prompt about a web page (a landing page, a website, a front
  end): the QA agent's `mcp.call` events and three stand-in screenshots, drawn in the browser. The
  API demo prompt still says why it skips.
