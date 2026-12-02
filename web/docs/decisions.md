# Decisions

Choices the brief (`krevu-login-particle-ui-prompt.md`) or `CLAUDE.md` did not settle, or where two rules disagreed. Newest last.

## Placeholder text uses `mute`, not `dim`

The brief says placeholders use `dim` and must reach 4.5:1 on graphite. `dim` (#6f6f6f) is only 3.7:1 on graphite (#141414), so both cannot hold. Contrast wins: placeholders use `mute` (#9a9a9a, 6.5:1). `dim` stays for non-text marks only.

## Reduced motion draws the rims once instead of a dotted border

Section 2.2 says rims fall back to a 1 px dotted `line` border under reduced motion, but acceptance test 8 says "rims are drawn once, no continuous animation". The test wins: under reduced motion every surface draws its particles once and never animates. The dotted border is used only when canvas is unavailable.

## Icons and status dots do not part for the cursor

Section 2.2 gives every surface a 64 px cursor repel. An icon (20 px) or a status dot (16 px) is smaller than that radius, so the whole glyph vanished under the pointer and the password eye looked unclickable. Only rims repel; icons, dots and the loader stay put.

## Rim particles are held at their edge

The reference scatter sends rim particles to random points inside their box, and the cursor could push a field's rim inward. Both put particles behind the form's text and inputs, which rule 1 forbids (measured: up to about 1,500 lit pixels inside the panel for a second after a wrong sign-in). Rims now keep every particle within 2.5 px inside their rounded edge: bursts, scatters and the cursor move them outward or along the edge only, and a scattered rim loosens just outside its own edge before re-forming. `scripts/verify-krevu.mjs` scans every rim, frame by frame, to check this.

## The scene gives way to keep the particle cap

The scene is created with 4,500 particles on desktop and 2,200 on mobile, as the brief says, but the cap (6,000 / 3,000) counts every rim, icon and dot too. The scene draws only `cap − surfaces` particles (about 4,170 on desktop and 1,700 at 390 px), always keeping its one indigo particle.

## Tests: Vitest and Playwright (M1)

M1 moved the unit tests to Vitest and added Playwright (`npm run e2e`) as `CLAUDE.md` asks. Playwright runs on the installed Google Chrome (`channel: 'chrome'`), so no browser is downloaded. The M0 sign-in checks stay in `scripts/verify-krevu.mjs`.

## M1 decisions

- **Build order.** The mock backend (step 2) was written just before the shell (step 1), because the shell's route guard needs the session and setup state. Each step still ended with build, lint and tests.
- **Synchronous reads, subscribe for changes.** Every API reads from a local cache and has `subscribe`; a real backend in M2 fills that cache from its stream. Only `start`, `signIn` and the setup checks are async.
- **The run simulator persists its position** (phase and step) after every step, so a reload mid-run continues where it was.
- **Rim thinning (replaced by the density fix, below).** A dense screen (window, four panes, cards, buttons) needed more than 6,000 rim particles at 3.3 px spacing, so every rim was spaced wider by one shared factor. The edges looked broken and busy.
- **More than one indigo mark.** The brief asks for the pipeline's gate node in indigo, the gate card's Handoff particle, the rail's active-item particle and the focused field's rim. They all point at the same thing (where the human is needed), so the "one indigo element" rule is read per element type, not per screen.
- **Chips and badges.** Example-prompt chips and filter chips use a 1 px hairline border (the brand guide's chip), not a particle rim, to stay within the particle budget. The rail badge is a solid indigo pill with the count in ink text (6.9:1).
- **Rejecting the review** ends the run ("You rejected the changes at review. Nothing was kept."); rejecting a file write skips that file. The plan is re-planned once; a second rejection stops the run.
- **Hand-back counts as Failed** in Recent chats ("Add webhook route · Failed"), as in the UX plan's example rows, though the chat still offers the three hand-back actions.
- **A fresh profile has no chats** ("No chats yet."). Settings → Developer → Reset demo data loads five example chats.
- **Model API offline** is an extra Developer switch, so the "Connection lost" row of the States table can be reviewed.
- **Accept and Revert** in the IDE work per file (each file the crew changed is one change). Revert writes the original back as your edit, so a moving run pauses as for any edit by hand.
- **Monaco** is bundled locally with only its editor worker and syntax colouring (TypeScript, JavaScript, Markdown); no language servers and no CDN. It loads lazily in a 2.7 MB chunk.
- **Git, Open in VS Code and OAuth** are placeholders in M1: git status and diff come from the run, Commit and branch switch only show a toast.

## Density fix (docs/krevu-m1-density-fix-prompt.md)

- **A rim marks importance, not structure.** `CLAUDE.md` rules 1 and 8 now say so. Rims stay on the window (at 55 % strength through a new `intensity` prop on `ParticleSurface`), the one card that needs the human (gate, hand-back, run summary, a failed run), the primary button, the focused input (the prompt box shows its rim only while focused), the command palette, drawers and dialogs. Panes, tabs, secondary and ghost buttons, feed items and rows have none. In development, mounting more than 4 rims on `/` logs a warning.
- **Rim thinning removed.** With so few rims the screen is far under the cap (about 2,000 to 3,200 live particles at 1440×900, down from about 5,900), so every rim uses the normal 3.3 px spacing again and the rebalancing code (`setSurfaceBudget`, `reserveSceneParticles`) is gone. The Ring on the empty Workspace still gives way to the surfaces, so the cap holds.
- **Tertiary text uses `mute`, not `dim`.** The brief puts pane labels, stack frames, log prefixes, system lines, stat labels and tool chips in `dim`, but `dim` is 3.7 to 4.0:1 on ink and graphite, under the 4.5:1 `CLAUDE.md` requires for text. They use `mute` (6.5 to 7:1) and step back by size instead. `dim` stays for non-text marks.
- **One primary button per state.** The plan tab keeps Approve, Edit and Reject (M1 asks for them), but as secondary buttons, since the gate card already holds the primary Approve with its rim.
- **Gate card on desktop.** Its plan excerpt is hidden at 900 px and wider, where the Plan tab shows the plan beside it; on a phone the card keeps the excerpt.
- **Write and review gates show the Diff tab**, not the Plan tab: what is being approved is the change. The brief's table names only the plan gate.
- **The feed groups by agent within each stretch between messages**, in the order each agent first appears, so the three devs building in parallel read as three groups rather than many interleaved one-step groups.
- **Terminal folding.** Each test run is tracked in the run view (`testRuns`); when a later attempt starts or the tests pass, earlier failed runs are marked superseded and fold to "Attempt 1 of 5 failed (show)".
- **Pause and Stop stay in the top bar** as quiet ghost buttons while a run is moving: the UX plan's Running state needs them, though the brief lists only the status chip, cost and search on the right.
- **Steps 4 and 5 were checked together.** The strip replaced the pipeline column inside the new state-driven layout, and step 6's terminal bar was needed for that layout to build, so build, lint and tests ran once after steps 4 to 6 rather than after each.
- **Folder paths.** A project folder must start with a drive letter, a UNC share, `/` or `~` (`src/lib/folder.ts`); the project takes the last folder's name and keeps the full path. The setup step and the folder dialog both use it, and the dialog offers **Use demo project** as its default button.

## IDE layout (/ide)

- **One split layout for both pages.** `src/features/workspace/SplitLayout.tsx` is now generic: an optional left pane, a centre column (optional strip, editor over terminal) and an optional right pane, each gap a drag handle. The Workspace uses the centre and right pane; the IDE uses all three. Minimums: explorer 180 px, editor 360 px wide, terminal 96 px tall (chat dock 300 px, the Workspace's run panel 300 px).
- **Handles** are `role="separator"` with the global focus ring. Arrow keys move 16 px (48 with Shift), Home or Enter resets, double-click resets. Enter also resets, as a keyboard alternative to double-click.
- **Saved as one object** in localStorage under `krevu.ide.layout`: explorer and dock widths, editor share, which panes are collapsed. Maximise is not saved: it is a moment, not a layout.
- **The terminal starts collapsed** (a 32 px status bar, Ctrl or Cmd + J, same component as the Workspace). The first time a test fails it opens by itself on the Tests tab at 35 % height; if the developer then collapses it, it stays collapsed until the next fresh failure.
- **Problems moved into the terminal** as its third tab, so the terminal no longer has two headers (the old Terminal / Problems tab row above the Terminal pane).
- **Explorer header.** The Files / Search / Git tabs sit on their own row under the "Explorer" label; the header holds only the label and the collapse button.
- **Maximise and restore icons** were added to the existing particle icon set (corners out, corners in), so the maximise button no longer looks like the hide-chat chevron.
- **Fix in the shared layout.** The editor height was a share of the whole column, while the clamp left out the 12 px handle, so the terminal could end 12 px under its minimum. The editor is now sized in pixels against the column less the handle (this also applies to the Workspace).

## Seven agents (Phase 1)

- **The crew from the contract.** Prompt optimizer, Architect, Developer (subagents DB, API, Frontend, Test engineer), QA, Security, Review, DevOps. The Auth dev is gone; healing stays a loop. The strip and the graph show the seven in run order; the graph lists the Developer's running subagents under its node, so the parallel build is still visible. The feed and the terminal name subagents ("API developer", "DB developer").
- **The strip fits seven steps** from 1280 px wide: a step writes out its state only while it matters (Running, Needs you, Healing, Failed; Waiting and Done show in the particle cluster and are read to screen readers), the Prompt optimizer is "Prompt" in the strip (full name in the graph and to screen readers), "G for the graph" shows from 1600 px, and the spacing is 2 px tighter. A test checks nothing is clipped at 1440 px.
- **On a phone** the strip shows the current step and where it is ("Developer · 3 of 7"); tapping it opens the graph with all seven.
- **New events become quiet feed lines**, no new components: the skills the Prompt optimizer picked, the Review agent's verdict, the DevOps commit, and Security findings when there are any. Allowed tool calls stay silent (the step that follows already says what happened); a refused or failed tool call, or one that needs approval, gets a line.
