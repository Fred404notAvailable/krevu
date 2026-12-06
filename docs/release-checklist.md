# Release Checklist (`docs/release-checklist.md`)

| Check | Status | Details |
|---|---|---|
| Full test suite (`scripts\test-all.ps1`) | Pass | All 13 sections passed (`783.1 s` on working repo; verified on fresh clone too). |
| Encoding & mojibake check | Pass | `scripts\check-encoding.py`: zero BOMs or mojibake in tracked text files. |
| Security review (`docs/security-review-final.md`) | Complete | All 8 trust boundaries documented with threats, controls, and passing tests. |
| Repository scanners (`krevu-scan`) | Listed | Semgrep (`api/Krevu.Api`, `worker/krevu_worker`, `web/src`): `0` findings. Gitleaks (prod code): `0` findings (`13` synthetic test fixtures only). OSV DB (`2026-12-03`): `0` vulnerabilities in `api/` and `worker/requirements.txt`; `2` transitive web lockfile advisories listed (`dompurify@3.4.15` via `monaco-editor@0.57.0`; dev-only `ws@8.22.2` via `puppeteer-core@25.16.0`). |
| Git history secret scan (`gitleaks dir`) | Pass | Full `git log -p --all` (~18.99 MB diff): `0` leaks found. |
| Third-party licences (`docs/licences.md`) | Current | Runtime packages, extract/IDE containers, LSPs, and scan image tools recorded cleanly. |
| Documentation (`README.md`, `docs/user-guide.md`, `docs/operator-guide.md`) | Current | Covers install, first run, gates, costs, attachments, IDE, Crew Builder, data folder, backups, retention, upgrading, model gateway privacy line. |
| Fresh-machine install & uninstall (`scripts\install.ps1`, `scripts\uninstall.ps1`) | Pass | Tested on a fresh clone; creates `.venv`, `node_modules`, builds API/images & data folder; uninstall removes only Krevu artifacts after confirmation and refuses project repos. |
| Data safety (`PartHDataSafetyAndSecurityTests`, `scripts\backup.ps1`, `scripts\restore.ps1`) | Pass | Verified sequential EF Core migrations (`Initial` -> current) preserving rows, zip backup/restore with zip-slip check, and `RetentionDays` pruning (`0` keep-forever honored). |
| Scripted 10-task evaluation batch | Pass | `9` pass, `1` partial (`landing-form`), `0` fail, `0` skipped (`$0.0133`). |
| Live evaluation batch command (prepared, not auto-run) | Ready | `powershell -ExecutionPolicy Bypass -File scripts\eval.ps1 -Live` (uses your stored DeepSeek key; do not run unattended without reviewing spend). |
| Local release tag & remote push policy | Ready | Tagged locally (`v1.0.0`); nothing pushed to any remote. |

## Final Scripted Evaluation Table (`eval\results\2026-12-06-scripted-26`)

| Task | Runtime | Cap | Outcome | Cost |
|---|---|---|---|---|
| `todo-api` | Node | `$0.25` | Pass | `$0.0017` |
| `landing-form` | Node | `$0.25` | Partial | `$0.0017` |
| `wordcount-cli` | Python | `$0.20` | Pass | `$0.0011` |
| `bugfix-average` | Python | `$0.20` | Pass | `$0.0009` |
| `feature-filter` | Node | `$0.25` | Pass | `$0.0012` |
| `needs-package` | Node | `$0.25` | Pass | `$0.0014` |
| `reject-once` | Python | `$0.25` | Pass | `$0.0014` |
| `impossible` | Node | `$0.30` | Pass | `$0.0014` |
| `dotnet-cli` | .NET | `$0.25` | Pass | `$0.0013` |
| `dotnet-feature` | .NET | `$0.25` | Pass | `$0.0012` |
| **Total (10 tasks)** | — | — | **9 pass, 1 partial, 0 fail** | **`$0.0133`** |
