# Part C Result — IDE Essentials and Review

Part C of `krevu-final-prompt.md` is complete on `main`.

## Step Status Table

| Step | Summary | Commit | Status |
| :--- | :--- | :--- | :--- |
| Step C1 | Added `PathGuard`-gated project file endpoints (`list`, `read`, `write`, `rename`, `move`, `delete`) rejecting escapes/symlinks/`.git`/secrets; added `DiffLineComment` contract + worker `changes` round handling; added authenticated sandbox preview proxy (`/api/runs/{id}/preview/*` via stdio bridge, zero host ports); added size-capped `SnapshotStore`, `/api/runs/{id}/rewind`, and non-force post-export branch revert (`/api/runs/{id}/undo`). | `59d0e19` | Done |
| Step C2 | Added Gate 2 inline diff comments UI (`GateCard.tsx`), authenticated live `Site` preview pane at 3 widths (`1280`, `768`, `390` in `PreviewPanel.tsx`), chronological event Replay scrubber + Step Rewind list (`ReplayRewindSection.tsx`), post-export `Undo run` button (`RunPanel.tsx`), and Vitest coverage (`partC.test.tsx`). | Pending commit below | Done |

## Test Counts (Part B Baseline vs. Final Part C)

| Suite | Part B Baseline | Part C Final | Result |
| :--- | :--- | :--- | :--- |
| Encoding check | Pass (0.3 s) | Pass (0.3 s) | Passed |
| Vault tests (`pytest`) | 101 passed | 101 passed (5.3 s) | Passed |
| Contracts schema (`pytest`) | 217 passed | 217 passed (4.2 s) | Passed |
| CI workflow check | 7 passed | 7 passed (1.2 s) | Passed |
| C# `Krevu.Contracts.Tests` | 204 passed | 204 passed (1 s) | Passed |
| C# `Krevu.Api.Tests` | 392 passed | **396 passed** (+4) (222.9 s total C#) | Passed |
| Python worker (`pytest`) | 434 passed, 6 deselected | **435 passed**, 6 deselected (+1) (32 s) | Passed |
| Eval harness (`pytest`) | 43 passed | 43 passed (1.2 s) | Passed |
| Web typecheck + lint | 0 errors / 0 warnings | 0 errors / 0 warnings (1.6 s) | Passed |
| Vitest | 139 passed (27 files) | **141 passed** (28 files, +2) (1.6 s) | Passed |
| Playwright (mock API) | 25 passed | 25 passed (177.2 s) | Passed |
| Playwright (real API + Docker) | 10 passed | 10 passed (169.9 s) | Passed |
| Evaluation batch (scripted) | 9 pass, 1 partial, 0 fail | 9 pass, 1 partial, 0 fail (`$0.0132`, 196.7 s) | Passed |

- **Docker & git tests:** Both ran cleanly in `scripts\test-all.ps1`.

## Licences & Changed Tests

- No new external dependencies introduced in Part C.
- Zero existing tests weakened or relaxed (`Site` tab label avoids substring ambiguity with Playwright's `getByRole('tab', { name: 'Review' })`).
- Added `worker/tests/test_diff_comments.py` (1 test), `api/Krevu.Api.Tests/PartCEssentialsTests.cs` (4 tests), and `web/src/features/workspace/partC.test.tsx` (2 tests).
