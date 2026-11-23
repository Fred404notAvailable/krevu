# Krevu – UX Plan

Nov 10, 2026 · @fred

Krevu is one live workspace where a solo developer describes an app, watches a crew of agents build it, and approves at the gates. This plan sets the principles, the screens, the key flows and the build order before any code is written.

## Design principles

1. **One workspace is home.** The developer lives on a single screen with the pipeline, editor and terminal side by side. Other pages (Vault, Settings) are visits, not destinations.
2. **The human is one click from every decision.** Approvals, failed tests and questions from agents surface in place, never in a separate inbox.
3. **Show the mechanism.** Every agent step, tool call, diff and test result is visible. Nothing happens in a black box.
4. **Fail in words, fix in view.** A failure is stated plainly, and the self-healing loop is shown as it runs, with a way to stop it.
5. **Local first, keyboard first.** Runs happen on the developer's machine, and everything is reachable from a command palette.
6. **Particles are the material, text stays solid.** Edges, icons, charts and status marks are particles. Text, code and numbers never sit on them.

## The user and their jobs

The primary user is a solo developer or indie hacker with a side project or small product, limited time, and a healthy distrust of agents that touch their code. They run Docker locally and want to stay in control. The design is judged by how fast they get from idea to a diff they trust.

| Job | Moment | What Krevu must do |
| --- | --- | --- |
| Turn an idea into a plan | Starting a project | Accept a plain prompt, return a plan they can edit in minutes |
| Stay in control | Before any code is written | Stop at an approval gate with the plan and cost estimate |
| Understand what the crew is doing | While agents run | Show each agent, its step, and its tool calls live |
| Trust the result | When tests run | Show real test output, and what the agent changed to fix a failure |
| Take over by hand | Any time | Open any file in the editor without leaving the run |
| Reuse what works | Between projects | Save skills and crews to the Vault and run them again |
| Keep cost and privacy in check | Always | Show tokens and cost per run, and keep data local by default |
| Pick up where they left off | Returning to a project | List recent chats, reopen one with its history and run state, and continue it |
| Work in real code | Any time | A full IDE with file tree, search, git and terminal, without leaving Krevu |

## The live workspace

The Workspace is a six-area screen: rail, pipeline, editor and diff, terminal and tests, run panel, and a top bar. Panes can be resized and collapsed, and the layout is remembered per project.

**Workspace layout (diagram as text).** A top bar spans the window (project and run status on the left; Pause, Stop and Ctrl K on the right). Below it, left to right:
1. **Rail:** Workspace (active), IDE, Chats, Runs, Crews, Vault, Sandbox, Settings.
2. **Pipeline pane:** agents and live status (Architect, API dev, DB dev, Auth dev, Tests, Review). Review is highlighted because it needs the human. Click a step to open its file.
3. **Centre column:** Editor and diff on top (tabs: Plan, Editor, Diff), Terminal and tests below (live logs and test results).
4. **Run panel:** the Approval gate card pinned at the top when needed (highlighted), the Activity feed (tool calls and logs), and the Prompt box at the bottom (steer or ask the crew).

The pipeline is the index of the run. Clicking a step opens its file in the editor, its logs in the terminal, and its tool calls in the activity feed, so one click moves all three. The approval gate is pinned to the top of the run panel while it waits, and it is the only thing that interrupts the developer. The Chats item in the rail opens the recent chats list over the pipeline pane, and the IDE item expands the editor and terminal to a full screen.

## The IDE

The IDE is a real code editor inside Krevu, so the developer never has to leave to fix or extend what the crew built. It opens from the rail, from the Workspace editor pane, or by pressing Ctrl or Cmd + P. It shares the Workspace's project, terminal and run, so a run keeps going while the developer works.

**IDE layout (diagram as text).** A top bar (project, git branch, run status; Open in VS Code, Ctrl P). Below it, left to right:
1. **Explorer:** file tree, search, git. Files the crew changed carry a marker.
2. **Centre column:** Editor on top (tabs, split view, quick open; crew-changed lines highlighted with a gutter mark), Terminal and problems below (sandbox shell, tests, git output).
3. **Chat dock:** ask the crew; the Approval gate card is pinned if a gate is waiting; the Prompt box at the bottom continues the chat.

| Feature | What it does | Priority |
| --- | --- | --- |
| Editor | Tabs, split view, syntax highlighting, format on save, themes | P1 |
| Explorer | File tree with a marker on every file the crew changed | P1 |
| Quick open and search | Open a file by name, search across the project | P1 |
| Crew changes | Gutter marks on changed lines, with accept or revert for each change | P1 |
| Git | Status, diff, commit and branch switch | P1 |
| Terminal | Shell in the sandbox or on the machine, with test output and problems | P1 |
| Chat dock | Collapsible chat so the developer can ask the crew without leaving the file | P1 |
| Open in VS Code | Hand the project to the developer's own editor | P1 |
| Language servers | Go to definition, rename and autocomplete | P2 |
| Debugger and extensions | Breakpoints and an extension marketplace | P2 |

Typing in a file while a run is active pauses the run at the next safe step and records the edit as a user change. A Resume button then continues from the edited code.

## Recent chats

Every conversation with the crew is saved as a chat. The developer can open any recent chat and continue it exactly where it stopped, whether the run finished, failed or is waiting for approval.

**Recent chats (diagram as text).** Left: the list, with a search box, filters (all projects, all statuses), and rows grouped by day. Each row has a title, a one-line last message and a status word. Example rows: "REST API with auth: Plan ready for your review: Needs you" (highlighted), "Fix login redirect: Tests passing, 3 files changed: Done", "Add webhook route: Could not fix after 5 tries: Failed". Right: the opened chat, with its history, run state and files restored, the Approval gate card pinned ("The Architect plan is waiting for you"), and a "Continue this chat" prompt box at the bottom.

- **Where it lives.** The Chats item in the rail opens the list over the pipeline pane. The command palette has Open recent chat, and the Workspace top bar shows the current chat's title with a menu of the last five.
- **What a row shows.** A title taken from the first prompt (editable), the project, one line of the last message, the time, and a status word: Running, Needs you, Done or Failed.
- **Finding one.** Chats are grouped as Today, Yesterday, Last 7 days and Older. Search covers titles and messages, filters cover project and status, and pinned chats stay at the top.
- **Opening.** The full message history, pipeline state, open files and latest diff come back. A chat that stopped at a gate opens with the gate card pinned at the top.
- **Continuing.** A new message goes into the same chat, with the plan, decisions and changed files as context. It steers a run that is still going, or starts a follow-up run if the last one finished.
- **Managing.** Rename, pin, duplicate as a new chat, export as markdown, archive or delete. Chats are stored on the developer's machine.

## Screen map and navigation

Krevu has 16 screens, but the developer spends nearly all their time on one. The left rail has eight items: Workspace, IDE, Chats, Runs, Crews, Vault, Sandbox and Settings. A quick editor pane stays inside the Workspace, and the IDE is its full-screen version. Chats opens the list of recent chats. A command palette (Ctrl or Cmd + K) reaches everything else.

| Screen | Purpose | Reached from | Priority |
| --- | --- | --- | --- |
| Sign in | Authenticate, then show the intro story once per session | App start | P0 |
| First-run setup | Add a model key, pick a project folder, check Docker is running | After first sign in | P0 |
| Workspace | Prompt, pipeline, editor, terminal and approvals on one screen | Rail, default home | P0 |
| Recent chats | List of past chats. Open one to see its history and run state, then continue it | Rail (Chats), command palette | P0 |
| IDE | Full-screen editor with file tree, tabs, search, git, terminal and the crew's changes | Rail, command palette, Workspace editor pane | P1 |
| Command palette | Jump to any screen, run, file or setting; start a run | Ctrl or Cmd + K anywhere | P0 |
| Settings: Models and keys | Choose models per agent, store keys locally | Rail, palette | P0 |
| Project switcher | Change project without leaving the workspace | Top bar of Workspace | P1 |
| Runs | History of runs with status, cost and duration | Rail | P1 |
| Run detail | Replay one run step by step, with diffs and logs | Runs list, Workspace | P1 |
| Vault | Browse and search the 100 skills, see which agents use them | Rail | P1 |
| Sandbox | Containers, images, resource limits, live logs | Rail | P1 |
| Integrations | Connect and test MCP servers | Settings, palette | P1 |
| Settings: Approvals | Choose which steps always need a human | Settings | P1 |
| Crews | Build or edit a crew as a graph of agents | Rail | P2 |
| Skill editor | Write or edit a skill, test it on a sample | Vault | P2 |

P0 is what the first build needs, P1 makes it a daily tool, and P2 is for power users. Account and team screens are left out on purpose, because the first user is one person on one machine.

## Key flows

Every run follows one spine: plan, approve, build, test, heal, review. The diagram shows where the human steps in and where the loop can stop. Five paths are worth designing in detail.

**Run lifecycle (diagram as text).** Your prompt → **Plan** (Architect) → **Approve the plan?** (human gate). "Edit or reject" loops back to Plan; "yes" continues → **Build** (Dev crew) → **Tests pass?** "Yes" → **Review** (human gate: approve the diff). "No" → **Self-heal** (up to 5 tries) → patch and retest (back to Build). If the limit is hit → **Hand back to you** (edit, retry or revert). The human decides at two gates; everything between loops until tests pass.

**1. First run (a new user, about 3 minutes)**

1. Sign in and watch the short intro, or skip it.
2. First-run setup: add a model key, choose a project folder, and see a green check that Docker is running.
3. Land on an empty Workspace with one prompt box and three example prompts.
4. Type a prompt and press Enter. The Architect returns a plan in the right pane.
5. Read the plan, edit it if needed, and press Approve plan. The crew starts.

**2. Approval gate**

1. The run pauses and the gate card moves to the top of the right pane, with a badge on the Runs rail item.
2. The card shows what is being decided, the plan or diff, and the estimated cost.
3. The user chooses Approve, Edit, or Reject with a reason. Keyboard shortcuts are shown on the buttons.
4. Reject sends the reason back to the Architect, who revises the plan.

**3. Failure and heal**

1. A failing test scatters its pipeline node and the panel says which test failed and why, in words.
2. The Test agent proposes a patch. The diff appears inline with an attempt counter, for example 2 of 5.
3. If the tests pass, the node re-forms and the run continues. If the limit is reached, the run stops and offers three actions: edit by hand, retry with a hint, or roll back.

**4. Take over by hand**

1. Click any file in the pipeline or diff to open it in the editor pane.
2. Edits pause the run and are saved as a user change on the run's timeline.
3. Press Resume and the crew continues from the edited code, with a short note of what changed.

**5. Continue a recent chat**

1. Click Chats in the rail, or press Ctrl or Cmd + K and choose Open recent chat.
2. Find the chat by title, search or filter, and open it. Its history, pipeline and files come back.
3. If it stopped at a gate, answer the gate card. If it failed, choose edit by hand, retry with a hint, or roll back.
4. Type the next message in the prompt box. It steers the run, or starts a follow-up run in the same chat if the last one finished.

## States and edge cases

Every screen needs these states designed before it is built. The words are fixed here so the interface says the same thing everywhere.

| State | Where | What the user sees and can do |
| --- | --- | --- |
| Empty | Workspace with no project | One prompt box, three example prompts, and "Open an existing folder" |
| Docker not running | First-run setup, Sandbox, any run | "Docker isn't running." with a Retry button and a link to the fix guide. Runs are blocked, the editor still works |
| No model key | Any run | "Add a model key to start." with a button to Settings. The prompt box stays usable as a draft |
| Running | Workspace, Run detail | Live pipeline, current agent named in words, a Pause button and a Stop button |
| Waiting for approval | Workspace | The gate card pinned at the top of the right pane, a badge on the Runs rail item, and the run paused until answered |
| Tests failing | Workspace | Failed test named and quoted, self-healing attempt count (for example 2 of 5), a Stop healing button |
| Healing exhausted | Workspace | "Couldn't fix this in 5 attempts." with the last diff, and options to edit by hand, retry with a hint, or roll back |
| Budget reached | Workspace | Run paused at the cost cap with the cost so far, and options to raise the cap or stop |
| Connection lost | MCP, model API | Named service, Retry, and what still works offline |
| Run finished | Workspace | Summary of files changed, tests passing, cost and time, and buttons to open the diff, export, or start the next run |
| No recent chats | Chats list | "No chats yet." with a button to start one and the three example prompts |
| Project folder missing | Opening a recent chat | The chat opens read-only with its full history. "Folder not found." with Locate folder and Remove chat buttons |
| Long chat | Continuing a recent chat | "This chat is long." with options to summarise and continue, or start a new chat with the summary |

A rule for all of them: say what happened, say what is safe, and offer the next action in the same place. Never show a raw stack trace as the only message.

## Particle language in the workspace

The workspace uses the particle system from the earlier pages, with one extra rule: the denser the screen, the quieter the particles. Particles show state and structure. They never decorate working areas.

- **Window and pane edges:** a particle rim around the window and each pane. The editor and terminal get rims only, so code stays on a solid surface.
- **Rail icons:** particle icons, with the single indigo particle on the active item.
- **Pipeline:** each agent is a cluster. Done is bright, running is flickering, waiting is dim, and the approval gate is indigo.
- **Run states:** drift while idle, gather while the crew works, form on completion, scatter and heal when tests fail and get fixed. Each is always paired with a word.
- **Empty Workspace and loading:** the only places where a full scene (the Ring or Flow) fills the space, and never behind the prompt box.
- **Approval gate:** the Handoff motif, small, beside the gate card.
- **Budget:** about 6,000 particles for the whole screen, paused when the window is hidden, and a still version under reduced motion.

## Build order

Build the interface in six milestones, with the shell clickable on mock data before the backend is connected. Each milestone ends with a check that a person can run.

**Build order (diagram as text).**

| Milestone | What ships | Gate to pass |
| --- | --- | --- |
| M0 Foundations | Tokens, fonts, particle kit, Krevu login | Login passes all tests |
| M1 Shell | Shell, palette, setup, recent chats, mock data | Clickable with a fake run |
| M2 Live runs | Live pipeline, streaming, gate, sandbox | One real run, end to end (the gate that proves the design) |
| M3 Heal and IDE | Heal loop, IDE, edit by hand, resume, roll back | A failure heals or is handed back |
| M4 Daily tool | Runs, Vault, Sandbox, MCP, Settings | Used daily for a week |
| M5 Power tools | Crew builder, skill editor | A custom crew runs |

M0 is the login rebuild already specified. M1 lets the design be judged without waiting for the agents, and M2 is where the risk sits, so it comes before any polish. No dates are set because team size and backend readiness are not known yet. Recent chats appear as a list on mock data in M1 and become saved history in M2, and the full IDE arrives in M3.

## Open decisions

These change the design, so they are best settled before build. Each has a recommended default.

1. **Where Krevu runs.** A desktop app or a local web app opened in the browser. Recommended: local web app first, since it is faster to build and the Docker sandbox is already local.
2. **IDE depth.** Decided: a built-in IDE with file tree, search, git and terminal, plus a button to open the project in VS Code. Still open: whether autocomplete and go to definition are needed at launch. Recommended: leave them for later.
3. **Default approval gates.** Recommended: plan approval always on, then an optional gate before each file write that the user can switch off once they trust the crew.
4. **Self-healing limit.** Recommended: 5 attempts per failing test, then stop and hand over.
5. **Cost cap.** Recommended: a default cap per run that the user sets in first-run setup, with a pause rather than a stop when reached.
6. **Models at launch.** One provider or several per agent. Recommended: several, chosen per agent in Settings, with a sensible default for each.
7. **Sharing.** Whether runs can be exported or shared. Recommended: export a run as a folder and a markdown report; no accounts or team features yet.
8. **Chat history.** How long chats are kept. Recommended: stored on the developer's machine, with a setting to delete them after 30 days, 90 days or never, and a prompt to summarise very long chats.
