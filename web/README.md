# Krevu web app

The frontend of **Krevu**, the local-first multi-agent software delivery platform: the sign-in page (M0) and the Workspace shell on a simulated run (M1), built on the Krevu particle design system: fine white particles lit from the lower left, one indigo element per scene, and text that always sits on solid surfaces.

The visual spec lives in `docs/reference/` (`krevu-particle-ui.html`, `krevu-particle-theme.html`, `krevu-mark.svg`, `krevu-favicon.svg`).

## Quick start

```bash
npm install
npm run dev        # http://localhost:5173
npm run build      # type-checks, then builds to dist/
npm run lint       # oxlint
npm run typecheck  # tsc --noEmit (app, node and test configs)
npm test           # unit tests (Vitest): run simulator, run view, shapes, grouping, fuzzy search
npm run e2e        # Playwright flows (uses your installed Chrome; builds and serves on :4180)
```

## M1: the Workspace on a simulated run

Everything runs on an in-memory mock backend (`src/api/mock`), saved to localStorage, behind the interfaces in `src/api/interfaces.ts`. Screens use only the interfaces (`useApi()`); M2 swaps in a real backend in `src/main.tsx`.

1. Sign in, then first-run setup: add a key (any text works in the mock), choose **Use demo project**, wait for **Docker is running.**
2. On the empty Workspace, click an example prompt. The plan appears with the gate pinned in the run panel.
3. **Approve plan** (or press A). Watch the build, one failing test, two heal attempts, then **Approve changes**.

Settings → Developer has the simulator switches: Docker down, No model key, Healing exhausted, Slow mode, Model API offline, and **Reset demo data** (five example chats covering Needs you, Done, Failed, a missing project folder and a long chat). A run takes about 40 s at normal speed; `localStorage['krevu.dev.speed']` scales every step (the e2e tests set it below 1).

Routes: `/login`, `/setup`, `/` (Workspace), `/chats` (a drawer over the pipeline), `/ide`, `/runs`, `/runs/:id`, `/crews`, `/vault`, `/sandbox`, `/settings`. Runs, Run detail, Crews, Vault and Sandbox are stubs in M1.

Mock sign-in: `dev@krevu.ai` / `secret123`. Any other credentials show the wrong-credentials state. Five failures in a row lock the form for 30 s. Going offline (DevTools → Network → Offline) shows the network-error state.

## The intro

On the first visit in a session, a 9 s story plays full-bleed, then docks into the empty region of the screen (the right column on desktop, a 38 vh band on mobile):

| t (s) | Beat | Caption |
|---|---|---|
| 0.0 | Drift | `// waiting` |
| 1.6 | Flow | `// one prompt, a whole crew` |
| 3.4 | Gather | `// the crew is working` |
| 4.6 | Handoff | `// your move` |
| 6.6 | Ring (the form fades in and becomes interactive) | `// krevu` |

Any key or click skips it. Tab skips it and focuses the email field. Returning visitors (`sessionStorage.krevuIntroSeen`) and anyone with *reduce motion* switched on go straight to the Ring with the form ready.

## Structure

```
src/
  particles/
    motifs.ts          Ring, Flow, Handoff, Heal generators (the only four shapes)
    sceneEngine.ts     intro story, states, physics, Canvas2D renderer
    Scene.tsx          React wrapper: full-bleed → docked, resize, budget
    surfaceShapes.ts   rim / icon / dot / spin generators (pixel space)
    surfaceEngine.ts   shared engine for every ParticleSurface
    ParticleSurface.tsx  <ParticleRim>, <ParticleIcon>, <StatusDot>, <ParticleLoader>
    loop.ts            one shared rAF loop, pointer, reduced-motion helpers
    motifs.test.ts     unit tests
  components/auth/     SignInForm, Field / PasswordField
  pages/Login.tsx      layout, intro gating, state → particles wiring
  features/            the app after sign-in (shell, setup, workspace, chats, IDE, settings)
  config.ts            counts, budgets, timings, auth constants
scripts/
  verify-krevu.mjs     acceptance checks + screenshots (puppeteer-core + Chrome)
  gen-favicon.mjs      regenerates public/favicon.svg
```

## Particle budget

`config.ts` caps live particles on screen at **6,000 on desktop** and **3,000 below 1024 px**. The scene asks for 4,500 (desktop) or 2,200 (mobile) particles and gives way to the rims, icons and dots so that the total never goes over the cap. With the current layout the scene keeps about 4,170 on desktop and about 1,700 on mobile.

## Brand tokens

Colours and fonts are Tailwind v4 `@theme` tokens in `src/index.css`. The default palette is cleared, so these are the only colours: `void ink graphite line bone mute dim signal pass caution fail`. Fonts are self-hosted from npm: Martian Mono (400/500) for headlines, labels and the wordmark, and Instrument Sans (400/500/600) for body text.

## Verifying

```bash
npm run build
npx vite preview --port 4173
node scripts/verify-krevu.mjs     # writes screenshots/ and screenshots/results.json
```
