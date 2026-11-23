/**
 * loop.ts — one shared requestAnimationFrame loop for every particle canvas.
 *
 * - dt is clamped to 33 ms so a dropped frame never makes particles jump.
 * - The loop stops entirely while the tab is hidden (CPU goes to zero) and
 *   whenever nothing is registered.
 */

export type Ticker = (dt: number) => void;

const tickers = new Set<Ticker>();
let raf = 0;
let last = 0;
let hidden = typeof document !== 'undefined' && document.visibilityState === 'hidden';

function frame(now: number) {
  raf = 0;
  const dt = Math.min(0.033, Math.max(0, (now - last) / 1000));
  last = now;
  for (const t of tickers) t(dt);
  schedule();
}

function schedule() {
  if (raf || hidden || tickers.size === 0) return;
  raf = requestAnimationFrame(frame);
}

if (typeof document !== 'undefined') {
  document.addEventListener('visibilitychange', () => {
    hidden = document.visibilityState === 'hidden';
    if (hidden) {
      if (raf) cancelAnimationFrame(raf);
      raf = 0;
    } else {
      last = performance.now();
      schedule();
    }
  });
}

export function addTicker(t: Ticker) {
  if (tickers.size === 0) last = performance.now();
  tickers.add(t);
  schedule();
}

export function removeTicker(t: Ticker) {
  tickers.delete(t);
  if (tickers.size === 0 && raf) {
    cancelAnimationFrame(raf);
    raf = 0;
  }
}

/** True when the user asked the OS for reduced motion. */
export function prefersReducedMotion(): boolean {
  return typeof window !== 'undefined' && !!window.matchMedia?.('(prefers-reduced-motion: reduce)').matches;
}

/** Shared pointer position in client (viewport) coordinates; -1e5 means "none". */
export const pointer = { x: -1e5, y: -1e5 };

if (typeof window !== 'undefined') {
  const clear = () => { pointer.x = -1e5; pointer.y = -1e5; };
  window.addEventListener('pointermove', (e) => { pointer.x = e.clientX; pointer.y = e.clientY; }, { passive: true });
  window.addEventListener('pointerdown', (e) => { pointer.x = e.clientX; pointer.y = e.clientY; }, { passive: true });
  // Touch: the point disappears when the finger lifts or the browser takes over scrolling.
  window.addEventListener('pointerup', (e) => { if (e.pointerType !== 'mouse') clear(); }, { passive: true });
  window.addEventListener('pointercancel', clear, { passive: true });
  document.documentElement.addEventListener('pointerleave', clear);
  window.addEventListener('blur', clear);
}

/** Device pixel ratio, capped at 2. */
export function dprCap(): number {
  return Math.min(2, (typeof window !== 'undefined' && window.devicePixelRatio) || 1);
}
