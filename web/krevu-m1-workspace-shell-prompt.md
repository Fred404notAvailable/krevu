# M1: Build the Workspace shell with a simulated run

**Before you start:** M0 (the Krevu login with the particle kit in `src/particles/`) must be done and passing. Read `CLAUDE.md` and `docs/reference/` first, including `krevu-ux-plan.md`.

**Goal of this milestone:** a clickable app on mock data where a developer can sign in, finish first-run setup, start a simulated run, approve the plan, watch the pipeline build, see a test fail and heal, review the result, and reopen the run later from Recent chats. No real backend yet. The gate is: **someone who has never seen Krevu can click through the whole story without help.**

Work in the order below. After each numbered step run `npm run build`, `npm run lint` and `npm run test`, fix problems, then continue.

---

## 1. App shell and routing
- React Router routes: `/login`, `/setup`, `/` (Workspace), `/ide`, `/chats` (opens as a drawer over the pipeline pane, with its own URL), `/runs`, `/runs/:id`, `/crews`, `/vault`, `/sandbox`, `/settings`.
- Screens other than Workspace, IDE, Chats and Setup are **stubs** with a title, one sentence of purpose from the UX plan, and a quiet empty state. They must still be reachable and keyboard accessible.
- Route guard: if not signed in, go to `/login`. If signed in but setup is not complete, go to `/setup`.
- Layout component `AppShell`: left rail (8 items with `ParticleIcon`s, active item has the single indigo particle and a text label), top bar, and the routed content. The whole window has a `ParticleRim radius=20`.
- Rail is collapsible to icons only (remember per user in `localStorage`). Below 900 px it becomes a bottom bar with the 5 most important items and a "More" menu.

## 2. Mock backend behind interfaces
Create `src/api/` with these interfaces and in-memory mock implementations (persist to `localStorage` so chats survive reloads):
- `AuthApi`, `SettingsApi` (model keys, cost cap), `ProjectsApi`, `ChatsApi` (list, get, create, append message, rename, pin, archive, delete, search), `RunsApi` (start, subscribe to events, approve, reject, stop, resume).
- `RunEvent` union in `src/api/events.ts`. Include at least: `plan.proposed`, `gate.opened`, `gate.resolved`, `agent.started`, `agent.progress`, `agent.finished`, `file.changed`, `tests.started`, `tests.failed`, `heal.attempt`, `tests.passed`, `review.opened`, `run.finished`, `run.failed`, `cost.updated`. Every event has `runId`, `at`, and typed payload.
- **Run simulator** (`mockRunEngine.ts`): a deterministic state machine that plays the lifecycle from the UX plan: plan, approve gate, build (Architect, API dev, DB dev, Auth dev in parallel), tests, one failing test, 2 heal attempts, pass, review gate, finish. Step durations 0.6 to 2 s so a demo takes about 40 s. Support pause, stop, reject-with-reason (re-plans once), and "healing exhausted" through a flag in Settings (for testing the hand-back state).
- Components must only depend on the interfaces, never on the mock. M2 will swap in a real backend.

## 3. First-run setup (`/setup`)
Three steps in one solid panel with a particle rim: add a model key (stored locally, masked, with a "Test" button that always succeeds in the mock), choose a project folder (a text field plus a "Use demo project" button), and a Docker check (mock: green after 1 s, with a toggle in Settings to simulate "Docker isn't running" so that state can be reviewed). Words for each state exactly as in the UX plan's States table. Finishing lands on the empty Workspace.

## 4. The Workspace (the main screen)
Six areas, resizable with drag handles (min sizes enforced, layout remembered per project in `localStorage`, double-click a handle to reset):
1. **Top bar:** project switcher, chat title (editable), run status chip with words and a `StatusDot`, Pause and Stop buttons, cost so far, Ctrl K hint.
2. **Pipeline pane:** the agents as particle clusters joined by flow lines (use the shapes from `krevu-particle-ui.html`): done = bright, running = flickering, waiting = dim, gate = indigo. A text label under each. Clicking a step opens its file in the editor, its logs in the terminal, and its tool calls in the activity feed (one click moves all three).
3. **Editor and diff pane:** tabs Plan, Editor, Diff. Monaco for Editor and Diff (read from an in-memory virtual file system produced by `file.changed` events). The Plan tab shows the plan as editable markdown with Approve plan, Edit and Reject buttons when a gate is open.
4. **Terminal and tests pane:** live log stream, and a Tests tab with a list of tests, pass or fail words, and the failing test quoted.
5. **Run panel:** the approval gate card pinned at the top when open (Handoff motif, small; the single indigo element), the activity feed (tool calls, agent messages), and the prompt box at the bottom.
6. **Empty state** (no chat yet): one prompt box, three example prompts, "Open an existing folder", and the Ring scene filling the empty area (never behind the prompt box).

**Behaviours to implement exactly:**
- Starting a run creates a chat, then the simulator plays. The pipeline, panes, status chip and cost update live from events only (no direct state pokes).
- Approval gate: shows what is decided, the plan or diff, and the estimated cost. Buttons Approve, Edit, Reject (with a reason box). Keyboard shortcuts shown on the buttons. Badge on the Chats and Runs rail items while waiting.
- Failure and heal: a failing test scatters its pipeline node and the panel states which test failed and why in words. Show `Healing, attempt 2 of 5` with a Stop healing button and the proposed diff inline. On pass the node re-forms. After 5 failed attempts show "Couldn't fix this in 5 attempts." with Edit by hand, Retry with a hint, Roll back.
- Take over by hand: editing a file while a run is active pauses the run at the next safe step and records a "You edited auth.ts" entry; a Resume button continues.
- Run finished: summary (files changed, tests passing, cost, time) with buttons Open diff, Export (downloads a markdown report), New run.
- The particle behaviour for each state follows `CLAUDE.md`, and every state is also written in words.

## 5. Recent chats (`/chats`)
- A drawer over the pipeline pane. Rows show title (from the first prompt, editable), project, one-line last message, time and a status word (Running, Needs you, Done, Failed). Groups: Today, Yesterday, Last 7 days, Older. Search over titles and messages, filters for project and status, pin to top, rename, duplicate as new chat, export as markdown, archive, delete (with undo toast for 6 s).
- Opening a chat restores messages, pipeline state, open files and the latest diff. A chat waiting at a gate opens with the gate card pinned. Continuing: the next message steers a running run or starts a follow-up run in the same chat.
- States from the UX plan: No recent chats, Project folder missing (opens read-only with Locate folder and Remove chat), Long chat (offer to summarise and continue).
- The top bar shows the current chat's title with a menu of the last five chats. Command palette command: Open recent chat.

## 6. IDE (`/ide`)
Full-screen version of the editor and terminal sharing the same virtual file system and run:
- Explorer with a file tree (a marker on files the crew changed), tabs, split view, quick open (Ctrl or Cmd + P), search across files, a Git panel (mock status and diff), terminal and problems panel, a collapsible chat dock with the prompt box and the pinned gate card, and an Open in VS Code button (a placeholder that shows a toast in this milestone).
- Crew changes show as gutter marks with Accept and Revert per change.
- Editing during a run pauses it exactly as in the Workspace.
- Rims only around panes. Code stays on a solid surface.

## 7. Command palette
Ctrl or Cmd + K from anywhere. Fuzzy search over: screens, chats, files, settings, and actions (New run, Pause, Stop, Approve plan when a gate is open, Toggle rail, Open IDE, Open recent chat). Arrow keys and Enter, Escape closes, results grouped, shortcuts shown. It is a solid panel with a particle rim.

## 8. Settings (only what M1 needs)
Models and keys (per-agent model dropdowns, mock), Approvals (plan approval always on, optional gate before each file write), Cost cap, and a **Developer** section with simulator switches: Docker down, No model key, Healing exhausted, Slow mode, Reset demo data.

## 9. States and polish
Implement every row of the UX plan's States table with the exact wording. Add the loading state (`ParticleLoader`), toasts with `StatusDot`, and error boundaries that show a plain message and a Retry button.

---

## Acceptance tests (all must pass; write Playwright tests for 1 to 7)
1. Fresh profile: login, setup (3 steps), and the empty Workspace appear in order with no console errors.
2. Start a run from an example prompt: the plan appears, the gate card is pinned, the Chats and Runs rail badges show, Approve starts the build, agents run in parallel, one test fails, healing attempts show `2 of 5`, tests pass, the Review gate opens, approving finishes the run with a summary.
3. Reject the plan with a reason: the plan is revised once and the gate re-opens.
4. Enable "Healing exhausted": the hand-back state shows Edit by hand, Retry with a hint and Roll back, and each works.
5. Edit a file mid-run: the run pauses, the edit is recorded, Resume continues from the edited file.
6. Reload the page mid-run: the chat is in Recent chats with the right status; opening it restores the state and continuing works.
7. Command palette: Ctrl or Cmd + K, type "chat", open a recent chat with only the keyboard.
8. Keyboard only: every control reachable, visible focus rings, Escape closes drawers and palette.
9. Reduced motion on: no continuous animation, still formations, all states still readable in words.
10. At 1440×900 and 390×844 there is no horizontal scroll, panes are usable, and live particles are at most 6,000 and 3,000.
11. Lighthouse accessibility is 95 or more on `/`, `/ide`, `/chats`.
12. Search the repo for `DevCrew`: no occurrences. No text, code or input has particles behind it.

## Out of scope
A real backend, real Docker, real LLM calls, auth beyond the mock, team features, the Crew builder and Skill editor (stubs only), light theme polish (tokens only).

## Deliverable
A summary with: routes and screens built, the `RunEvent` list, the files created, screenshots (1440×900 and 390×844) of Workspace mid-run, gate open, failed and healing, finished, Recent chats, IDE, and command palette, the Playwright results, and anything you could not verify.
