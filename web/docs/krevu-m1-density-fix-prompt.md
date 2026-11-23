# M1 fix: make the Workspace calm and readable

The Workspace works, but it looks congested: every pane, card and button has a particle rim, all panes are open at the same weight in every run state, the pipeline graph uses a whole column, type is too large and too monospaced, and the terminal is loud. Fix the density without removing any feature. Read `CLAUDE.md` first.

Take "before" screenshots of the Workspace (run waiting at gate, building, tests failing, finished) at 1440×900 and 1920×1080 before changing anything.

After each numbered step run `npm run build`, `npm run lint` and `npm run test`.

---

## 1. Fewer rims (update `CLAUDE.md` rule 1 to match)
New rule: **a rim marks importance, not structure.**
- Keep a particle rim on: the app window, the one card that needs the human right now (approval gate, hand-back, or run summary), the primary button, the focused input, the command palette, and drawers.
- Remove rims from: the four Workspace panes, pane headers, secondary and ghost buttons, tabs, feed items, list rows, stat rows.
- Separate panes with **space and tone** instead: page background `void #050505`, pane surface `ink #0a0a0a`, 12 px gap between panes, 12 px radius, no border. Pane headers get a 1 px `line #262626` bottom divider at 60% opacity, nothing else.
- Secondary buttons: solid `graphite` background, no rim. Ghost buttons: text only, `mute` colour, `bone` on hover.
- At most **3 rimmed elements visible at once** in the Workspace (window + one card + one button). Add a dev-only assertion that warns in the console if more than 4 `ParticleRim`s are mounted on `/`.

## 2. Type scale and fonts
- UI and body text: **Instrument Sans**. Martian Mono only for: the wordmark, pane labels (11 px uppercase, tracking 0.06em, `dim`), code, file paths, terminal, numbers and timestamps.
- Sizes (px / line-height): pane label 11/16, meta and timestamps 12/16, body and feed 13/20, default UI 14/20, card title 15/22, page or chat title 16/24. Nothing in the Workspace is larger than 16 px except the empty-state headline.
- Monaco: 13 px, line-height 20. Terminal: 12.5 px, line-height 19.
- Text colours: primary `bone`, secondary `mute`, tertiary `dim`. Use `bone` only for what the user must read first in each pane.

## 3. Spacing
- 8 px grid. Pane padding 16 px (20 px at ≥ 1600 px wide). Gap between panes 12 px. Pane header height 40 px. Feed items 12 px apart, list rows 36 px tall, buttons 32 px tall (28 px for compact).
- Window padding 12 px. No element touches a pane edge.

## 4. Pipeline: strip by default, graph on demand
- Replace the pipeline column with a **horizontal step strip** (44 px tall) across the top of the centre area: Architect → API dev · DB dev · Auth dev (grouped as "Build · 3") → Tests → Review. Each step is a 14 px `StatusDot`-sized particle cluster plus a 12 px label and a status word. The running step shows its current action in words to the right of the strip ("Auth dev is writing src/auth.ts").
- Clicking the strip (or pressing `G`) expands the full particle graph as an overlay panel (max 420 px tall) with the existing behaviour (click a node to open its file, logs and tool calls). Escape closes it.
- When the run is finished the strip collapses to one line: `6 of 6 steps done · 34 s`.
- The left pipeline column is removed. The freed width goes to the centre pane.

## 5. Layout follows the run state
Implement a `layoutForState(runState)` function and animate pane size changes over 200 ms (no animation under reduced motion). The user can still resize or toggle anything, and a manual change wins until the state changes.

| Run state | Centre | Terminal | Run panel (right, 360 px) |
| --- | --- | --- | --- |
| Empty | Prompt box and examples, Ring scene | hidden | hidden |
| Waiting for approval | **Plan** tab | collapsed bar | **Gate card** pinned, feed below |
| Building | Editor (follows the file being written) | collapsed bar | Feed (live) |
| Tests failing / healing | Diff of the proposed patch | **open**, Tests tab, 40% height | Heal status card, feed |
| Hand-back | Diff | open | **Hand-back card** |
| Finished | **Diff** tab | collapsed bar | **Summary card**, then feed collapsed |

## 6. Terminal: quiet by default
- Collapsed state is a 32 px status bar: `StatusDot` + words (`5 of 5 tests passing`, `Running tests…`, `1 failed · healing, attempt 2 of 5`) and an expand chevron. Shortcut: Ctrl or Cmd + J.
- When open: log text in `mute`. Only the failing test name and the error's first line are `fail` colour; stack frames are `dim`. Prefixes like `[Tests]` are `dim`. Successful lines use `bone` for the summary line only.
- Lines from superseded attempts are folded: `Attempt 1 of 5 failed (show)`.

## 7. Activity feed: grouped
- Group consecutive items by agent: `Architect · 4 steps · 07:10 PM` with the latest action as one line. Click to expand the tool calls. The running agent's group is expanded, finished ones are collapsed.
- User messages stay as bubbles on `graphite`. System lines ("Run started.") are `dim`, 12 px, centred, no bubble.
- Tool names (`read_file`, `search`) are 11 px mono chips in `dim`, shown only when a group is expanded.

## 8. Cards and top bar
- Summary card: a 2×2 grid of stats (Files changed, Tests passing, Cost, Time) with 12 px labels in `dim` and 15 px mono values. One primary button (**Open diff**), with Export and New run as ghost buttons.
- Top bar: 48 px tall. Left: project switcher and chat title. Right: status chip, cost, and a single search field with the Ctrl K hint. Remove any duplicate status text elsewhere (the "Done" label under every pipeline node is replaced by the strip's status words).
- Prompt box: one line tall until focused (grows to 6 lines), hint text 12 px `dim`, one send button.

## 9. Rail
- Below 1500 px window width the rail defaults to **icons only** (56 px) with tooltips. At ≥ 1500 px it shows labels (200 px). The user's manual choice is remembered and wins.
- Active item: a subtle `graphite` background, no rim.

---

## Acceptance checks
1. At 1440×900 with a finished run: the summary card and the diff are the two things the eye lands on; the terminal is a single bar; the pipeline is one line; at most 3 rims are visible.
2. At each run state the layout matches the table in step 5, and manual resizing still works.
3. No Workspace text is larger than 16 px. Martian Mono appears only where step 2 allows it.
4. Every pane has at least 16 px padding and 12 px gaps. Nothing touches an edge.
5. Tests failing: the terminal opens by itself, and only the failing test name and first error line are red.
6. All M1 acceptance tests still pass (update selectors where the pipeline moved). Keyboard access, reduced motion and the particle budget are unchanged or better.
7. Live particle count on `/` during a run is lower than before the change. Report both numbers.

## 10. Where to make the changes (from reading the repo)
- `src/components/Pane.tsx`: every pane is a `ParticleRim radius={14}` with an `h-10 border-b border-line` header at `px-3`. Remove the rim and the bottom border here and the four panes calm down at once. Pane gap and padding live in `SplitLayout.tsx` (`avail = width - 16`, handles `w-2`/`h-2`).
- `src/features/workspace/RunPanel.tsx`: the `Card` (line ~22) is another `ParticleRim` with `bg-graphite p-3.5`. Keep its rim only for the gate, hand-back and summary cards; every other card becomes a plain `bg-graphite` block. The feed list (line ~166) is flat; group it as in step 7.
- `src/features/workspace/layout.ts`: `DEFAULT_LAYOUT = { pipeline: 248, run: 360, editor: 0.58 }` and `MIN`. These change with step 4 (no pipeline column) and step 5 (layout per run state). Keep the per-project `localStorage` key, but add the run state to it so manual sizes are remembered per state.
- `src/features/workspace/PipelinePane.tsx`: `NODE = 40`, `LABEL_H = 34`, four rows. Reuse its `layout()` and cluster rendering for the expanded overlay in step 4; build the strip as a new small component.
- `src/features/workspace/TerminalPane.tsx`: stderr is always `text-fail`, nothing is ever dimmed. Add a `superseded` flag to log lines in the run view (set when `tests.passed` arrives) and fold superseded attempts.
- `src/index.css`: tokens are right. Add the two text colours as utilities if missing; do not add colours.
- `docs/decisions.md` records "Rim thinning": the old screen needed more than 6,000 rim particles, so every rim was spaced wider and the edges look broken and busy. After step 1 there are only a few rims, so remove the thinning factor and use the normal spacing. Record that in `docs/decisions.md`.
- `ParticleRim` has no way to render a rim at lower strength. If any rim must be softer (for example the window), add an optional `intensity` prop to the existing `ParticleSurface` and pass it to `surfaceEngine.ts` as an alpha multiplier. Do not write a second engine.
- Update `CLAUDE.md` rule 1 and rule 8 to the new rim rule from step 1, so future work keeps it.

## 11. Two bugs visible in the last screenshot
- The project is named `jiopipjpj[`. `OpenFolderDialog.tsx` accepts any text. Require a path-like value (drive letter, leading `/` or `~`), use the last path segment as the project name, show the full path as secondary text, and keep "Use demo project" as the default button. Add a test.
- "Done" shows in the top bar chip, in a row at the top of the pipeline pane and under every node. Show it once in the top bar and in the summary card.

## Deliverable
Before and after screenshots for the four run states at 1440×900 and 1920×1080, the particle counts before and after, the test results, and a list of any spec decisions you made.
