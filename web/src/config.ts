/**
 * config.ts — tunable constants for the Krevu sign-in page.
 * Particle physics and the intro story live in src/particles/sceneEngine.ts.
 */

// ─── Layout ───────────────────────────────────────────────────────────────────
/** At and above this width the page uses two columns (form left, scene right). */
export const DESKTOP_MIN_WIDTH = 1024;

// ─── Particle budget ─────────────────────────────────────────────────────────
/** Scene particles on desktop / on tablet and mobile. */
export const SCENE_PARTICLES_DESKTOP = 4_500;
export const SCENE_PARTICLES_MOBILE = 2_200;
/**
 * Hard cap on live particles on screen (scene + every rim, icon and dot).
 * The scene gives way when the surfaces need room, so the cap always holds.
 */
export const PARTICLE_BUDGET_DESKTOP = 6_000;
export const PARTICLE_BUDGET_MOBILE = 3_000;

// ─── Intro ───────────────────────────────────────────────────────────────────
/** sessionStorage key; returning visitors in the same session skip the intro. */
export const INTRO_SEEN_KEY = 'krevuIntroSeen';
/** Key used before the rename; read once and migrated. */
export const LEGACY_INTRO_SEEN_KEY = 'devcrewIntroSeen';

// ─── UI timing ───────────────────────────────────────────────────────────────
export const PANEL_FADE_MS = 400;
/** Delay between "Welcome back." and routing to the app. */
export const SUCCESS_ROUTE_DELAY_MS = 900;
export const APP_ROUTE = '/';

// ─── Auth ────────────────────────────────────────────────────────────────────
/** Mock auth delay (ms) */
export const MOCK_AUTH_DELAY_MS = 800;
/** Client-side rate-limit UX feedback threshold (the real backend must also enforce it). */
export const MAX_FAILED_ATTEMPTS = 5;
/** Client-side lockout duration (s) */
export const LOCKOUT_SECONDS = 30;
