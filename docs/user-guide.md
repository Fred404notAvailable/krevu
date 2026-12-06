# Krevu User Guide

## 1. Installation & First Run

1. Run the installer from PowerShell in the repository root:
   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\install.ps1
   ```
2. Complete the three-step setup wizard in the browser:
   - Choose a local project folder (or load the built-in demo project).
   - Add your DeepSeek API key in **Settings -> Model key** (stored in the OS credential store; masked on read).
   - Set your default per-run cost cap (default `\$2.00`).

## 2. Starting Runs & Approval Gates

Every prompt moves through two human gates:

- **Gate 1 (Plan approval):** The Architect proposes the file list, task plan, and packages. You can **Approve**, **Edit** the plan, or **Reject** with feedback so the crew revises it. No source files are written before Gate 1 approval.
- **Gate 2 (Review & export):** Once tests, security scans, licence checks, visual checks (when applicable), and review pass inside the sandbox, Krevu displays the full diff and inline file comments. You can approve all or selected files, request follow-up change rounds (optionally commenting directly on diff lines), or reject.
- **Post-export undo:** If you want to undo an exported commit later, **Undo last run** creates a non-force revert commit on the run branch (`krevu/run-<id>`).

### Optional Prompt Flags

Below the expanded prompt box (all off by default):
- **Test-first:** Runs the Test Engineer before coding so QA verifies failing tests first.
- **Second opinion:** Runs an additional review pass before opening Gate 2.
- **Docs:** Generates `API-NOTES.md` via `docs.write` during export.

## 3. Costs & Caps

- Every model call checks remaining budget before running (`CostTracker.precheck`) using worst-case token pricing from `config/model.json`.
- If a run reaches its cost cap, it pauses safely so you can raise the cap or stop without losing progress.
- **Runs & Costs** displays cumulative token spend, per-agent cost breakdowns, execution timelines, and redacted tool audit logs.

## 4. Attachments, Mentions & Project Notes

- Attach text, Markdown, CSV, JSON, PDF, Word/Excel/PowerPoint files, or supported images (up to 10 files, 20 MiB each). Document extraction runs inside an offline Docker container.
- Type `@` in the prompt box to reference specific project files or folders, or `/` to insert reusable plain-text prompt templates configured in **Settings**.
- On existing repositories, the Architect can map project structure into `PROJECT_MAP.md` for one-click promotion into `KREVU.md` (editable in **Settings -> Project notes**).

## 5. Embedded IDE & Live Preview

- **Workspace -> IDE tab:** Opens a sandboxed `code-server` instance connected strictly to the current run's working copy. Human edits pause agent writes safely until resolved. Optional inline ghost-text completions can be enabled under **Settings -> Embedded IDE** (off by default).
- **Site preview tab:** For web apps, starts the dev server inside the sandbox and serves an authenticated same-origin preview frame at desktop (`1280px`), tablet (`768px`), and mobile (`390px`) widths.

## 6. Crew Builder & Settings

- **Crew Builder (`/crews`):** Edit per-agent instructions, narrow allowed tools (you can remove tools per agent, never add tools beyond the built-in role), add skill hints, view diffs against the built-in baseline, run a `\$0` scripted dry run, and reset to the built-in crew in one click.
- **Settings:** Configure per-project approval rules, optional local learning from approvals (**Learn from my approvals**, off by default, clearable anytime), sandbox pre/post tool hooks, optional **Local passcode** protection, and artifact **Data retention** days.
