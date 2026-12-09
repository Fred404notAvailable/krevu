<div align="center">

<img src="docs/assets/krevu-banner.svg" alt="Krevu AI" width="540" />

<h3>Autonomous, Human-Gated Multi-Agent AI Software Engineering Platform</h3>
<p><em>Isolated Docker Sandboxes · Live Console &amp; Site Previews · SQLite RBAC Security · Full DevSecOps Pipeline</em></p>

<p>
  <a href="#system-architecture"><img src="https://img.shields.io/badge/ORCHESTRATION-LANGGRAPH%20%2B%20.NET%2010-f97316?style=for-the-badge" alt="Orchestration" /></a>
  <a href="docs/security-review-final.md"><img src="https://img.shields.io/badge/SANDBOXES-ISOLATED%20--network%20none-7c3aed?style=for-the-badge" alt="Sandboxes" /></a>
  <br />
  <a href="docs/architecture.md#2-authentication-sessions--rbac-krevuapi"><img src="https://img.shields.io/badge/ACCESS%20CONTROL-SQLITE%20SESSIONS%20%2B%20RBAC-10b981?style=for-the-badge" alt="RBAC" /></a>
  <a href="docs/architecture.md#5-defense-in-depth-trust-boundaries--guardrails"><img src="https://img.shields.io/badge/GUARDRAILS-5--LAYER%20CONFINEMENT-06b6d4?style=for-the-badge" alt="Guardrails" /></a>
  <a href="docs/devsecops-jenkins-trivy.md"><img src="https://img.shields.io/badge/DEVSECOPS-JENKINS%20%7C%20TRIVY%20%7C%20OSV-e11d48?style=for-the-badge" alt="DevSecOps" /></a>
  <br />
  <a href="http://3.90.113.103"><img src="https://img.shields.io/badge/CLOUD%20DEMO-AWS%20EC2%20(3.90.113.103)-2563eb?style=for-the-badge" alt="AWS EC2" /></a>
  <a href="http://3.90.113.103:3000"><img src="https://img.shields.io/badge/OBSERVABILITY-PROMETHEUS%20%2B%20GRAFANA-ea580c?style=for-the-badge" alt="Grafana" /></a>
</p>

<p>
  <a href="http://3.90.113.103">🌐 Live Cloud Web App</a> •
  <a href="http://3.90.113.103:3000">📊 Grafana Dashboard</a> •
  <a href="docs/architecture.md">📐 System Architecture</a> •
  <a href="docs/devsecops-jenkins-trivy.md">🛡️ DevSecOps &amp; Trivy Report</a> •
  <a href="#devsecops-jenkins-pipeline--trivy-report">🔧 Jenkins Stages</a> •
  <a href="https://github.com/Fred404notAvailable/krevu">📦 GitHub Repo</a>
</p>

</div>

---

Krevu lets an AI engineering crew plan changes, write and test code inside network-isolated Docker sandboxes, showcase live console and site previews, scan dependencies and code offline, and submit reviewed diffs for human approval before modifying your codebase or git history.

<details>
<summary><strong>Interactive Walkthrough: How a Krevu Run Executes End-to-End</strong></summary>

1. **Template or Prompt:** Pick a skill-adaptive template (`Web App`, `App / Full-Stack`, `Backend / API`, `DevOps & Tests`, or custom), customize its **Tech Stack** & **System Requirements**, and launch a run.
2. **Plan & Gate 1:** `prompt_optimizer` + `architect` analyze the repo safely via confined read tools and pause at **Gate 1** until you approve or edit the plan.
3. **Isolated Build Waves:** Single-agent stack specialists (`Python`, `Java`, `React`, `Web`, `.NET`, `Node`) write code inside Docker (`--network none`), running build/check validation before handing off.
4. **QA, Security & Live Showcase:** `qa` tests the app and captures live output for the **Console Output** & **Site Preview** tabs, while `security` and `review` run offline scans (`Semgrep`, `Trivy`, `OSV`, licences).
5. **Gate 2 & Export:** Approve the reviewed diff at **Gate 2** to export files and commit cleanly via `devops`.

</details>

---

## Live Deployment & Repositories

| Resource | Link | Notes |
|---|---|---|
| **Krevu Web UI (AWS EC2)** | http://3.90.113.103 | Main Workspace, Console Output, Site Preview, IDE & RBAC Settings |
| **Grafana Dashboards** | http://3.90.113.103:3000 | Prometheus metrics & alert dashboards (`admin` / configured password) |
| **Primary Repository** | https://github.com/Fred404notAvailable/krevu | Upstream collaborative repository (`main`) |
| **Mirror / DevOps Fork** | https://github.com/shoyo44/Crevu | AWS EC2 / DevOps deployment branch |

---

## System Architecture

```mermaid
flowchart TB
    User(["Browser Client (React 19 + TypeScript + Monaco)"])

    subgraph WebLayer["Web & Proxy Layer (krevu-web :80 / Vite :5173)"]
        Nginx["Nginx Reverse Proxy\nREST /api/* & WS Stream"]
        Templates["Skill-Adaptive Templates\nEditable Tech Stack & Requirements"]
        Console["Console Output, IDE, Site Preview & Settings RBAC"]
    end

    subgraph ApiLayer["Control Plane (Krevu.Api - ASP.NET Core .NET 10 :5317)"]
        Guards["Security Guards\nCORS + Security Headers + IP Rate Limiter"]
        RBAC["Multi-User Auth & RBAC\nSQLite Sessions + PBKDF2 + admin/developer/viewer"]
        Policy["Tool Gate & PathGuard\nAllowlists + SecretMask + Protected Paths"]
        Queue["RunQueueService & SandboxReaper\nBounded Concurrency + Idle Container Cleanup"]
        Db[("SQLite (krevu.db)\nUsers, Sessions, Runs, Events, Audits")]
        Secrets["Secret Store\nWindows Credential Manager / Encrypted FileStore"]
    end

    subgraph WorkerLayer["Orchestration Runtime (Python LangGraph Worker)"]
        Graph["LangGraph Pipeline & Checkpoints (checkpoints.db)\nprompt_optimizer -> architect -> gate1 -> develop -> qa -> security -> review -> review_gate -> devops"]
        Spec["Developer Wave Coordinator\nSingle-Agent Stack Specialists (Python, Java, React, Web, .NET, Node)\nSequential Handoff + Tool Compaction"]
        Fence["Data Fencer (as_data)\nPer-Run Nonce Prompt Isolation + Output Redaction"]
    end

    subgraph SandboxLayer["Isolated Execution (Docker --network none)"]
        BuildSB["Stack Auto-Detected Sandboxes\nnode / dotnet / python"]
        ScanSB["Offline Scanners\nSemgrep / Trivy / OSV / Licence Checks"]
        BrowserSB["Headless Browser Preview\nVisual Checks (Desktop / Tablet / Mobile)"]
    end

    subgraph ObsLayer["DevOps & Monitoring"]
        Prom["Prometheus (:9090)\nScrapes GET /metrics + Alert Rules"]
        Graf["Grafana (:3000)\nProvisioned Dashboards"]
        CI["Jenkinsfile & Trivy\nCI Pipeline + Container/FS Scans"]
    end

    User --> Nginx
    Nginx --> Guards --> RBAC --> Policy
    Policy --> Queue
    RBAC <--> Db
    Policy <--> Secrets
    Queue <-- "HTTP + Bearer Token\n/commands, /internal/events, /internal/tool" --> Graph
    Graph --> Spec --> Fence
    Policy --> BuildSB
    Policy --> ScanSB
    Policy --> BrowserSB
    Prom -->|"GET /metrics"| Guards
    Graf --> Prom
```

---

## Key Capabilities

### 1. Multi-Agent Orchestration & Token-Efficient Execution
- **7-Stage Gated Pipeline (`LangGraph`):** `prompt_optimizer` → `architect` → `Gate 1 (Plan Approval)` → `develop` → `qa` → `security` → `review` → `Gate 2 (Diff Approval)` → `devops` (export & git commit).
- **Single-Agent Stack Specialization (`KREVU_SINGLE_AGENT=1`):** Inside each development wave, tasks auto-detect the active stack (`python`, `java`, `react`, `web`, `dotnet`, `node`) and execute sequentially with context compaction and immediate termination on completion to minimize token consumption and avoid provider rate limits (`429`).
- **Fail-Fast QA & Bounded Self-Healing:** Automatically runs build/test checks inside containers with bounded heal, security-fix, and review-fix loops before handing back control cleanly.
- **Model Providers:** Supports **Scripted** (offline/zero-spend tests), **Groq** (`config/model.groq.json`), and **DeepSeek** (`config/model.json`).

### 2. Interactive Workspace, Templates & Console Output
- **Skill-Adaptive Project Templates:** Categorized starter templates (**Web App**, **App / Full-Stack**, **Backend / API**, **DevOps & Tests**, **Saved & Slash**) tailored for `beginner` or `technical` workflows, each with an editable **Tech Stack** and **System Requirements** block.
- **Live Console Output & Direct Sandbox Execution:** Built-in console showcase (`Output` & `Site` tabs) displaying structured execution results, visual screenshots/previews (Desktop 1280px, Tablet 768px, Mobile 390px), and on-demand sandbox execution (`POST /api/runs/{id}/exec`) for running builds, tests, or approved commands.
- **Integrated IDE, Diff Viewer & Replay:** Embedded Monaco code editor, task-by-task file diffs, security & review findings, token/cost breakdown, and step-by-step run replay.

### 3. Multi-User Authentication & Role-Based Access Control (RBAC)
- **Persistent SQLite Sessions:** Cookie (`HttpOnly krevu_session`) and Bearer-token sessions stored in SQLite (`Users` + `UserSessions` via EF Core migrations) with PBKDF2-SHA256 hashing and per-email login lockout after 5 failed attempts.
- **Three Roles:**
  - `admin` — Full access, including `/api/users` role management, `/api/secrets/*`, `/api/settings*`, `/api/sandbox/prune`, `/api/data/prune`, and crew/hook rules.
  - `developer` — Can create projects, chats, templates, runs, approvals, and `/exec`, while blocked (`403`) from secrets, user management, global settings, and destructive maintenance routes.
  - `viewer` — Read-only access (`GET`/`HEAD` allowed; all mutating requests return `403`).
- **Bootstrap:** First registered account automatically becomes `admin`, or seed an initial admin via `KREVU_ADMIN_EMAIL` / `KREVU_ADMIN_PASSWORD` with `KREVU_REQUIRE_AUTH=1`. Local unauthenticated mode remains supported when no users exist and `KREVU_REQUIRE_AUTH` is unset.

### 4. Defense-in-Depth Security & Guardrails
- **Two Human Approval Gates:** Nothing writes to a sandbox without an approved plan (Gate 1), and nothing exports to your project folder or commits to git without explicit diff approval (Gate 2).
- **Tool & Path Confinement:** Hard `BUILTIN_AGENT_TOOLS` ceiling per agent role, `PathGuard` canonical/symlink confinement inside `/workspace`, protected path blocks (`.env`, `.krevu/sandbox.json`), dangerous shell/network command denylist, `512 KiB` per-file write cap, and Trojan Source (bidirectional Unicode control character) rejection.
- **Data Fencing & Secret Protection:** Untrusted files, tool outputs, attachments, and custom instructions are wrapped in per-run nonce boundaries (`as_data`). API keys stay in OS Credential Manager / encrypted file store and are scrubbed by `SecretMask` across logs, traces, and worker outputs.
- **HTTP Hardening:** Origin/CORS checks, `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer`, `Cache-Control: no-store`, and per-IP sliding-window rate limiting on sensitive mutation routes.

### 5. DevOps, Observability & Scalability
- **Stack Auto-Detection & Concurrency Control:** `SandboxSpec` detects `node`, `dotnet`, or `python` projects automatically (or honors `.krevu/sandbox.json`), while `RunQueueService` (`KREVU_MAX_CONCURRENT_RUNS`) queues excess runs FIFO and `SandboxReaperService` prunes idle/orphan containers.
- **Monitoring Stack:** `GET /metrics` exposes Prometheus metrics (`krevu_up`, `krevu_info`, `krevu_worker_state`, `krevu_runs_total`, `krevu_http_requests_total`) with preconfigured Prometheus alert rules and Grafana dashboards.
- **CI/CD & Security Scanning:** Full `Jenkinsfile` multi-stage pipeline, GitHub Actions workflow (`.github/workflows/ci.yml`), Trivy filesystem/image scanning (`trivy.yaml`, `scripts/trivy-scan.sh`), Docker Compose stack, AWS EC2 bootstrap (`deploy/ec2/setup-ec2.sh`), and Kubernetes Kustomize manifests (`deploy/k8s/`).

---

## Quick Start

### Option A: Local Development (Windows / PowerShell)

1. Check prerequisites and install dependencies:
   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\install.ps1
   ```
   Pass `-NoStart` to prepare the environment without launching the UI immediately.

2. Start API, Python worker, and React web UI together:
   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\dev.ps1
   ```
   Open `http://127.0.0.1:5173`.

3. Run the verification suite (scripted mode, zero model spend):
   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\test-all.ps1
   ```

### Option B: Docker Compose (Local or AWS EC2)

1. Copy `.env.example` to `.env` and customize providers, origins, and security settings:
   <details>
   <summary><strong>Expand environment setup & key variables</strong></summary>

   ```bash
   cp .env.example .env
   # Model provider ("scripted", "groq", or "deepseek")
   KREVU_MODEL=groq
   KREVU_GROQ_API_KEY=gsk_your_key_here

   # Single-agent stack specialization & concurrency guard (recommended for EC2)
   KREVU_SINGLE_AGENT=1
   KREVU_MAX_CONCURRENT_RUNS=2

   # Multi-user RBAC & auth enforcement (recommended on public hosts)
   KREVU_REQUIRE_AUTH=1
   KREVU_ADMIN_EMAIL=admin@example.com
   KREVU_ADMIN_PASSWORD=change-me-strong-password
   ```

   </details>

2. Build and start the full stack (`krevu-api`, `krevu-web`, `prometheus`, `grafana`):
   ```bash
   docker compose build krevu-api
   docker compose build krevu-web
   docker compose up -d
   ```

3. Or use the automated Ubuntu / Amazon Linux 2023 EC2 bootstrap script:
   ```bash
   chmod +x deploy/ec2/setup-ec2.sh
   ./deploy/ec2/setup-ec2.sh
   ```

   - **Web UI:** `http://<host>:80`
   - **API / Metrics:** `http://<host>:5317/health`, `http://<host>:5317/metrics`
   - **Prometheus:** `http://<host>:9090`
   - **Grafana:** `http://<host>:3000` (default from `.env.example`: `admin` / `change-me-in-prod`)

### Option C: Kubernetes (`k3s` / `EKS`)

```bash
kubectl apply -k deploy/k8s/
# Optional when kube-prometheus-stack is installed:
kubectl apply -f deploy/k8s/servicemonitor.yaml
```

---

## DevSecOps: Jenkins Pipeline & Trivy Report

Full pipeline specification, Prometheus alert rules, and Trivy scan outputs live in **[docs/devsecops-jenkins-trivy.md](docs/devsecops-jenkins-trivy.md)** and **[Jenkinsfile](Jenkinsfile)**.

### Jenkins Pipeline Stages (`krevu-pipeline` · Build #8 `SUCCESS` in `3m 34s`)

```text
1. Prepare ──▶ 2. Fast Checks (Parallel: Encoding Check | Vault Tests | Web Lint, Typecheck & Vitest)
           ──▶ 3. Worker & Contracts Tests ──▶ 4. C# Build & Tests ──▶ 5. Docker Build
           ──▶ 6. Trivy Security Scan ──▶ 7. Compose Smoke Test (/health, /metrics, nginx) ──▶ Archive
```

### Trivy Security Scan Report (`trivy.yaml` · `HIGH` / `CRITICAL`, `ignore-unfixed: true`)

| Target | Report File | Vulnerabilities (`HIGH`/`CRITICAL`) | Secrets | Notes |
|---|---|---|---|---|
| **Web Image (`krevu-web:latest`)** | `reports/trivy/trivy-web.json` | **0** | **0** | Hardened `nginx:alpine` (Alpine `3.24.4`) + `apk upgrade --no-cache` |
| **API Image (`krevu-api:latest`)** | `reports/trivy/trivy-api.json` | **1** | **0** | `.NET 10` runtime base image scan |
| **Repo Filesystem (`.`)** | `reports/trivy/trivy-fs.json` | **5** | **0** | `vuln`, `secret`, `misconfig` across workspace |
| **IaC & Manifests** | `trivy config` | Checked on build | — | `deploy/k8s`, `api/Dockerfile`, `web/Dockerfile`, `docker-compose.yml` |

---

## Repository Layout

| Directory | Purpose |
|---|---|
| `api/` | ASP.NET Core (.NET 10) API, EF Core SQLite DB (`KrevuDb`), `UserAuthService`, `Guards`, `RunQueueService`, `WorkTools`, `PathGuard`, Docker sandbox host, Prometheus metrics |
| `worker/` | Python LangGraph agent runtime (`prompt_optimizer`, `architect`, `developer` + stack specialists, `qa`, `security`, `review`, `devops`), checkpointing, cost ledger, `as_data` fencer |
| `web/` | React 19 + TypeScript + Vite web app (`Workspace`, `TemplatesDialog`, `OutputPanel`, `PreviewPanel`, `IdePage`, `CostsPage`, `CrewsPage`, `VaultPage`, `SandboxPage`, `SettingsPage`) |
| `contracts/` | Canonical JSON Schemas and code generators for C#, TypeScript, and Python |
| `sandbox/` | Container images and offline tool/test/scan/browser runners |
| `deploy/` | EC2 bootstrap (`deploy/ec2/`), Kubernetes manifests (`deploy/k8s/`), Jenkins Docker setup (`deploy/jenkins/`), Prometheus & Grafana provisioning (`deploy/monitoring/`) |
| `scripts/` | Setup, run, test-all, Trivy scan, backup/restore, and uninstall scripts |
| `eval/` | 10-task benchmark harness (scripted & live modes) |
| `docs/` | System architecture, user/operator guides, security reviews, contracts, and licences |

---

## Documentation

- [System Architecture](docs/architecture.md) — End-to-end architecture, LangGraph pipeline, RBAC, sandboxing, concurrency queue, and API endpoints.
- [DevSecOps: Jenkins Pipeline & Trivy Report](docs/devsecops-jenkins-trivy.md) — 7-stage `Jenkinsfile` workflow, Build #8 report, Trivy scan table, and Prometheus/Grafana alerts.
- [Agents Reference](docs/agents.md) — Role responsibilities, wave execution, and fix/heal loops.
- [AWS EC2 Deployment Guide](deploy/ec2/README.md) — Instance sizing, security group ports, Groq setup, Trivy scans, and k3s/EKS deployment.
- [User Guide](docs/user-guide.md) — First run, approval gates, costs, attachments, embedded IDE, and Crew Builder.
- [Operator Guide](docs/operator-guide.md) — Data directory, configuration profiles, logs, backups/restore, retention, and upgrading.
- [Tool Policy](docs/tool-policy.md) & [Sandbox Spec](docs/sandbox.md) — File confinement, network isolation, and stack runners.
- [Final Security Review](docs/security-review-final.md) — Trust boundaries, controls, proving tests, and self-scan results.
- [Architecture Decisions](docs/decisions.md) & [Third-Party Licences](docs/licences.md)
