# Task: Rebuild the login page as Krevu, using the particle design system

You are working in the existing `devcrew-login` project (React 19 + TypeScript + Vite + Tailwind v4, custom particle engine in `src/particles/*`, page in `src/pages/Login.tsx`, settings in `src/config.ts`, mock `authClient`). The product has been renamed from "DevCrew AI" to **Krevu**. Rebuild the login experience so it matches the Krevu brand and the particle design system described below.

Reference files (already copied into the project at `docs/reference/`; open and read them first, including their JavaScript, and match them closely):
- `docs/reference/krevu-particle-ui.html`: rims, icons, status dots, loader, hover and click behaviour, plus working shape generators you can port to TypeScript
- `docs/reference/krevu-particle-theme.html`: the motifs and the six behaviours (the Ring, Handoff and Flow generators are there; Dunes, Blueprint, Bricks and Vault were rejected, ignore them)
- `docs/reference/krevu-mark.svg` and `krevu-favicon.svg`: the logo and favicon

You can render these files with Playwright to look at them. Use them as the visual spec for every screenshot comparison.

Work in the order given. After each numbered step, run `npm run build` and `npm run lint` and fix anything before moving on.

---

## 0. Rules that override everything else

1. **Text is always solid.** No particles ever render behind or over text, the form, or any input. The form sits on a solid surface.
2. **State is always said in words** as well as shown by particles.
3. **One indigo element per scene.** Indigo marks where the human is needed (the approve particle, the focused field, the primary action).
4. **Never invent new shapes.** Use only the four motifs: Ring, Flow, Handoff, Heal. No text-shaped, helix, face, hand or robot shapes. Delete any code that produces them.
5. **Respect `prefers-reduced-motion`.** Show a still formation, no intro, form visible immediately.
6. **Performance budget:** at most 6,000 live particles on screen (3,000 on mobile), 60 fps on a mid laptop, and pause all canvases when the tab is hidden or the element is off screen.

---

## 1. Rename and brand tokens

Replace every user-facing "DevCrew" with **Krevu** (wordmark is lowercase `krevu` in the header and sidebar, "Krevu" in sentences).

- `<title>`: `Krevu – Sign in`
- Header label: `krevu`, set in Martian Mono 500, tracking `-0.04em`
- Footer: `© 2026 Krevu`
- `sessionStorage` key: rename `devcrewIntroSeen` to `krevuIntroSeen` (read the old key once and migrate it)
- Package name, README title and meta description updated
- Replace the favicon with the Ring (create `public/favicon.svg`: a dark rounded square with ~150 fine white dots in a ring, brightest lower left, and one indigo dot in the centre)

**Fonts** (self-host through npm, no Google Fonts request):
```
npm i @fontsource-variable/martian-mono @fontsource/instrument-sans
```
- Martian Mono: headlines, wordmark, labels, code, buttons' small caps labels. Weights 400 and 500 only. It is wide, so reduce headline size one step versus a normal font, and use tracking `-0.02em`.
- Instrument Sans: body and UI text, weights 400, 500, 600.
- CSS variables `--font-mono` and `--font-sans`, wired into Tailwind v4 `@theme`.

**Colour tokens** in `@theme` (dark first, these are the only colours allowed):
```
--color-void:   #050505   /* page */
--color-ink:    #0a0a0a   /* panels */
--color-graphite:#141414  /* inputs */
--color-line:   #262626
--color-bone:   #f5f5f5   /* text and particles */
--color-mute:   #9a9a9a
--color-dim:    #6f6f6f   /* placeholders must be at least this, never darker */
--color-signal: #818cf8   /* the one accent */
--color-pass:   #34d399
--color-caution:#fbbf24
--color-fail:   #f87171
```
Light theme (only if a theme toggle already exists): bg `#f5f5f5`, panel `#ffffff`, text `#0a0a0a`, accent `#4f46e5`, pass `#059669`, caution `#b45309`, fail `#dc2626`. Particles use the text colour.

---

## 2. Replace the particle engine with two small, reusable pieces

Delete the current shape set (text, helix, cyborg, hands, face, duo, ring fallback, border dots, etc.) and the 30k-particle desktop mode. Keep what is good (spring physics, cursor repel, `inert` gating, mock auth). Create:

### 2.1 `src/particles/Scene.tsx` — full-bleed intro and idle backdrop
A single canvas (WebGL if already working, otherwise Canvas2D with batched `Path2D` buckets by brightness) that plays the story below and then idles. Particle count: 4,500 desktop, 2,200 mobile.

**Particle look:** radius 0.6 to 1.3 CSS px, round, white at four alpha levels (0.28, 0.52, 0.76, 1.0) chosen by brightness. Light comes from the lower left: points nearer the lower left are brighter and denser. Add a faint larger halo (alpha 0.09) on the brightest bucket only.

**Physics (per frame, dt clamped to 33 ms):**
- spring toward target: `a = (target - pos) * k` with k ≈ 34 once a particle's formation delay has elapsed (delay 0 to 0.8 s random per particle, ramped by `m²` over 0.55 s)
- damping `exp(-d·dt)` with d ≈ 1.4 rising to 7.9 as the formation locks in
- low-amplitude curl-like noise while drifting (amp 0.22) and a tiny shimmer once formed (amp 0.05)
- **cursor repel:** radius ≈ 0.3 of the scene half-height, force `(1 - d/R)² × 70`. Particles must settle back within ~1 s. Never create a visible void bigger than the radius.
- on touch devices use the touch point the same way and do not block scrolling (`touch-action: pan-y`)

**The story (the whole intro is 9 s max, skippable with any key or click; returning visitors in the same session skip it):**

| t (s) | Beat | What the particles do | Words (Martian Mono, bottom-left, small) |
|---|---|---|---|
| 0.0–1.6 | **Drift** | 4,500 particles fade in from nothing and float sparsely, dim | `// waiting` |
| 1.6–3.4 | **Flow** | Streams enter from the left, converge to one point, fan out to the right (7 streams per side) | `// one prompt, a whole crew` |
| 3.4–4.6 | **Gather** | Particles swirl inward in a slow orbit and brighten | `// the crew is working` |
| 4.6–6.6 | **Handoff** | Two arcs reach across a gap; one indigo particle between them pulses and sends a ripple | `// your move` |
| 6.6–9.0 | **Ring** | The ring forms (see 2.3) and settles; then the form panel appears | `// krevu` |

After the intro the scene idles on the Ring: still, shimmering, reacting to the cursor. It sits in the empty region of the screen (right side on desktop, top band on mobile), never behind the form.

**Shape definitions** (normalised coordinates, y down, scale by `min(w,h)/2 × 0.9`):

- **Ring**: 1 indigo particle at the centre (`r 3.2 px`). All others on an annulus with radius `0.66 ± 0.065` (Gaussian), angle uniform; accept each candidate with probability `0.35 + 0.65·side` where `side = 0.5 + 0.5·cos(angle − 2.356)`; brightness `0.25 + 0.75·side`.
- **Handoff**: for each side `s = ±1`, quadratic Bézier from `(s·0.95, 0.5)` via `(s·0.45, −0.6)` to `(s·0.09, 0.02)`; sample `t = rand^0.85`; spread `0.075(1−t) + 0.012`; brightness `0.3 + 0.7·t^1.2`; 6 % stray dust. One indigo particle at `(0, 0.02)`.
- **Flow**: 7 streams per side. Left half Bézier `(−L, k·0.17) → (−0.35L, k·0.17) → (−0.25L, 0) → (0, 0)`, right half mirrored with `k·0.19`; spread `0.008 + 0.012·|x|/L`; brightest at the centre. 6 % of particles sit at the convergence point. One indigo particle at the centre.
- **Heal** (used only on the error state, 5.3): a disc (lit from the lower left) with a vertical crack; on a failed sign-in the particles in the crack scatter, then stream back in indigo and the disc closes.

**Colours:** white only, plus the one indigo element. Pass/caution/fail colours appear only in the form's status dot (see 3.3).

### 2.2 `src/particles/ParticleSurface.tsx` — the particle rim and marks
A small component that draws shapes on a canvas that overlaps its host box by 5 px on each side. Shapes (`shape` prop): `rim` (rounded-rect edge, radius from prop, spacing 3.3 px, lit from the lower left), `icon` (strokes sampled from polylines, 24-unit grid), `dot` (a 16 px disc of ~28 particles in a status colour), `spin` (110 particles orbiting a ring with a bright head, the loader).

Behaviour: particles spring to their targets (k 45, damping 7), a faint shimmer (±3 px/s²), cursor repel radius 64 px, `kick(strength)` for click bursts, `tint(color | null)` to recolour the whole shape (used for focus), `setMode('scatter' | 'form')`. Use one shared `requestAnimationFrame` loop for all surfaces and an `IntersectionObserver` so off-screen surfaces cost nothing. Canvases are `aria-hidden="true"`, `pointer-events: none`. Under reduced motion draw once and stop.

Fallback (no canvas / reduced motion): the host gets a `1px dotted var(--color-line)` border instead.

Export convenience wrappers: `<ParticleRim radius={14}>…solid content…</ParticleRim>`, `<ParticleIcon name="mail|lock|eye|eyeOff|github|google" />`, `<StatusDot tone="pass|caution|fail|signal" />`, `<ParticleLoader />`.

### 2.3 Performance and correctness checks for the engine
- No per-frame allocation of arrays or objects in the hot loop.
- Cap device pixel ratio at 2.
- Recompute targets on resize (debounced 150 ms) without restarting the story.
- Pause everything on `visibilitychange: hidden`.
- Unit-test the shape generators: each returns exactly the requested count, all finite numbers, brightness in [0,1], and exactly one indigo particle for Ring, Handoff and Flow.

---

## 3. The login page

### 3.1 Layout
- **Desktop (≥ 1024 px):** two columns. Left 480 px: the form panel on a solid `ink` surface with a particle rim. Right: the `Scene` fills the remaining area (no text over it except the small `// …` captions). The header (`krevu` wordmark with the Ring mark at 28 px) sits top-left, a help link top-right.
- **Tablet and mobile:** the Scene is a 38 vh band at the top (Ring only, 2,200 particles), the form panel below on solid `ink`. No horizontal scroll at 360 px. Respect `env(safe-area-inset-*)`.
- Fix the earlier empty mobile header: always show the mark and wordmark.

### 3.2 Form panel contents
Solid panel with `ParticleRim radius=20`. Inside, in this order:
1. Headline (Martian Mono 500, 24 px, tracking −0.02em): `Sign in to Krevu`
2. One-line subtext (Instrument Sans, `mute`): `Your crew is waiting.`
3. Email field, password field (with show/hide using `ParticleIcon eye/eyeOff`), "Remember me" checkbox, "Forgot password?" link
4. Primary button **Sign in** (solid bone background, ink text, with a particle rim); secondary buttons **Continue with GitHub** and **Continue with Google** (solid graphite, particle rim)
5. `Don't have an account? Create one`
6. Small print: Terms and Privacy links

**Fields:** label above in Martian Mono 11 px `mute` uppercase, input on solid `graphite`, wrapped in a `ParticleRim radius=10`. On focus: `rim.tint('signal')` plus a small `kick(60)`; on blur `tint(null)`. Placeholder colour `dim` (at least 4.5:1 contrast on graphite). Keep native `<input>` elements, `autocomplete` attributes (`username`, `current-password`), and visible `:focus-visible` outline (2 px signal, offset 3 px) in addition to the rim.

**Buttons:** click triggers `kick(130)` on the button rim. Disabled state dims the rim to 50 %.

### 3.3 States (words first, particles second)
| State | Words in the form | Particles |
|---|---|---|
| Idle | none | Scene idles on the Ring |
| Submitting | button label `Signing in…` + `ParticleLoader` inside the button | Scene switches to Gather (swirl, brighten) |
| Success | `Welcome back.` + `StatusDot pass` | Scene forms Handoff, indigo particle ripples, then route to the app after 900 ms |
| Wrong credentials | `Email or password is incorrect.` + `StatusDot fail` in a solid inline alert (role `alert`) | Panel rim scatters and re-forms (Heal); the Scene plays the Heal disc once |
| Network error | `Can't reach Krevu. Check your connection.` + `StatusDot caution` + Retry button | Panel rim scatters once |
| Too many attempts | `Too many attempts. Try again in 30 s.` countdown text | Rim stays dim during the countdown |

Never use colour alone: every state includes the words above.

### 3.4 Form gating (fix from the earlier review)
- The form must be **inert** (`inert` attribute and `aria-hidden`) until the intro reaches the Ring beat, then become interactive as it fades in (400 ms opacity, no layout jump).
- Skipping the intro (key, click, or returning visit) reveals the form immediately.
- Under reduced motion there is no intro: the Ring is drawn still and the form is visible and interactive at once.
- Fix the tab-order jump: the first Tab after the intro focuses the email field, not the browser chrome.

---

## 4. Quality bar (acceptance tests — all must pass)

1. `npm run build`, `npm run lint` and `tsc --noEmit` are clean. Zero console errors.
2. Search the repo for `DevCrew`, `devcrew` and `DEVCREW`: no user-facing occurrences remain.
3. Open at 1440×900: the intro plays the five beats in order in ≤ 9 s; the form is inert until the Ring beat; after that the page idles with the Ring on the right. Take screenshots at beats 1, 2, 4 and 5 and attach them.
4. Open at 390×844: no horizontal scroll, header visible, Scene band shows the Ring, form usable, particle count ≤ 3,000.
5. Move the cursor across the Ring: particles part around it and settle back within about a second. Nothing leaves a permanent hole.
6. Focus the email field: its rim turns indigo. Click **Sign in**: its rim bursts and re-forms.
7. Submit wrong credentials (mock): the alert reads `Email or password is incorrect.` with a red dot, the panel rim scatters and re-forms, the Heal disc plays in the Scene.
8. Enable "reduce motion" in the OS: no intro, Ring is still, form is immediately usable, rims are drawn once, no continuous animation.
9. Keyboard only: Tab order is logical, every control has a visible focus ring, Enter submits, Escape skips the intro.
10. Lighthouse accessibility ≥ 95. Text contrast ≥ 4.5:1 against its solid surface.
11. Performance: Chrome DevTools shows ≤ 16 ms per frame on the idle Ring on a mid laptop; CPU is near zero when the tab is hidden.
12. The Scene never draws behind the form panel or the header text.

---

## 5. Out of scope (do not do these)
- No new motifs, no robots, brains, circuit boards, padlocks, glowing eyes, photos or real faces.
- No particles behind text or inside inputs.
- No gradients, drop shadows or glassmorphism. The surfaces are flat and solid; edges are particles.
- No changes to the mock `authClient` contract.

## 6. Deliverable
A short summary listing: files created, files deleted, the final particle counts (desktop and mobile), the screenshots from step 4.3, and any acceptance test that could not be verified and why.
