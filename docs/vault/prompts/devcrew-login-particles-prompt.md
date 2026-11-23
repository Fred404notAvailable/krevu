# Build Prompt: DevCrew AI Animated Particle Login Page

## 0. Role and goal

You are a senior creative frontend engineer. Build the **login / register experience** for **DevCrew AI** (an autonomous multi-agent software delivery platform). The page opens as a black screen where **white particles** appear, drift, and rearrange into a series of images (hands, a face, a human figure). The particles react to the cursor. Only after the particle intro finishes does the **login UI** appear. The particles stay alive behind and beside the form.

This replaces the current static login screen (centered card with a pre-filled `admin@devcrew.ai` / `••••••••`). Remove any pre-filled credentials.

---

## 1. Visual references (what each image tells you)

| Ref | What it shows | What to take from it |
|---|---|---|
| **Ref 1** (Acquire) | A white particle landscape with two figures reaching toward each other, a monospace headline whose first words are dim grey and the key word is bright white, a white pill button, tiny uppercase mono footer labels | The **particle density and glow**, the **grey-to-white headline treatment**, the **monospace typography**, the **single white CTA on pure black** |
| **Ref 2** | Cyborg / Vitruvian Man line drawing on a faint grid, half human, half machine | The **human + machine theme** (fits "AI crew"). Use as a morph target, or as inspiration for a thin grid overlay |
| **Ref 3** | Coarse dithered pixel-grid side profile of a face | The **square-dot, dither look**. Particles can render as square pixels on a grid in this state |
| **Ref 4** | Halftone dot hands (one reaching in from the top, one open below) with a pale cyan glow | The **halftone round-dot look** and a **single cool accent tint** (pale cyan, `#cfeff7`) used sparingly |
| **Ref 5** | Dithered cluster of hands reaching upward | A **second hands formation** and a coarse-dither render style |
| **Ref 6** (OnlyPipe) | Split-screen register page: left visual panel with a 3-step list, right form with Google / GitHub buttons, an "Or" divider, first/last name, email, password with eye toggle and hint, white "Sign Up" button, "Already have an account? Log in" | The **layout, form hierarchy, input styling (dark filled inputs, rounded 10-12px), and the stepper idea** |

Use these only as **style and composition references**. Do not hotlink or ship the reference images. For the morph shapes, use images you own or have licensed, or the procedural fallbacks in section 4.3.

---

## 2. Tech stack

- **Framework:** match the existing app. If there is none, use **React 18 + Vite + TypeScript + Tailwind CSS**.
- **Particle rendering:** **WebGL** (Three.js `Points` with a custom `ShaderMaterial`, or `regl`) for 20k+ particles. Provide a **Canvas 2D fallback** (about 6k particles) if WebGL is unavailable.
- **Animation of UI:** CSS transitions or Framer Motion. Keep particle physics in one `requestAnimationFrame` loop, outside React state.
- **No heavy dependencies** beyond the renderer and (optionally) Framer Motion and a simple noise function (simplex or curl noise, inline it).
- Particles must live in a self-contained module (`ParticleField`) with a small API: `start()`, `morphTo(shapeId, opts)`, `scatter()`, `setPointer(x, y)`, `setMode(mode)`, `destroy()`.

---

## 3. Experience timeline (the most important part)

The login form **must not be visible or focusable** until phase 4 completes. Total intro is about 12 to 14 seconds, with a **Skip** control.

| Phase | Time | What happens |
|---|---|---|
| **1. Emergence** | 0.0 to 2.5 s | Pure black. A few dozen white specks fade in like stars, then thousands more appear in a loose cloud. No text, no UI. Particles drift on a slow curl-noise flow field |
| **2. Life** | 2.5 to 5.0 s | The cloud breathes and swirls as a flowing wave or dune landscape (like Ref 1's terrain). Particle size and brightness vary with depth so it reads as 3D. The cursor already pushes particles away here |
| **3. Formation** | 5.0 to 11.0 s | Particles **rearrange** into 3 shapes in sequence. Each: about 1.6 s morph in, about 1.2 s hold, about 1.0 s dissolve (see 4.2). Suggested order: (a) reaching hands (Ref 4/5), (b) human face profile (Ref 3), (c) human/machine figure (Ref 2) |
| **4. Reveal** | 11.0 to 13.0 s | Particles dissolve and **regroup into a final composition**: the two reaching figures on a particle landscape (Ref 1), or a wide wave. The canvas shifts to the left half of the screen (or dims behind) and the **login panel fades and slides in** from the right (400 to 600 ms, ease-out). Then the headline and form fields stagger in (60 ms apart). Focus moves to the email input |
| **5. Idle** | after | The left side keeps cycling through the shapes every 8 to 10 s (slow, subtle), reacts to the cursor, and never blocks form interaction |

**Skip behavior:** a small "Skip intro" text button appears at the bottom after 1 s. Pressing it, pressing `Esc`, or clicking jumps straight to phase 4. Store `sessionStorage.devcrewIntroSeen = "1"` so the full intro plays once per session; later visits play a short 2 s version.

**Reduced motion:** if `prefers-reduced-motion: reduce`, skip phases 1 to 3, show a static particle image on the left, and show the form immediately. No cursor reaction, no cycling.

---

## 4. Particle system specification

### 4.1 Particles
- Count: **18,000 to 30,000** on desktop, **6,000 to 10,000** on mobile or low-end devices. Pick automatically from `devicePixelRatio`, `hardwareConcurrency`, and a 1-second frame-time probe (reduce the count if the average frame time exceeds 20 ms).
- Each particle has: current position (x, y, z), velocity, target position, size, base brightness, random seed.
- Color: **white** (`#ffffff`) with per-particle alpha from 0.25 to 1.0. Additive blending for a soft glow. Optional rare cyan tint (`#cfeff7`) on about 5% of particles in the hands formations (Ref 4).
- Background: `#050505`, with a very subtle noise or vignette.

### 4.2 Morph physics
- Use a **spring toward target** plus **curl-noise turbulence** that is strong during transitions and near zero while holding a shape.
- Per frame: `vel += (target - pos) * stiffness; vel += noise * turbulence; vel *= damping; pos += vel`. Suggested stiffness 0.02 to 0.06, damping 0.86 to 0.92.
- **Stagger** the transition: delay each particle by a small random or radial amount (0 to 600 ms) so the shape forms like a wave, not all at once.
- On dissolve, give particles a brief outward impulse and noise, then retarget to the next shape.
- Handle **count mismatch** between shapes: if a shape has fewer sample points than particles, assign extra particles to random points on that shape with small jitter, or park them in the ambient cloud at low alpha.

### 4.3 Shape sources (target points)
Convert each image into target points at load time:

1. Draw the image to an offscreen canvas (max 600 px wide).
2. Read pixels, keep those with luminance above a threshold (about 0.35). Optionally weight by brightness so bright areas get more points.
3. Randomly sample up to N points, normalize to the viewport, add small z-depth from brightness.
4. Cache the result in a `Float32Array` per shape.

Shape registry (put assets in `/public/shapes/`, white subject on black background, PNG or WebP):

| id | Source | Render style |
|---|---|---|
| `hands-reach` | hands reaching toward each other (Ref 4) | round halftone dots, pale cyan hint |
| `hands-rise` | cluster of hands rising (Ref 5) | square dithered pixels |
| `face-profile` | side profile face (Ref 3) | square dithered pixels on a grid |
| `figure-cyborg` | human/machine figure (Ref 2) | fine particles plus faint thin grid overlay |
| `landscape-duo` | two figures on a particle terrain (Ref 1) | soft round glow, depth-varied sizes |
| `wave` | procedural flow-field landscape | soft round glow |

**Procedural fallbacks** (used if an image fails to load or no assets are supplied): generate points from text (`DevCrew AI` in a bold font), a ring, a double helix, and the `wave`. The page must still work with zero image assets.

### 4.4 Render styles
Support two particle looks, switchable per shape through a uniform:
- **Round soft** (`gl_PointCoord` radial falloff) for smooth glowing states.
- **Square pixel** (hard edge, snapped to a grid) for the dither states (Ref 3 and Ref 5). Snap target positions to a grid of about 6 to 8 px when in this style so it looks like the reference.

Animate between styles during the morph (soft to square) for a nice effect.

### 4.5 Cursor interaction
- Track the pointer (and touch) in normalized canvas space, smoothed with lerp (0.15).
- **Repel** particles within a radius of about 120 px: push them away with a falloff, then let the spring pull them back. Strength is stronger in phases 1, 2 and 5, weaker during a hold in phase 3 so the shape stays readable.
- **Click or press:** emit a short shockwave (radial impulse, about 400 ms).
- **Hover on the CTA button:** particles near the form edge gently gather toward it, a very subtle attraction (optional).
- When the pointer is idle for 3 s, gently ease the influence to zero.
- On touch devices, use touch position, and fall back to a slow auto-drifting virtual pointer.

### 4.6 Performance requirements
- 60 fps on a mid-range laptop. Update positions on the **GPU** (a ping-pong texture or a vertex-shader spring) if using Three.js, or in typed arrays on the CPU for the Canvas 2D fallback.
- Cap `devicePixelRatio` at 2. Pause the loop when the tab is hidden (`visibilitychange`) or the canvas is off-screen.
- Handle resize: recompute the shape layout and debounce 150 ms.
- No layout thrash, no per-frame allocations.

---

## 5. Login UI

### 5.1 Layout (desktop)
Split screen, like Ref 6:
- **Left (about 55%):** the live particle canvas with a short headline in the bottom-left, set in monospace using the **grey-to-white treatment from Ref 1** (for example: "Ship software with a crew that" in grey `#6b6b6b` and **"never sleeps"** in white). Below it, a small 3-step list (optional): `1 Sign in`, `2 Pick your agent squad`, `3 Launch workspace`.
- **Right (about 45%):** the auth panel on `#0a0a0a`, content max-width 400 px, vertically centered.
- The particle canvas actually spans the **full screen** underneath, and the right panel is a solid surface above it, so the particles can sweep across during transitions.

**Mobile (under 768 px):** the canvas becomes a 35vh header band, the form stacks below, and the particle count drops.

### 5.2 Tabs
Two tabs at the top of the panel: **Sign in** and **Create account** (rename "Register Workspace"). Switching tabs must not reload the canvas. Trigger a brief particle ripple on tab change.

### 5.3 Sign in form
- Title: **Welcome back**. Subtitle: *Sign in to your DevCrew workspace.*
- **Continue with Google** and **Continue with GitHub** buttons (two columns, outline style), then an "Or" divider.
- **Email** input (autocomplete `email`, `type="email"`), placeholder `you@company.com`.
- **Password** input with **show/hide eye toggle** (autocomplete `current-password`).
- Row: **Remember me** checkbox, **Forgot password?** link.
- Primary button: **Sign in** (white background, black text, full width, 44 px tall, pill or 10 px radius). Loading state shows a spinner and disables the button.
- Below: "Don't have an account? **Create account**".
- **Local mode:** a secondary text button, **Continue in local mode**, for single-user use without an account (DevCrew is local-first). Show a one-line note: "Your data stays on this machine."

### 5.4 Create account form
- Fields: **First name**, **Last name** (two columns), **Email**, **Password**, and an optional **Workspace name**.
- Password helper text: "Must be at least 8 characters." Add a **strength meter** (4 segments) and a live checklist (length, number, symbol).
- **Confirm password** is optional, but if included, validate a match.
- Checkbox: "I agree to the Terms and Privacy Policy" (required).
- Button: **Create account**. Below: "Already have an account? **Sign in**".

### 5.5 Validation and states
- Validate on blur and on submit, with inline messages under the field in a muted red (`#f87171`). Never use color alone, include an icon or text.
- Server error banner above the form: "Incorrect email or password." On error, shake the form (200 ms) and trigger a brief particle scatter.
- Disable the submit button while loading, and prevent double submits.
- **Success:** particles implode toward the center, flash, then route to `/app` (about 700 ms).
- Handle network failure with a retryable message and a state for "Server unreachable. Is the DevCrew backend running?".
- Rate-limit feedback: after 5 failed attempts show "Too many attempts. Try again in 60 s." with a countdown.

### 5.6 Auth integration (frontend contract)
- `POST /api/auth/login` `{ email, password, remember }` returns `200` with the session set as an **httpOnly, SameSite=Lax cookie** (no tokens in `localStorage`), or `401`.
- `POST /api/auth/register` `{ firstName, lastName, email, password, workspace? }`.
- `GET /api/auth/oauth/google` and `/github` redirect flows.
- `POST /api/auth/local` creates or opens the local single-user profile.
- Put all calls behind an `authClient.ts` module so the backend can be swapped. Mock it with a 800 ms delay and a fake user until the backend exists (clearly marked `// MOCK`).
- Never log passwords. Never store them client side.

---

## 6. Typography and style tokens

| Token | Value |
|---|---|
| Background | `#050505` |
| Panel surface | `#0a0a0a` |
| Input fill | `#141414`, border `#232323`, focus ring `#818cf8` (2 px) |
| Text primary | `#f5f5f5` |
| Text muted | `#8a8a8a` |
| Headline dim | `#6b6b6b` |
| Particle | `#ffffff`, accent `#cfeff7` |
| Danger | `#f87171` |
| Primary button | bg `#ffffff`, text `#0a0a0a`, hover `#e8e8e8` |
| Radius | inputs 10 px, buttons 10 px, panel 0 |

- **Headline / display:** a monospace face with character, for example *Space Mono*, *JetBrains Mono* or *Geist Mono* (Ref 1 uses a mono display).
- **UI text:** *Inter* or *Geist Sans*, 14 px body, 13 px labels.
- Choose one headline face and one UI face. Do not use all-caps tracked-out labels on every element, keep that only for the tiny footer meta text if used.
- Footer line, small and muted: `© 2026 DevCrew AI`, with links: Docs, Privacy, Terms.

---

## 7. Accessibility

- Keyboard: logical tab order, visible focus rings, `Enter` submits, `Esc` skips the intro.
- The canvas is decorative: `aria-hidden="true"`, `pointer-events: none` on the canvas wrapper where it overlaps the form so inputs always work.
- Form inputs have real `<label>`s, `aria-invalid`, and `aria-describedby` for errors. Error banner uses `role="alert"`.
- Contrast: body text at least 4.5:1 on the panel. Do not rely on the dim headline grey for essential information.
- Honor `prefers-reduced-motion` (see section 3).
- No flashing faster than 3 Hz.
- The form must be fully usable with the intro skipped and with WebGL unavailable.

---

## 8. File structure

```
src/
  pages/Login.tsx               // layout, tabs, phase state machine
  components/auth/
    SignInForm.tsx
    RegisterForm.tsx
    PasswordInput.tsx
    PasswordStrength.tsx
    OAuthButtons.tsx
  particles/
    ParticleField.ts            // public API
    shaders.ts                  // vertex + fragment (round/square styles)
    shapes.ts                   // image to points sampler, registry, procedural fallbacks
    flow.ts                     // curl noise
    timeline.ts                 // phase 1-5 scheduler
    pointer.ts                  // smoothed cursor/touch
  lib/authClient.ts             // mockable API wrapper
public/shapes/                  // hands-reach.png, hands-rise.png, face-profile.png, ...
```

The phase logic must be a small, testable state machine (`emergence`, `life`, `formation`, `reveal`, `idle`) that emits events, so the UI and the particle field stay decoupled.

---

## 9. Acceptance criteria

1. On first load the screen is black with no form for at least 11 seconds (unless skipped), and particles visibly appear, move, rearrange into at least 3 recognizable shapes, then the form appears.
2. Particles visibly move away from the cursor and return, in every phase including idle.
3. The shapes are recognizable (hands, face, figure), and the dither (square) and halftone (round) looks are both present.
4. The form appears only after the reveal, focus lands on the email field, and no form element is focusable before that.
5. Sign in, Create account, Google/GitHub buttons, show/hide password, Remember me, Forgot password, validation and loading/error/success states all work (against the mock client).
6. 60 fps on a mid-range laptop at 20k+ particles, with automatic downscaling on weak devices.
7. Skip intro, `Esc`, reduced-motion mode, and the no-WebGL fallback all work.
8. Responsive from 360 px to 1920 px.
9. No pre-filled credentials, no secrets or tokens in client storage.
10. `npm run build` passes with no TypeScript errors, and the page runs with zero image assets (procedural fallback shapes).

---

## 10. Deliverables

1. Complete source for the files in section 8, runnable with `npm install && npm run dev`.
2. A short `README` section covering: how to add or replace a morph shape image, how to tune particle count, timings and cursor strength (a single `config.ts` with every number from this prompt), and how to connect the real auth API.
3. A list of any assumptions you made.

**Do not:** use a static background image or a video in place of real particles, block the form behind a long unskippable intro, use `localStorage` for auth tokens, or add dependencies beyond those listed without justification.
