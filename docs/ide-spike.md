# IDE Spike (Part A): Sandboxed VS Code Server Evaluation

This note evaluates running a browser-accessible VS Code server inside Krevu's per-run Docker sandbox, behind an authenticated API reverse proxy, before deciding whether to proceed to full integration in Part B.

## Candidate Comparison (Primary Sources)

Checked directly via `api.github.com` repository, release, and `LICENSE` endpoints on 2026-12-06:

| Property | `gitpod-io/openvscode-server` | `coder/code-server` (chosen) |
|---|---|---|
| Primary repo | `https://github.com/gitpod-io/openvscode-server` | `https://github.com/coder/code-server` |
| Licence (`LICENSE` / `LICENSE.txt`) | **MIT** (`LICENSE.txt`) | **MIT** (`LICENSE`) |
| Latest release tag (as of 2026-12-06) | `openvscode-server-v1.109.5` | `v4.149.0` (2026-12-06); pinned **`v4.146.0`** |
| Pinned release date | `2026-02-20T18:49:34Z` | `2026-11-20T19:06:43Z` (v4.146.0) |
| Last repo push | `2026-09-24T15:23:21Z` | `2026-12-06T16:07:53Z` |
| Maintenance state | Active repo (`archived: false`), but no release in ~9.5 months | Actively maintained with regular releases (`archived: false`) |
| Extension registry | Open VSX | Open VSX |
| Archive size / SHA-256 (amd64 tarball) | 76.7 MB | 266.5 MB (`cf7e82ca5fe1df664d43a43d900c3c9710f8f3403a5e8d0e18f6a12d10d7401b`) |

**Choice for spike:** `coder/code-server` **`v4.146.0`** (16 days old on 2026-12-06, MIT-licensed, active maintenance, and built for subpath reverse proxying with relative static URLs, `--auth none`, `--disable-telemetry`, `--disable-update-check`, `--disable-workspace-trust`).

## Image & Sandbox Policy

`sandbox/images/ide/Dockerfile`:
- Base image: `node:24-bookworm-slim@sha256:f3690d9da7fcdea20facb2f14f08cbd0f6e442164d8b4bae44f11e850597b48f` (matches `krevu-sandbox-browser`).
- Pinned download + SHA-256 checksum verification at build time (`cf7e82ca5fe1df664d43a43d900c3c9710f8f3403a5e8d0e18f6a12d10d7401b`).
- Default UI theme & settings baked into `/opt/krevu-ide-default-settings.json` (`#121316` / `#181a1f` / `#e6e2da` matching Krevu's dark palette, telemetry off, auto-update off, workspace trust off).
- Container launch (`SandboxService.EnsureIdeAsync`, `krevu-ide-<runId>`):
  - `--network none` (zero outbound network, **zero published host ports**)
  - `--init`, `--read-only`, `--cap-drop ALL`, `--security-opt no-new-privileges`, `-u 1000:1000`
  - `--volumes-from krevu-sbx-<runId>` (shares `/workspace` sandbox copy; `/baseline` stays root-owned read-only; zero host mounts)
  - `--tmpfs /tmp:rw,exec,nosuid,size=256m` and `--tmpfs /home/krevu:rw,exec,nosuid,size=256m`
  - `--memory 2g --memory-swap 2g --cpus 2 --pids-limit 512`

## Proxy Architecture

Because `--network none` permits no host port publishing, `Krevu.Api` (`api/Krevu.Api/Http/IdeProxy.cs`) reaches `127.0.0.1:8080` inside `krevu-ide-<runId>` exclusively via `docker exec -i -u 1000:1000 <container> /usr/local/bin/krevu-ide-bridge 8080`:
- `POST /api/runs/{id}/ide/session` starts the sandbox/IDE sidecar and issues a fresh 256-bit random session token bound to `runId`.
- `ALL /api/runs/{id}/ide/{**rest}` enforces:
  1. Valid per-session token (`X-Krevu-Ide-Token`, initial `?krevu_ide_token=`, or `HttpOnly; SameSite=Strict` path-scoped cookie set on initial GET) — else `401`.
  2. Strict `Origin` validation against Krevu's allowed origins and `Sec-Fetch-Site != cross-site` — else `403`.
  3. Full HTTP + WebSocket bidirectional reverse proxying over the `docker exec -i` stdio stream.
  4. Strips `X-Frame-Options` only on Krevu-authenticated responses and sets `Content-Security-Policy: frame-ancestors ...` allowing Krevu's own origins.
- Session tokens and containers are torn down automatically when the run finishes, stops, fails, or on API orphan cleanup (`SandboxService.DestroyAsync`).

## Measured Spike Results (2026-12-06)

Measured on Windows + Docker Desktop 29.9.3 via `IdeSpikeTests` and Playwright Chromium `e2e-real/ide-spike.spec.ts`:

| Metric | Observed Measurement | Notes |
|---|---|---|
| Image size (`krevu-sandbox-ide`) | **1,509,191,068 bytes** (~1.41 GiB / 1.51 GB) | Smaller than `krevu-sandbox-browser` (1.84 GB) |
| Sidecar startup time | **994 ms – 2,130 ms** (warm image, 3 runs measured: 994, 1056, 2130 ms) | Waiting for `127.0.0.1:8080` inside `--network none` container |
| Container memory (at ready) | **58.1 MiB – 99.15 MiB** RSS within 2 GiB limit | Prior to spawning language server extensions |
| Chromium iframe embed | **Yes — Pass** (`10.4 s` end-to-end) | `.monaco-workbench` renders in real Chromium iframe on Krevu origin; HTTP + WebSocket proxy & Krevu dark theme applied cleanly |

## Proven Security & Isolation Checks

Verified in automated Docker tests (`IdeSpikeTests` + Playwright `ide-spike.spec.ts`):
- Host project folder files hashed (SHA-256) before and after edits inside `/workspace`: **zero host modifications**, while `SandboxService.DiffAsync` detects the sandbox edit.
- Unauthenticated HTTP/WS requests -> `401`; foreign `Origin: https://evil.example` -> `403`; `Sec-Fetch-Site: cross-site` -> `403`.
- `docker port` -> empty (zero host ports exposed).
- `docker inspect` -> `NetworkMode=none`, `ReadonlyRootfs=true`, `User=1000:1000`, `CapDrop=ALL`, `no-new-privileges`, empty `Binds`.
- Container terminal command as uid `1000` fails outbound `fetch('https://example.com')` under `--network none`; host project paths and `KREVU_DEEPSEEK_API_KEY` appear in no container env, `docker inspect`, proxy HTML response, or API log.
- Stopping the run immediately removes `krevu-ide-<runId>` and `krevu-sbx-<runId>`, and revokes the active session token (`401`).

## Recommendation: **GO** (Proceed to Part B)

`coder/code-server` `v4.146.0` passes on licence (MIT, permissive), maintenance (actively released), security (strict `--network none` with zero host ports bridged over `docker exec -i` behind per-session token + `Origin` reverse proxy, host hashes unchanged), performance (~1–2 s startup, ~58–99 MiB base memory, ~1.41 GiB image), and visual embedding (renders cleanly in a same-origin Chromium iframe styled with Krevu's dark palette).

Stop here per Phase plan; await your confirmation before starting Part B.
