# System Architecture

Krevu separates presentation, security/state control, autonomous agent orchestration, and code execution into four strict layers so untrusted model outputs and generated code never gain direct control of the host system.

```mermaid
flowchart LR
    subgraph Client["1. Presentation Layer"]
        UI["React 19 Web UI\nWorkspace · Templates · Output/Site\nIDE · Costs · Settings"]
    end

    subgraph Control["2. Control Plane (Krevu.Api · .NET 10)"]
        Proxy["Nginx / Vite Proxy"]
        Auth["Guards & UserAuthService\nPBKDF2 · SQLite Sessions · RBAC\nRate Limiter · Origin/Host Check"]
        Gate["Tool Gate & PathGuard\nBUILTIN_AGENT_TOOLS · SecretMask"]
        Sched["RunQueueService & Reaper\nMaxConcurrentRuns · Stack Auto-Detect"]
        SQLite[("krevu.db\nEF Core SQLite")]
    end

    subgraph Runtime["3. Worker Runtime (Python LangGraph)"]
        Sup["WorkerSupervisor\nPer-Launch Random Port + Bearer Token"]
        LG["LangGraph State Machine\ncheckpoints.db (SQLite)"]
        Dev["Developer Coordinator\nSingle-Agent Stack Specialists\nPython · Java · React · Web · .NET · Node"]
    end

    subgraph Exec["4. Isolated Sandboxes & Monitoring"]
        Cont["Docker Sandboxes (--network none)\nbuild · test · scan · browser preview"]
        Obs["Prometheus :9090 -> Grafana :3000\nGET /metrics"]
    end

    UI --> Proxy --> Auth
    Auth --> Gate
    Auth <--> SQLite
    Gate --> Sched
    Sup --> LG --> Dev
    Sched <-->|"HTTP /commands\n/internal/events · /internal/tool"| LG
    Gate --> Cont
    Obs -->|"scrapes /metrics"| Auth
```

---

## 1. Processes, Bindings & Deployment Topologies

- **Local Development (`scripts\dev.ps1`):**
  - `Krevu.Api` binds `127.0.0.1:5317` (`KREVU_API_HOST`, `KREVU_API_PORT`), starts the Python worker as a child process inside a Windows Job Object on a random `127.0.0.1` port with a per-launch 32-byte `KREVU_TOKEN`, and serves the local machine.
  - `web` runs on Vite (`127.0.0.1:5173`) with `VITE_API=real` and proxies `/api` (HTTP + WebSocket) and `/health` to `Krevu.Api`. Without `VITE_API=real`, the frontend can run standalone against its in-browser mock engine.
- **Containerized / AWS EC2 (`docker-compose.yml`):**
  - `krevu-web` serves the built React app via Nginx on port `80` (`KREVU_WEB_PORT`) and reverse-proxies `/api/*`, `/health`, and WebSocket upgrades to `krevu-api:5317`.
  - `krevu-api` binds `0.0.0.0:5317`, mounts `/var/run/docker.sock` to spawn sibling sandbox containers, and persists SQLite data in volume `krevu_data` (`/data`).
  - `prometheus` (`:9090`) scrapes `krevu-api:5317/metrics` every `15s` and evaluates `deploy/monitoring/prometheus/alerts.yml`.
  - `grafana` (`:3000`) renders pre-provisioned datasources and Krevu dashboards.
- **Kubernetes (`deploy/k8s/`):** Kustomize definitions deploy `krevu-api`, `krevu-web`, PVCs, Ingress, and an optional `ServiceMonitor` for `kube-prometheus-stack`.

---

## 2. Authentication, Sessions & RBAC (`Krevu.Api`)

Authentication and authorization are handled cleanly by `UserAuthService` (`api/Krevu.Api/Services/UserAuthService.cs`), `PasscodeService`, and `Guards` (`api/Krevu.Api/Http/Guards.cs`):

- **User Accounts & Persistent Sessions:**
  - `Users` and `UserSessions` tables in `krevu.db` (migration `20261209053506_UserAccountsAuth`).
  - Passwords hashed with PBKDF2-SHA256 (`210,000` iterations via `PasscodeService.HashPasscode`).
  - Per-email failed-login lockout after `5` consecutive failures (`LockoutThreshold = 5`, backoff up to `15m`).
  - Sessions issue both a Bearer token and an `HttpOnly` `krevu_session` cookie (`ShortSession = 12h`, `LongSession = 7d`), surviving API restarts via SQLite.
- **Startup Modes:**
  - **Open local dev:** When `KREVU_REQUIRE_AUTH` is false, local passcode is unset, and `Users` is empty, localhost usage works seamlessly without login friction.
  - **Enforced auth:** As soon as any user registers (or `KREVU_REQUIRE_AUTH=1` / legacy passcode is enabled), every non-exempt `/api/*` route requires a valid session (`401 Unauthorized` otherwise).
  - **Admin Bootstrap:** The first registered user automatically receives role `admin`, or an admin can be pre-seeded at startup via `KREVU_ADMIN_EMAIL` and `KREVU_ADMIN_PASSWORD`. Subsequent signups default to `developer`.
- **Role-Based Access Control (`admin`, `developer`, `viewer`):**
  - `admin`: Full access, including `/api/users*`, `/api/secrets/*`, `/api/data/*`, `/api/sandbox/prune`, `/api/auth/passcode*`, and mutating `/api/settings*`, `/api/crew*`, `/api/hooks*`, `/api/approval-rules*`. Cannot demote or disable the last active admin (`409 Conflict`). Role/status updates invalidate existing sessions for the target user.
  - `developer`: Full workspace/run execution access (`/api/projects*`, `/api/chats*`, `/api/runs*`, `/exec`, `/api/templates*`, `/api/ide/*`), read-only access to `/api/sandbox/status`; receives `403 Forbidden` on admin routes.
  - `viewer`: Strictly read-only (`GET` / `HEAD`); mutating API calls return `403 Forbidden`.

---

## 3. Agent Orchestration & Token Optimization (`worker/`)

When `KREVU_WORKER_ENGINE=graph` (default), runs execute as a stateful LangGraph pipeline (`worker/krevu_worker/graph/runner.py`) checkpointed per run ID in `<dataDir>/worker/checkpoints.db`:

```text
prompt_optimizer -> architect -> open_gate1 -> gate1 --(approve/edit)--> develop (waves) -> qa -> security -> review -> open_review -> review_gate -> export -> commit
                         ^------- reject (max 3) --+                         ^-------------- heal / secfix / revfix / changes (bounded) --------------+
```

- **Human Interrupts:** `gate1` (plan approval/editing), `review_gate` (diff approval / request changes), and `handback` suspend execution cleanly as LangGraph interrupts and persist state to SQLite.
- **Developer Wave Coordinator & Single-Agent Stack Specialization (`worker/krevu_worker/agents/developer.py`):**
  - Tasks in a wave never share overlapping `filesAllowed`.
  - When `KREVU_SINGLE_AGENT=1` (default in Docker Compose and auto-enabled when running on Groq), only one specialized sub-agent executes at a time (`STACK_SPECIALISTS`: `python`, `java`, `react`, `web`, `dotnet`, `node`) matched from target file extensions, runs quick `check.run` validation (up to `2` internal retries), emits compacted summaries between sequential handoffs, and terminates before the next specialist starts—drastically lowering peak prompt tokens and `429` rate-limit errors.
- **Retry & Cost Controls:** Built-in exponential retry/backoff for transient provider throttling (`worker/krevu_worker/model/retry.py`), per-call cost checks against the run budget (`costCapUsd` with `raise_cap` recovery), and configurable turn budgets (`MAX_TURNS = 10`, `FIX_MAX_TURNS = 16`).

---

## 4. Concurrency Queue, Stack Auto-Detection & Sandboxes (`Krevu.Api`)

- **Bounded Run Queue (`RunQueueService`):** Enforces `KREVU_MAX_CONCURRENT_RUNS` (default `2` in `docker-compose.yml`, `0` = unlimited). Excess runs stay valid in `planning` state FIFO and dispatch automatically whenever an active run completes, stops, fails, or is recovered.
- **Sandbox Reaper (`SandboxReaperService`):** Background hosted service that periodically reaps idle/expired sandbox containers to prevent disk and memory exhaustion on single-node VM deployments (like EC2).
- **Stack Auto-Detection (`SandboxSpec.Detect`):** Inspects `.krevu/sandbox.json` if present, or automatically selects the `node`, `dotnet`, or `python` toolchain, check command, test command, and static/dev server preview configuration.
- **Network Isolation:** Coding, build, check, test, database migration, security scan (`deps`, Semgrep/OSV/Trivy), and headless browser verification containers execute with `--network none`; controlled network access is granted solely during Gate-1-approved `deps.install`.

---

## 5. Defense-in-Depth Trust Boundaries & Guardrails

1. **API & HTTP Perimeter (`Guards`):**
   - Origin/Host allowlisting (`KREVU_ALLOWED_ORIGINS`) for both REST and WebSocket upgrades, plus `AllowCredentials()` scoped exclusively to the explicit origin predicate.
   - Security response headers on `/api/*` and `/internal/*`: `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer`, `Cache-Control: no-store`.
   - Per-IP sliding-window rate limiter (`KREVU_RATE_LIMIT_PER_MINUTE`, default `120`) guarding authentication and mutation routes (`/api/runs`, `/exec`, `/api/users/*`, `/api/secrets/*`, etc.).
   - `/internal/*` routes require matching the per-launch `KREVU_TOKEN` Bearer header before payload processing.
2. **Tool Policy & Filesystem Confinement (`WorkTools`, `PathGuard`, `BUILTIN_AGENT_TOOLS`):**
   - Worker never opens workspace files directly; every file read/write/command goes through `POST /internal/tool`.
   - Each agent role has a non-extensible tool ceiling (`BUILTIN_AGENT_TOOLS`) enforced in both worker and API.
   - `PathGuard` blocks traversal (`..`), UNC/device paths, ADS, symlinks/junctions escaping `/workspace`, and forbidden vault/repo roots.
   - Protected config paths (e.g., `.env`, `.krevu/sandbox.json`), dangerous shell/privilege/encoding pipelines (`curl|sh`, `sudo`, `dd`, `base64 -d | sh`), files > `512 KiB`, and Trojan Source bidirectional Unicode characters are refused deterministically.
3. **Secrets & Prompt Data Fencing:**
   - API keys are kept outside `krevu.db` (Windows Credential Manager or `FileSecretStore` outside config) and scrubbed by `SecretMask` (`api/Krevu.Api/Services/SecretMask.cs` & `worker/krevu_worker/secrets.py`) across Bearer tokens, connection strings, `sk-...`, `gsk_...`, and Hugging Face tokens.
   - All file contents, tool answers, attachments, and custom instructions are wrapped in per-run random nonces (`as_data`) with explicit prompt instructions treating wrapped blocks strictly as untrusted data.

---

## 6. Endpoint Inventory

All contracts are validated against `contracts/schema/api.schema.json`.

| Group | Endpoint(s) | Auth / Role | Purpose |
|---|---|---|---|
| **Health & Metrics** | `GET /health`, `GET /metrics` | Open | API/DB/worker liveness + Prometheus exposition |
| **Auth & RBAC** | `GET /api/users/me`, `POST /api/users/register`, `POST /api/users/login`, `POST /api/users/logout` | Open / Session | Multi-user authentication & session lifecycle |
| | `GET /api/users`, `PATCH /api/users/{id}` | `admin` | Team user listing, role assignment & enable/disable |
| | `GET /api/auth/status`, `POST /api/auth/passcode`, `POST /api/auth/login`, `POST /api/auth/logout` | Open / `admin` | Legacy single-passcode mode |
| **Projects & Templates** | `GET/POST /api/projects`, `POST /api/projects/demo`, `GET /api/projects/{id}/files`, `POST /api/projects/{id}/notes` | `viewer` (read) / `developer` | Workspace indexing, file search & project notes |
| | `GET/POST /api/templates`, `DELETE /api/templates/{id}` | `viewer` (read) / `developer` | Custom reusable templates |
| **Chats & Runs** | `GET/POST /api/chats`, `PATCH /api/chats/{id}`, `POST /api/chats/{id}/messages` | `viewer` (read) / `developer` | Conversation & prompt attachment management |
| | `GET/POST /api/runs`, `GET /api/runs/{id}`, `GET /api/runs/{id}/events`, `WS /api/runs/{id}/stream` | `viewer` (read) / `developer` | Run creation, history & live event streaming |
| | `POST /api/runs/{id}/gates/{gateId}`, `pause`, `continue`, `stop`, `cap`, `recover`, `exec` | `developer`+ | Gate resolution, flow control & on-demand sandbox execution |
| **IDE & Preview** | `GET/PUT/DELETE /api/ide/*`, `GET /api/preview/*` | `developer`+ | Embedded sandbox file edits & live site preview proxy |
| **Secrets, Settings & Ops** | `GET /api/settings`, `PUT/PATCH /api/settings`, `GET/PUT/DELETE/POST /api/secrets/*` | `admin` (writes & secrets) | Model keys, crew profiles, approval rules, hooks, cost cap |
| | `GET /api/sandbox/status`, `POST /api/sandbox/prune`, `POST /api/data/prune` | `developer` (status) / `admin` (prune) | Container status, queue/sandbox & retention cleanup |
| **Worker Internal** | `POST /internal/events`, `POST /internal/tool`, `POST /internal/heartbeat` | Worker Bearer Token | Append sequenced events, gate tool calls & worker health |
