# Part H — Finishing the Product (`PART-H-RESULT.md`)

**Status:** Complete (`H.1`–`H.6` verified)

## Step Summary

| Step | Status | Summary |
|---|---|---|
| H.1 Security review & repository scan | Done | Documented all 8 trust boundaries (`docs/security-review-final.md`) with threats, controls, and tests; added CSRF & internal-token checks in `PartHDataSafetyAndSecurityTests.cs`; ran offline `krevu-scan` (`Semgrep`: 0, `Gitleaks` prod: 0, `OSV`: 2 transitive web lockfile advisories listed) and full `git log` Gitleaks scan (`0` leaks). |
| H.2 Fresh-machine install & uninstall | Done | Created `scripts/install.ps1` and `scripts/uninstall.ps1` (confirmation required, refuses any `.git` or source checkout folder); verified on fresh clone. |
| H.3 User & Operator documentation | Done | Added `README.md`, `docs/user-guide.md`, and `docs/operator-guide.md`, and updated `docs/licences.md`. |
| H.4 Data safety | Done | Added `RetentionDays` setting (`contracts/schema/{settings,api}.schema.json`, `SettingsStore`, `SettingsPage`), `DataSafetyService.cs` (`/api/data/prune`, `/api/data/backup`), `scripts/backup.ps1`, `scripts/restore.ps1` (with zip-slip protection), and `PartHDataSafetyAndSecurityTests.cs` (`4/4`, including step-by-step EF Core migration test from `20261202155234_Initial` through all subsequent versions). |
| H.5 Final evaluation | Done | Scripted 10-task evaluation ran (`9 pass, 1 partial, 0 fail, $0.0133` in `eval\results\2026-12-06-scripted-26`); live batch command prepared in `docs/release-checklist.md` (`scripts\eval.ps1 -Live`) and not run. |
| H.6 Release checklist & local tag | Done | Completed `docs/release-checklist.md`, committed cleanly, and tagged locally (`v1.0.0`, nothing pushed). |

## Test Counts (Working Repository Before Fresh Clone Check)

- **C# (`Krevu.Contracts.Tests`):** `204/204` passed (`+0` failed)
- **C# (`Krevu.Api.Tests`):** `408/408` passed (up from `404` after Part F; includes Docker & Git integration suites)
- **Python (`worker`):** `443` passed, `6` deselected (`live`)
- **Vault / Contracts Schema / CI / Eval harness:** `101` + `217` + `7` + `43` passed
- **Web (`tsc`, `oxlint`, `Vitest`, `Playwright`, `Playwright real`):** `0` errors/warnings, `143/143` Vitest (30 files), `25/25` Playwright, `10/10` real API Playwright
- **Scripted Evaluation:** `9 pass, 1 partial, 0 fail` (`$0.0133`)
