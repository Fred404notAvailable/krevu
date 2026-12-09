# Part D Result — Login and Accounts

Part D of `krevu-final-prompt.md` is complete on `main`.

## Step Status Table

| Step | Summary | Commit | Status |
| :--- | :--- | :--- | :--- |
| D.1–D.3 | Implemented optional `PasscodeService` (off by default, PBKDF2-SHA256 210,000 iterations + random 16-byte salt, constant-time verify, exponential lockout after 5 failures capped at 15 min returning 429, 12 h expiring HttpOnly/Bearer sessions). Protected every `/api/*` REST route, `/api/runs/{id}/stream` WebSocket, IDE proxy, and Preview proxy in `Guards.cs` while keeping CSRF/`Origin` checks and CLI-only `--reset-passcode` reset. Added unlock screen (`App.tsx`) and `#account` passcode settings (`SettingsPage.tsx`). | Pending commit below | Done |
| D.4 | Verified `docs/decisions.md` documents local single-user passcode scope vs. full multi-user accounts out of scope. | Included | Done |
| D.5 | Added `PartDPasscodeTests.cs` and `partD.test.tsx`. | Included | Done |

## Test Counts (Part C Baseline vs. Final Part D)

| Suite | Part C Baseline | Part D Final | Result |
| :--- | :--- | :--- | :--- |
| Encoding check | Pass (0.3 s) | Pass (0.2 s) | Passed |
| Vault tests (`pytest`) | 101 passed | 101 passed (5.2 s) | Passed |
| Contracts schema (`pytest`) | 217 passed | 217 passed (4.5 s) | Passed |
| CI workflow check | 7 passed | 7 passed (1.2 s) | Passed |
| C# `Krevu.Contracts.Tests` | 204 passed | 204 passed (1 s) | Passed |
| C# `Krevu.Api.Tests` | 396 passed | **397 passed** (+1) (224 s total C#) | Passed |
| Python worker (`pytest`) | 435 passed, 6 deselected | 435 passed, 6 deselected (32 s) | Passed |
| Eval harness (`pytest`) | 43 passed | 43 passed (1.2 s) | Passed |
| Web typecheck + lint | 0 errors / 0 warnings | 0 errors / 0 warnings (1.7 s) | Passed |
| Vitest | 141 passed (28 files) | **142 passed** (29 files, +1) (1.7 s) | Passed |
| Playwright (mock API) | 25 passed | 25 passed (177.7 s) | Passed |
| Playwright (real API + Docker) | 10 passed | 10 passed (175 s) | Passed |
| Evaluation batch (scripted) | 9 pass, 1 partial, 0 fail | 9 pass, 1 partial, 0 fail (`$0.0132`, 196.4 s) | Passed |

- **Docker & git tests:** Both ran cleanly in `scripts\test-all.ps1`.
- **No relaxed assertions, zero new external packages, zero plaintext passcodes in DB or logs.**
