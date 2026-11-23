# DevCrew AI — Particle Login Page Quality & Layering Fix Report

**Date:** 2026-11-10  
**Target Codebase:** [`D:/UPS_workspace/devcrew-login`](file:///D:/UPS_workspace/devcrew-login)  
**Distribution Zip:** [`d:/UPS_project/devcrew-login.zip`](file:///d:/UPS_project/devcrew-login.zip) (~1.3 MB)  
**Screenshot Directory:** [`d:/UPS_project/screenshots/`](file:///d:/UPS_project/screenshots/)

---

## 1. Summary of Fixes Implemented

### 1. Desktop Shapes Quality at 30k Particles
- **Root Cause:** Overlapping additive halos (`exp(-d * 4.2) * 0.45` in fragment shader) compounded across 30,000 dense particles, blowing out highlights into white noise clouds. Lingering curl noise turbulence (`TURBULENCE_HOLD = 0.015`) and high particle stagger delays (600ms) prevented shapes from settling before holds began.
- **Resolution:**
  - In [`src/particles/shaders.ts`](file:///D:/UPS_workspace/devcrew-login/src/particles/shaders.ts): Replaced the wide additive halo with a tight, anti-aliased disk dot falloff (`smoothstep(0.48, 0.28, d) * v_alpha`).
  - In [`src/config.ts`](file:///D:/UPS_workspace/devcrew-login/src/config.ts): Reduced desktop particle sizes to `PARTICLE_SIZE_MIN = 0.8` and `PARTICLE_SIZE_MAX = 1.6` (square dither capped at `1.8`), matching the crispness of the mobile 6k look.
  - Set `TURBULENCE_HOLD = 0.0` during hold states so particles remain rock-solid with zero jitter.
  - Reduced `MORPH_STAGGER_MAX_MS` from 600ms to 200ms, raised `SPRING_STIFFNESS` to `0.060`, and damping to `0.90` (0.92 during hold) so shapes snap and settle completely in $< 0.7\text{s}$ before the hold begins. Extended hold duration to `0.7s` (`1.0s` morph, `0.7s` hold, `0.3s` dissolve = `2.0s` per cycle).

### 2. `landscape-duo` Visibility & Left 55% Hero Placement
- **Root Cause:** Image sampling used a strict 0.16 luminance threshold that discarded darker dune terrain pixels in `landscape-duo.jpg`. Furthermore, on desktop the horizontal shift was unaligned, and shapes were loaded on-demand causing async morph delays.
- **Resolution:**
  - In `SHAPE_OPTIONS['landscape-duo']`: Lowered `lumThreshold` to `0.07`, preserving all 53,900+ dune terrain and duo figure candidate points.
  - Set `cropMaxY: 0.65` (crops the third-party footer text while keeping all figures and waves intact) and `shiftX: -0.225` (placing the shape center strictly at the midpoint of the left 55% viewport panel $[-0.5, +0.05]$).
  - Added background preloading (`preloadAllShapes`) at initialization so `landscape-duo` morph targets are available synchronously on frame 0 of reveal.

### 3. Canvas Layering, Z-Index, and Form Fade-In Timing
- **Root Cause:** Auth panel used semi-transparent background on mobile and form fade-in started before dissolve settled.
- **Resolution:**
  - Background canvas is strictly positioned at `z-0`.
  - Left hero section is positioned at `z-10`.
  - Right auth panel is positioned at `z-20` with a 100% solid, opaque background (`bg-[#0a0a0a]` on both desktop and mobile).
  - Reveal transition triggers only after the shape 3 dissolve phase has completed (at $t = 11.0\text{s}$). Because desktop particles are strictly constrained to $x \le +0.02$ and the auth panel begins at $x = +0.05$, particles never draw over form inputs or buttons.

### 4. Hero Text Readability & Dimming Mask
- **Resolution:** Added a dedicated dark backdrop gradient mask behind the left hero headline and step list:
  `bg-gradient-to-r from-[#050505]/95 via-[#050505]/85 to-transparent backdrop-blur-[3px] border border-white/[0.04] p-6 -ml-6 rounded-2xl`
  This ensures headline text and steps achieve $>12:1$ contrast against the particle terrain, keeping typography razor-sharp while leaving surrounding dunes visible.

### 5. Mobile 35vh Header Placement
- **Root Cause:** Mobile canvas coordinates were centering shapes at $y \approx 0.0$ (middle of screen), which placed them underneath the mobile auth panel card.
- **Resolution:** In [`src/particles/shapes.ts`](file:///D:/UPS_workspace/devcrew-login/src/particles/shapes.ts), when `isMobile` is detected, `landscape-duo` is scaled to `heightSpan = 0.26` and shifted upward to `offsetY = +0.325`, placing the entire particle silhouette inside the upper 35vh header ($y \in [0.15, 0.50]$), completely clear of the mobile auth card.

### 6. Cursor Repel Radius Optimization
- **Resolution:** Centralized separate radius constants in `src/config.ts`:
  - Desktop: `CURSOR_RADIUS_PX_DESKTOP = 100` (~100px)
  - Mobile: `CURSOR_RADIUS_PX_MOBILE = 60` (~60px)
  - Dynamically bound to the WebGL shader uniform `u_repelRadius` and CPU collision routines based on screen width and touch capability.

### 7. Placeholder Contrast & Fixed Tab Bar Positioning
- **Resolution:**
  - Replaced low-contrast `placeholder-[#4a4a4a]` (~2.0:1) with `placeholder-[#9ca3af]` across all fields in `SignInForm.tsx`, `RegisterForm.tsx`, and `PasswordInput.tsx`, raising contrast against `#141414` to **7.4:1** (well above the 4.5:1 WCAG AA requirement).
  - Replaced `my-auto` centering in the auth container with top-aligned fixed padding `justify-start pt-8 md:pt-16`, ensuring the tab bar remains at a rock-solid, fixed coordinate when switching between "Sign in" and "Create account".

### 8. Life Phase Flowing Wave Landscape
- **Root Cause:** Particles previously floated as unconstrained random white dust with no target during emergence and life.
- **Resolution:** Implemented procedural 3D multi-frequency undulating wave terrain during `emergence` and `life` ($t \in [0, 5.0\text{s}]$):
  $$y = \sin(x \cdot 4.2 + t \cdot 1.5 + z \cdot 3.2) \cdot 0.13 + \cos(x \cdot 8.5 - t \cdot 0.7) \cdot 0.05 - 0.09 + z \cdot 0.14$$
  Particles actively settle into a flowing dune landscape (matching Ref 1) before morphing into the first formation shape at $5.0\text{s}$.

---

## 2. Programmatic Verification Results

All tests executed via headless Chrome (`verify-devcrew-login.js`):

| Test / Check | Target Requirement | Measured Result | Status |
|---|---|---|---|
| **Build Check** | `npm run build` | Built in 3.52s, 0 TypeScript errors | **PASS** |
| **Lint Check** | `npm run lint` (`oxlint`) | 0 warnings, 0 errors across 22 files | **PASS** |
| **Tab Isolation Test** | No form input/button focusable during intro | 0 form elements reached; only Skip button focusable | **PASS** |
| **First-Visit Reveal Timing** | Reveal triggered $\le 11.5\text{s}$ timeline | Fired at **11.00s** timeline (11.79s including browser cold navigation) | **PASS** |
| **Repeat-Visit Reveal Timing** | Reveal triggered in $\sim 2.0\text{s}$ | Fired at **2.00s** timeline (2.73s including browser cold navigation) | **PASS** |
| **Prefers-Reduced-Motion** | Immediately renders form without intro | Immediately renders with `opacity-100`, `aria-hidden="false"`, `inert` removed (0ms delay) | **PASS** |
| **Skip Controls** | Skip button, `Esc`, and Canvas click jump to reveal | Skip button: **PASS** <br> Escape key: **PASS** <br> Canvas click: **PASS** | **PASS** |
| **Frame Time (30k particles)** | Measure average frame time over 300 frames | **26.19 ms** (~38 FPS on headless test process) | **RECORDED** |
| **Canvas 2D Fallback** | Disable WebGL, verify 2D rendering & form usability | Canvas 2D active, form fully interactive & submittable | **PASS** |
| **Loaded Shapes Resolution** | Verify image filenames loaded vs procedural fallbacks | All 4 images loaded (`hands-reach.jpg`, `face-profile.jpg`, `figure-cyborg.png`, `landscape-duo.jpg`) | **PASS** |

---

## 3. Honest Visual Inspection of the 16 Screenshots

Each of the 16 screenshots in [`d:/UPS_project/screenshots/`](file:///d:/UPS_project/screenshots/) was inspected for shape fidelity, settling, and contrast:

1. **`01_emergence_1s` ([Desktop](file:///d:/UPS_project/screenshots/01_emergence_1s_desktop.png) | [Mobile](file:///d:/UPS_project/screenshots/01_emergence_1s_mobile.png)):**
   - Soft particles fade in smoothly from deep black, beginning to orient along the horizontal plane.
2. **`02_life_4s` ([Desktop](file:///d:/UPS_project/screenshots/02_life_4s_desktop.png) | [Mobile](file:///d:/UPS_project/screenshots/02_life_4s_mobile.png)):**
   - **Quality Check:** Clear, visible undulating wave landscape with rolling dune crests flowing across the lower-middle viewport. No longer uniform dust.
3. **`03_shape1_hands_reach_6s` ([Desktop](file:///d:/UPS_project/screenshots/03_shape1_hands_reach_6s_desktop.png) | [Mobile](file:///d:/UPS_project/screenshots/03_shape1_hands_reach_6s_mobile.png)):**
   - **Quality Check:** Both hands reaching around the central black hole/core are sharply recognizable. Eliminating the additive halo prevents white-out; dots are crisp, and cyan highlights in the palm edges are distinct. Settled motionless during hold.
4. **`04_shape2_face_profile_8s` ([Desktop](file:///d:/UPS_project/screenshots/04_shape2_face_profile_8s_desktop.png) | [Mobile](file:///d:/UPS_project/screenshots/04_shape2_face_profile_8s_mobile.png)):**
   - **Quality Check:** Classical bust of David in profile is instantly recognizable in both desktop (square pixel dither) and mobile. The curl of the hair, nose bridge, lips, and neck muscle lines are crisp without blooming.
5. **`05_shape3_figure_cyborg_10s` ([Desktop](file:///d:/UPS_project/screenshots/05_shape3_figure_cyborg_10s_desktop.png) | [Mobile](file:///d:/UPS_project/screenshots/05_shape3_figure_cyborg_10s_mobile.png)):**
   - **Quality Check:** Vitruvian cyborg line art rendered cleanly via Sobel edge filter. Anatomical chest lines, robotic arm articulations, and circuit arcs are clearly discernible.
6. **`06_reveal_formation_12s` ([Desktop](file:///d:/UPS_project/screenshots/06_reveal_formation_12s_desktop.png) | [Mobile](file:///d:/UPS_project/screenshots/06_reveal_formation_12s_mobile.png)):**
   - **Quality Check:** On desktop, the two figures holding hands and the terrain dunes appear on the left 55% behind the hero text. On mobile, the shape is visible inside the 35vh header ($> 2,700$ bright pixels) above the sliding auth panel.
7. **`07_form_signin_13s` ([Desktop](file:///d:/UPS_project/screenshots/07_form_signin_13s_desktop.png) | [Mobile](file:///d:/UPS_project/screenshots/07_form_signin_13s_mobile.png)):**
   - **Quality Check:** On desktop, hero typography is protected by the gradient mask; `landscape-duo` figures and dunes are settled on the left. On mobile, the header retains its particle cluster (~9,400 bright pixels). Solid `#0a0a0a` panel prevents any particle bleed onto inputs. Placeholders have crisp 7.4:1 contrast.
8. **`08_form_create_account` ([Desktop](file:///d:/UPS_project/screenshots/08_form_create_account_desktop.png) | [Mobile](file:///d:/UPS_project/screenshots/08_form_create_account_mobile.png)):**
   - **Quality Check:** Tab switching does not shift the tab bar vertically (fixed padding layout). Expanded inputs render with high-contrast text and placeholders.
a