# Krevu Operator Guide

## 1. Data Folder Layout

By default, Krevu stores all persistent state under `%LOCALAPPDATA%\Krevu` (override with `KREVU_DATA_DIR` or `-DataDir`):

- `krevu.db` — Main SQLite database (projects, chats, runs, gates, tool audit, settings).
- `worker-checkpoints.db` — LangGraph run checkpoints for pause/resume and crash recovery.
- `crew-profile.json` — Active custom Crew Builder profile (absent when using the built-in crew).
- `files/<runId>/` — Run screenshots and extracted attachment text.
- `snapshots/<runId>/` — Step rewind snapshots (size-capped per run).
- `backups/` — Archives created by `scripts\backup.ps1` or `POST /api/data/backup`.

## 2. Config Profiles & Model Gateway Privacy Line

- Model pricing, token limits, and endpoint selection live in `config/model.json` (plus `config/licences.json` for dependency licence policy).
- Custom crew customizations live cleanly in `<DataDir>/crew-profile.json` and cannot override `ToolPolicy`, `PathGuard`, cost caps, gates, or sandbox isolation.
- **Privacy line (`modelGateway`):** Prompts and diffs leave this machine **only** to your configured model provider endpoint (`https://api.deepseek.com` or your configured gateway displayed read-only in Settings). All tool execution, file reads, git operations, security scanning, and attachment parsing run locally inside offline containers. If using a local gateway, prompts stay on-machine.

## 3. Logs & Auditing

- Structured API/worker logs are printed with automatic secret redaction (`Redactor` / `SecretMask`).
- Every agent tool call (decision, reason, redacted argument summary, rule ID) is recorded in `ToolAudit` and exportable from the Run Trace panel.

## 4. Backups, Restore & Retention Pruning

- **Create a backup:**
  ```powershell
  powershell -ExecutionPolicy Bypass -File scripts\backup.ps1
  ```
  (Or `POST /api/data/backup` when running.)
- **Restore a backup:**
  ```powershell
  powershell -ExecutionPolicy Bypass -File scripts\restore.ps1 -Archive <path-to-zip>
  ```
  `restore.ps1` rejects zip-slip (`..` traversal) paths before writing any file.
- **Retention pruning:** Configure **Data retention (days)** in **Settings -> Account** (default `30`; `0` keeps forever). Trigger immediate pruning anytime via `POST /api/data/prune` to remove expired `files/<runId>` and `snapshots/<runId>` folders while preserving chat/audit metadata.

## 5. Upgrading & Database Migrations

- Pull updated source, re-run `scripts\install.ps1 -NoStart`, and start `scripts\dev.ps1`.
- Krevu automatically runs Entity Framework Core `MigrateAsync()` on startup to upgrade existing SQLite databases cleanly across schema versions (`Initial` through current) without losing prior projects, chats, or runs. Back up `<DataDir>` first before upgrading major releases.

## 6. Resetting Local Passcode or Uninstalling

- **Clear forgotten local passcode (local machine CLI only):**
  ```powershell
  dotnet run --project api/Krevu.Api -- --reset-passcode
  ```
- **Uninstall containers, images, and Krevu data (never touches project folders):**
  ```powershell
  powershell -ExecutionPolicy Bypass -File scripts\uninstall.ps1
  ```
