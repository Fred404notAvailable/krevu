# Krevu: project memory for Claude Code

Krevu is a local-first, autonomous multi-agent software delivery platform. A solo developer describes an app, a crew of agents (LangGraph) plans and builds it in a Docker sandbox with a self-healing test loop, and the human approves at gates. This repo is the frontend: a React web app that runs on the developer's machine.

Read these before changing anything:
- `docs/reference/krevu-particle-ui.html` and `krevu-particle-theme.html` (visual spec, working particle generators)
- `docs/reference/krevu-ux-plan.md` (the UX plan: screens, flows, states, build order)
- `docs/reference/krevu-brand-guide.html` (the full brand guide: name, logo rules, palette, typography, voice)
- `docs/reference/krevu-mark.svg`, `krevu-lockup.svg`, `krevu-favicon.svg` (logo files; use these, never redraw the logo)

## Stack and commands
- React 19, TypeScript (strict), Vite, Tailwind v4, React Router, Zustand
- Editor: `@monaco-editor/react`
- Fonts: `@fontsource-variable/martian-mono`, `@fontsource/instrument-sans` (self-hosted, no Google Fonts)
- Commands: `npm run dev`, `npm run build`, `npm run lint`, `npm run test` (Vitest), `npm run e2e` (Playwright)
- Always run build, lint and tests before saying a task is done. Fix failures yourself.

## Brand
- Name: **Krevu** (UI wordmark lowercase `krevu`, sentences "Krevu"). Never write "DevCrew".
- Logo: the Ring, a ring of ~900 fine white particles lit from the lower left, with one indigo particle at the centre (the human who approves).
- Tone: calm, precise, plain words. No exclamation marks, no emoji, no marketing language in the UI.

## Design tokens (the only colours allowed)
```
void #050505   ink #0a0a0a   graphite #141414   line #262626
bone #f5f5f5   mute #9a9a9a  dim #6f6f6f
signal #818cf8 (the one accent; #4f46e5 in light theme)
pass #34d399   caution #fbbf24   fail #f87171
```
Fonts: Martian Mono (400, 500) for headlines, wordmark, labels, code, small caps labels; Instrument Sans (400, 500, 600) for UI text. Martian Mono is wide, so use one size step smaller than usual and tracking `-0.02em`.

## The particle rules (non-negotiable)
1. **Particles are the material, text stays solid. A rim marks importance, not structure.** A particle rim goes only on: the app window, the one card that needs the human right now (approval gate, hand-back, or run summary), the primary button, the focused input, the command palette, and drawers and dialogs. Panes, pane headers, secondary and ghost buttons, tabs, feed items, list rows and stat rows have no rim: separate them with space and tone (page `void`, pane `ink`, 12 px gap, 12 px radius, no border; pane headers get a 1 px `line` divider at 60 % opacity). At most 3 rimmed elements visible at once in the Workspace (window, one card, one button). Icons, charts, status dots, loaders and the pipeline are particles. Surfaces themselves are flat and solid. No shadows, gradients or glass.
2. **Never put particles behind or over text, code, inputs or numbers.**
3. **One indigo element per scene**, marking where the human is needed (the approval gate, the focused field, the primary action).
4. **State is always said in words** as well as shown by particles (Running, Needs you, Done, Failed, Healing).
5. **Motifs are only:** Ring, Flow, Handoff, Heal. No robots, brains, circuit boards, padlocks, faces, hands or stock imagery.
6. **Behaviours:** drift (idle), gather (working), form (done), approve (indigo pulse), scatter (failed), heal (fixed).
7. **Budget:** at most 6,000 live particles per screen (3,000 on mobile). One shared animation loop, canvases pause when off screen or when the tab is hidden, and `prefers-reduced-motion` shows still formations.
8. Dense working areas (editor, terminal, tables, feeds, lists) get no particles at all: no rim, no backdrop. Full scenes appear only in empty states, loading and the login backdrop. Rims always use the normal 3.3 px spacing; never thin them to fit the budget (there are too few rims for that to be needed).
9. Fallback without canvas or with reduced motion: a 1 px dotted `line` border.

Shared code lives in `src/particles/` (`Scene`, `ParticleSurface`, `ParticleRim`, `ParticleIcon`, `StatusDot`, `ParticleLoader`). Reuse it. Never create a second particle engine.

## Product rules (from the UX plan)
- One live Workspace is home. Rail items: Workspace, IDE, Chats, Runs, Crews, Vault, Sandbox, Settings.
- The human is one click from every decision: approval gates, failed tests and questions appear in place, never in a separate inbox.
- Show the mechanism: every agent step, tool call, diff and test result is visible.
- Fail in words, fix in view: the self-healing loop is shown, capped at 5 attempts, with a Stop button.
- Every screen defines its empty, loading, error and "needs you" states before it is called done.
- Keyboard first: Ctrl or Cmd + K opens the command palette from anywhere. Every control is reachable and has a visible focus ring.
- Local first: data stays on the machine. Never add analytics or network calls unless asked.

## Code conventions
- Feature folders: `src/features/<feature>/` with `components/`, `hooks/`, `store.ts`, `types.ts`. Shared UI in `src/components/`.
- All server data goes through `src/api/` behind interfaces, so mock and real backends are swappable. Run events use the `RunEvent` union in `src/api/events.ts`.
- No `any`. No default exports except pages. Small components, named props types.
- Accessibility: semantic HTML, labels on every control, roles and live regions for status (`role="status"`, `role="alert"`), contrast of text at least 4.5:1 on its solid surface. Particle canvases are `aria-hidden`.
- Tests: Vitest for logic and shape generators, Playwright for the main flows. Add or update tests with every feature.

## Working agreement
- Work in small steps. After each step run build, lint and tests, then continue.
- Prefer the simplest solution that meets the acceptance tests. Do not add features that were not asked for.
- If a decision is not covered here or in the UX plan, choose the simplest option, note it in `docs/decisions.md`, and continue. Ask only when a choice cannot be undone.
- Finish every task with a short summary: files changed, how to run it, what was tested, and anything not verified.
