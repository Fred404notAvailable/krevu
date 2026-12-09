# DevSecOps Guide: Jenkins CI/CD Pipeline & Trivy Security Report

This document details Krevu's automated **Jenkins CI/CD pipeline**, **Trivy container & filesystem security scanning**, **offline static/dependency scanners**, and **Prometheus + Grafana observability** setup.

---

## 1. Jenkins CI/CD Pipeline Stages (`Jenkinsfile`)

Krevu ships with an isolated Jenkins controller ([deploy/jenkins/Dockerfile](../deploy/jenkins/Dockerfile) and [deploy/jenkins/docker-compose.jenkins.yml](../deploy/jenkins/docker-compose.jenkins.yml)) preconfigured with **.NET 10 SDK**, **Python 3**, **Node.js 24**, **Docker CLI / Compose**, **Trivy**, and an auto-provisioned `krevu-pipeline` job.

```mermaid
flowchart LR
    S1["1. Prepare\nClean workspace sync\nPython venv + reports dir"] --> S2

    subgraph S2["2. Fast Checks (Parallel)"]
        P1["Encoding Check\ncheck-encoding.py"]
        P2["Vault Tests\npytest -> vault.xml"]
        P3["Web Quality\noxlint + tsc + vitest.xml"]
    end

    S2 --> S3["3. Worker & Contracts Tests\ncontracts.xml + worker.xml"]
    S3 --> S4["4. C# Build & Tests\nKrevu.slnx -> csharp.trx"]
    S4 --> S5["5. Docker Build\nkrevu-api + krevu-web"]
    S5 --> S6["6. Trivy Security Scan\nfs + IaC config + api/web images"]
    S6 --> S7["7. Compose Smoke Test\nIsolated :15317 / :18080\n/health + /metrics + nginx"]
    S7 --> Post["Post Always\nJUnit XML + Archive artifacts"]
```

### Stage-by-Stage Specification ([Jenkinsfile](../Jenkinsfile))

| Stage | Execution | Commands & Artifacts |
|---|---|---|
| **1. Prepare** | Sequential | Syncs `/workspace` excluding `node_modules`, `bin`, `obj`, `.venv`, `reports`, `.env`, `scripts/.env`; creates `reports/trivy`; prepares `worker/.venv`. |
| **2. Fast Checks** | **Parallel (3 branches)** | • **Encoding Check:** `python3 scripts/check-encoding.py`<br>• **Vault Tests:** `pytest` offline suite → `reports/vault.xml`<br>• **Web Lint, Typecheck & Vitest:** `npm ci`, `npm run lint` (`oxlint`), `npm run typecheck` (`tsc`), `vitest` → `reports/vitest.xml` |
| **3. Worker & Contracts Tests** | Sequential | Contract suite (`reports/contracts.xml`) + Python LangGraph worker tests (`reports/worker.xml`). |
| **4. C# Build & Tests** | Sequential | `dotnet test api/Krevu.slnx` (offline non-Docker suite) → `reports/csharp.trx`. |
| **5. Docker Build** | Sequential | Builds `krevu-api:${BUILD_NUMBER}` / `krevu-api:latest` (`api/Dockerfile`) and `krevu-web:${BUILD_NUMBER}` / `krevu-web:latest` (`web/Dockerfile`). |
| **6. Trivy Security Scan** | Sequential | • Repo filesystem (`trivy fs --config trivy.yaml`) → `reports/trivy/trivy-fs.json`<br>• IaC & container configs (`trivy config --severity HIGH,CRITICAL` across `deploy/k8s`, `api/Dockerfile`, `web/Dockerfile`, `docker-compose.yml`)<br>• Container images (`trivy image --severity HIGH,CRITICAL --ignore-unfixed`) → `trivy-api.json` & `trivy-web.json` |
| **7. Compose Smoke Test** | Sequential | Starts isolated `krevu-smoke` Compose project on ports `15317`/`18080`, verifies `/health`, checks `/metrics` contains `krevu_up 1` and `/nginx-health`, and tears down volumes on `EXIT`. |
| **Post (`always`)** | Cleanup & Publish | Publishes `reports/*.xml` via JUnit and archives `reports/**/*`. |

### Verified Pipeline Run Record
- **Pipeline Job:** `krevu-pipeline` **Build #8** (`http://localhost:8080/job/krevu-pipeline/8/`)
- **Status:** `SUCCESS` (`3m 34s` total runtime while running isolated alongside live `krevu-api`, `krevu-web`, `prometheus`, and `grafana`)

---

## 2. Trivy Security Scan Report (`trivy.yaml` + Jenkins Build #8)

### Scan Policy ([trivy.yaml](../trivy.yaml))
- **Severity Gate:** `HIGH`, `CRITICAL` (`vulnerability.ignore-unfixed: true`)
- **Enabled Scanners:** `vuln`, `secret`, `misconfig`
- **Excluded Paths:** `.git`, `**/node_modules`, `**/.venv`, `**/bin`, `**/obj`, `reports`, `web/screenshots`

### Verified Trivy Scan Results (Jenkins Build #8)

| Scan Target | Report Output | Findings (`HIGH` / `CRITICAL`, unfixed ignored) | Secrets Detected | Notes |
|---|---|---|---|---|
| **Web Image (`krevu-web:latest`)** | `reports/trivy/trivy-web.json` | **0 vulnerabilities** | **0 secrets** | Upgraded [web/Dockerfile](../web/Dockerfile) to `nginx:alpine` (Alpine `3.24.4`) + `apk upgrade --no-cache` (down from 80 findings on EOL Alpine `3.21.3`). |
| **API Image (`krevu-api:latest`)** | `reports/trivy/trivy-api.json` | **1 vulnerability** | **0 secrets** | `.NET 10` runtime base image scan. |
| **Repository Filesystem (`.`)** | `reports/trivy/trivy-fs.json` | **5 vulnerabilities** | **0 secrets** | Excludes synthetic test fixtures via `reports` skip-dir rule in `trivy.yaml`. |
| **IaC & Manifests** | `trivy config` | Scanned on every build | — | Covers `deploy/k8s`, `api/Dockerfile`, `web/Dockerfile`, `docker-compose.yml`. |

### Running Trivy Locally or on EC2
- **Linux / EC2:** `chmod +x scripts/trivy-scan.sh && ./scripts/trivy-scan.sh`
- **Windows PowerShell:** `powershell -ExecutionPolicy Bypass -File scripts\trivy-scan.ps1` (pass `-FailOnFindings` to enforce CI exit code `1`)

---

## 3. Additional Offline Security Scans (`krevu-sandbox-scan`)

From Krevu's recorded repository self-scan ([security-review-final.md](security-review-final.md), OSV DB `2026-12-03`):
- **Semgrep (`krevu.yaml` + default rules):** `0` findings across `api/Krevu.Api`, `worker/krevu_worker`, `web/src`.
- **Gitleaks (production code & git history ~18.99 MB diff):** `0` findings in production code and `0` leaks in git history. *(Full working-tree scan detects 13 intentional synthetic test strings in secret-masking unit tests.)*
- **OSV-Scanner:** `0` vulnerabilities reported for `worker/requirements.txt` and `api/Krevu.Api`; `2` transitive JS packages flagged in `web/package-lock.json` (`dompurify@3.4.15` via `monaco-editor`, and dev-only `ws@8.22.2` via `puppeteer-core`).

---

## 4. Prometheus Alerting & Grafana Monitoring

- **Metrics Endpoint (`Krevu.Api`):** `GET /metrics` exposes `krevu_up`, `krevu_info`, `krevu_worker_state`, `krevu_runs_total`, and `krevu_http_requests_total` (`Prometheus` scrape interval `15s`).
- **Alert Rules ([deploy/monitoring/prometheus/alerts.yml](../deploy/monitoring/prometheus/alerts.yml)):**
  - `KrevuApiDown` (`critical`) — Fires if `up{job="krevu-api"} == 0` for `1m`.
  - `KrevuWorkerError` (`critical`) — Fires if `krevu_worker_state{state="error"} == 1` for `1m`.
  - `KrevuHigh5xxRate` (`warning`) — Fires if 5xx HTTP response rate exceeds `0.1 req/s` over `5m` for `2m`.
- **Grafana (`http://<host>:3000`):** Pre-provisioned `Krevu Overview` dashboard with 10 panels backed by the Prometheus datasource.
