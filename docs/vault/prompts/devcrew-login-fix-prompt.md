# Fix Prompt: devcrew-login (particle login page)

You are working on the existing project `devcrew-login` (React + TypeScript + Vite + Tailwind v4, custom WebGL particle engine). It builds and runs, and the hands formation renders, but several requirements are not met. Fix everything below, in order. **Do not rewrite the project.** Make targeted changes, keep the existing file structure, and keep every tunable number in `src/config.ts`.

After each numbered section, run `npm run build` and fix any errors before moving on.

---

## 1. Login form must be unreachable until the reveal (bug)

**Problem:** The auth panel is only faded with `opacity-0`, and it has `pointer-events-auto`. During the intro the invisible form can still be tabbed into and clicked.

**Fix (in `src/pages/Login.tsx`):**
- Until the timeline emits `reveal` (or the reduced-motion / short-intro path completes), the whole auth panel and the left hero text must be:
  - `inert` (set the attribute through a ref or `{...(showPanel ? {} : { inert: true })}` so TypeScript accepts it),
  - `aria-hidden="true"`,
  - `pointer-events-none`, and `visibility: hidden` after its fade-out transition.
- When `showPanel` becomes true: remove `inert` and `aria-hidden`, restore `pointer-events`, then focus the email input after the slide-in transition starts.
- The Skip button, `Esc`, and a click on the canvas must still work during the intro. Make sure no hidden input ever receives focus (verify by pressing Tab repeatedly during the intro: focus should only land on the Skip button).
- Reduced motion path: skip the intro, show the panel immediately, and still focus the email input.

**Acceptance:** during the intro, `document.activeElement` can never be an `<input>` or form `<button>`, and clicking where the form will appear does nothing.

---

## 2. Intro timing: total must finish by about 13 seconds (bug)

**Problem:** `PHASE_FORMATION_END` is 11.0 s, but three shapes at 1.6 + 1.2 + 1.0 = 3.8 s each take 11.4 s, starting at 5.0 s. The reveal currently fires at about 16.4 s.

**Fix (`src/config.ts` and `src/particles/timeline.ts`):**
- Derive timings from config instead of hard-coding two contradictory sets. Compute the formation window as `PHASE_FORMATION_END - PHASE_LIFE_END` and divide it across the shapes.
- With a 6 s window and 3 shapes, use about: morph-in 1.0 s, hold 0.6 s, dissolve 0.4 s per shape (2.0 s each), or keep the longer values and use only 2 shapes. Choose the first.
- Add a dev-time assertion in `timeline.ts` that logs a warning if `shapes * (in + hold + dissolve)` exceeds the formation window.
- The reveal must begin at no later than 11.5 s and the panel must be interactive by about 13 s on a first visit.
- Verify the short 2 s intro (repeat visit) still works.

---

## 3. Shape images: files, paths, and the missing cyborg

**Problems:**
- The shipped `public/shapes/` images are `.jpg`, but `SHAPE_PATHS` in `config.ts` may still point to `.png`. If so, the app silently falls back to procedural shapes.
- `figure-cyborg` (the third shape in the intro) has no image, so it falls back to a tiny `⚙` glyph.
- The final reveal shape (`landscape-duo`) is cropped and shifted by hand-tuned numbers.

**Fix:**
1. Make `SHAPE_PATHS` match the actual filenames. Better: try `.png`, `.webp`, then `.jpg` for each id, and use the first one that loads.
2. Add `figure-cyborg` (the Vitruvian cyborg line drawing). If the file is not present, **do not** render `⚙`. Fall back to a generated human-like silhouette made from simple shapes (head circle, torso, outstretched arms and legs), sampled as points. Add a `console.warn` naming the shape and the reason whenever any shape uses a fallback, so a missing or misnamed file is obvious.
3. For line-art images (cyborg), add an edge-detect option (Sobel on luminance) so the particles trace the lines instead of filling dark gaps. Make it a per-shape flag in a `SHAPE_OPTIONS` table in `config.ts`.
4. Move per-shape crop and offset values (`cropMaxY`, `shiftX`, scale) into `SHAPE_OPTIONS` in `config.ts`, with a short comment for each.
5. **Licensing note (add as a comment at the top of `public/shapes/README.md`):** the current images are reference material from third parties. Replace them with images you own or have licensed before any public release.

---

## 4. Shape sampling quality (from screenshot review)

**Problems seen in the running app (rising hands shape):**
- A vertical column of stray dots along the left edge, and some at the bottom/right edges. They come from the source image's own border and are being sampled as real particles.
- The shape is small (about a quarter of the screen width) and sits low, close to the Skip button.
- The hands look clumpy and thin compared with the source: large white squares with gaps, little texture.
- Everything is flat white with no depth or glow.

**Fix (`src/particles/shapes.ts`, `ParticleField.ts`, `shaders.ts`, `config.ts`):**
1. **Margins and noise:** when collecting candidate pixels, ignore a 4% margin on all four edges. Also drop isolated pixels (fewer than 2 bright neighbours within a 3 px radius) before sampling.
2. **Fit and placement:** scale each shape to fit about 75% of the viewport height (and no more than about 70% of the width), centered in the intended region (full screen during the intro, left 55% after the reveal on desktop). Keep at least 80 px clear above the Skip button. Preserve aspect ratio.
3. **Density:** raise the desktop particle count to 30,000 (keep 6,000 for mobile/low-end, and keep the frame-time probe that downgrades automatically). Lower `PARTICLE_SIZE_MAX` to 2.5 and `PARTICLE_SIZE_MIN` to 0.8 for round shapes. For square (dither) shapes keep the hard 1-pixel look but make each particle at most 2 to 3 px so the dither pattern stays readable.
4. **Sampling weights:** keep the brightness-weighted sampling, but cap the weight so the brightest pixels don't take every particle (clamp `lum^1.6` to a sensible maximum) and use stratified sampling (divide the image into a grid and sample per cell) so density is even instead of clumped.
5. **Glow and depth:** for round-style shapes, add a soft additive glow in the fragment shader (radial falloff, slightly larger point size at low alpha) and a small per-particle brightness variation (alpha 0.35 to 1.0). Square-style shapes stay crisp with no glow.
6. **Cursor interaction must still work on every shape** (repel radius, click shockwave) after these changes.

---

## 5. Dependencies and naming cleanup

- Remove `three` and `@types/three` from `package.json` (the engine uses raw WebGL and Three is never imported). Run `npm install` and confirm the bundle is unchanged or smaller.
- Check `package.json` versions (`typescript ~7.0.2`, `vite ^8`, `react ^19.3`) install cleanly on a fresh machine. If any do not resolve, pin to the latest versions that do.
- Rename "Register Workspace" to **"Create account"** everywhere: tab label, headings, aria-labels, README.
- Check that the login page has a `<title>` ("DevCrew AI – Sign in") and a favicon.

---

## 6. Auth behaviour

- The 5-attempt lockout is client-side only. Keep it as UX feedback, but add a code comment and a README note that the real backend must enforce its own rate limiting and account lockout.
- Confirm `authClient.ts` uses `credentials: 'include'` for requests and never reads or writes tokens in `localStorage` or `sessionStorage` (the only allowed storage use is the `devcrewIntroSeen` flag).
- Confirm the success path (particle implosion, then redirect) runs, and that a failed login scatters particles and shakes the form.
- Confirm there are no pre-filled credentials in any form state or in autofill attributes (`autoComplete` should be `email` / `current-password` / `new-password` as appropriate).

---

## 7. Verify for real, then report honestly

Run and report the results of **this run only**:

1. `npm run build` (must pass with no TypeScript errors) and `npm run lint` if configured.
2. Start `npm run dev` and, using Playwright or a headless browser, capture screenshots at **1920×1080** and **390×844** for each of these moments: 1 s (emergence), 4 s (life), each of the three formation shapes while held, the reveal formation, and the final login form (both Sign in and Create account tabs).
3. Programmatically check and report:
   - No input or form button is focusable before the reveal (Tab test).
   - The reveal fires at 11.5 s or earlier on a first visit, and in about 2 s on a repeat visit.
   - `prefers-reduced-motion` shows the form immediately.
   - Skip button, `Esc` and canvas click all jump to the reveal.
   - Average frame time over 10 seconds at 30k particles (report the number and the machine; if it is above 16.7 ms, state it plainly).
   - The Canvas 2D fallback works (force it by disabling WebGL) and the form is usable.
4. List which shape images were actually loaded and which fell back to procedural, by filename.

**Reporting rules:**
- Only include checks you actually ran in this session. Do not include unrelated test suites (vault, MCP, pytest) in this report.
- If something could not be tested or is still broken, say so in a "Known issues" section. Do not describe a feature as working unless you verified it.
- Save the report as `LOGIN-FIX-RESULT.md` with the screenshots in a `screenshots/` folder.

---

## Do not

- Replace the particle engine, switch frameworks, or add dependencies.
- Use a static image, video or CSS animation instead of the real particles.
- Store passwords or tokens in any browser storage.
- Hide a bug by lowering the particle count below the targets above without saying so in the report.
