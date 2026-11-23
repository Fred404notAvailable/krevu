/**
 * surfaceEngine.ts — the engine behind <ParticleSurface>.
 *
 * Each host owns one small canvas that overlaps its box by a few px. All hosts
 * share one requestAnimationFrame loop (loop.ts); hosts that are off screen
 * (IntersectionObserver) cost nothing. Under reduced motion a host draws once
 * and never animates.
 *
 * Behaviour (from docs/reference/krevu-particle-ui.html): spring k 45, damping
 * 7, shimmer ±3 px/s², cursor repel radius 64 px, kick() bursts, tint()
 * recolours, scatter → drift → form.
 */

import { addTicker, removeTicker, pointer, dprCap, prefersReducedMotion } from './loop.ts';
import { gauss } from './motifs.ts';
import {
  rimShape, iconShape, dotShape, spinShape, clusterShape, linesShape, handoffShape,
  roundedBoxSdf, rimRadius, G, RIM_STEP,
  type IconName, type SurfaceTargets, type ColorSlot, type Polyline,
} from './surfaceShapes.ts';

export type SurfaceShapeKind = 'rim' | 'icon' | 'dot' | 'spin' | 'cluster' | 'lines' | 'handoff';
export type Tone = 'signal' | 'pass' | 'caution' | 'fail';
export type SurfaceMode = 'form' | 'scatter';

export interface SurfaceOptions {
  shape: SurfaceShapeKind;
  radius?: number;
  icon?: IconName;
  tone?: Tone;
  /** Colour of untinted particles: bone (default) or ink (inside a bone button). */
  base?: 'bone' | 'ink';
  /** Icon: carries the single indigo particle (the active rail item). */
  active?: boolean;
  /** Cluster: brightness flickers (an agent that is running). */
  flicker?: boolean;
  /** Lines: polylines in host px (the pipeline's flow lines). */
  lines?: ReadonlyArray<Polyline>;
  /** Alpha multiplier, 0..1 (a softer rim, e.g. the window). Default 1. */
  intensity?: number;
}

const TONE_SLOT: Record<Tone, ColorSlot> = { signal: 1, pass: 2, caution: 3, fail: 4 };

/* ---------- palette, read from the CSS tokens ---------- */
const PAL = ['#f5f5f5', '#818cf8', '#34d399', '#fbbf24', '#f87171'];
let INK = '#0a0a0a';
let palRead = false;
function readPalette() {
  if (palRead || typeof document === 'undefined') return;
  palRead = true;
  const cs = getComputedStyle(document.documentElement);
  const v = (k: string, d: string) => cs.getPropertyValue(k).trim() || d;
  PAL[0] = v('--color-bone', PAL[0]);
  PAL[1] = v('--color-signal', PAL[1]);
  PAL[2] = v('--color-pass', PAL[2]);
  PAL[3] = v('--color-caution', PAL[3]);
  PAL[4] = v('--color-fail', PAL[4]);
  INK = v('--color-ink', INK);
}

/* ---------- registry, shared loop, particle budget ---------- */
const hosts = new Set<SurfaceHost>();
const budgetListeners = new Set<() => void>();
let ticking = false;

function tick(dt: number) {
  for (const h of hosts) {
    if (!h.visible || !h.n || h.reduced) continue;
    h.update(dt);
    h.draw();
  }
}

function notifyBudget() {
  for (const f of budgetListeners) f();
}

/** Total live particles across all mounted surfaces. */
export function surfaceParticleTotal(): number {
  let t = 0;
  for (const h of hosts) t += h.n;
  return t;
}

export function onSurfaceBudgetChange(f: () => void): () => void {
  budgetListeners.add(f);
  return () => budgetListeners.delete(f);
}

/** Re-form every surface from a loose scatter (used when the form panel appears). */
export function reformAllSurfaces() {
  for (const h of hosts) h.reformFromLoose();
}

let io: IntersectionObserver | null = null;
let ro: ResizeObserver | null = null;
const byEl = new WeakMap<Element, SurfaceHost>();
function observers() {
  if (!io && typeof IntersectionObserver !== 'undefined') {
    io = new IntersectionObserver((es) => {
      for (const e of es) {
        const h = byEl.get(e.target);
        if (h) {
          h.visible = e.isIntersecting;
          if (h.visible) h.draw();
        }
      }
    }, { rootMargin: '80px' });
  }
  if (!ro && typeof ResizeObserver !== 'undefined') {
    ro = new ResizeObserver((es) => {
      for (const e of es) {
        const h = byEl.get(e.target);
        if (h && (Math.abs(h.el.clientWidth - h.w) > 1 || Math.abs(h.el.clientHeight - h.h) > 1)) h.regen();
      }
    });
  }
}

type F32 = Float32Array<ArrayBufferLike>;
type U8 = Uint8Array<ArrayBufferLike>;
const EMPTY: F32 = new Float32Array(0);

/**
 * Rim particles may never enter the host's interior, where its text and inputs
 * are: they are held in a band at most this many px inside the edge.
 */
const RIM_BAND = 2.5;

export class SurfaceHost {
  readonly el: HTMLElement;
  readonly cv: HTMLCanvasElement;
  private readonly ctx: CanvasRenderingContext2D;
  private opts: SurfaceOptions;
  readonly reduced: boolean;
  private readonly pad: number;
  visible = typeof IntersectionObserver === 'undefined';
  n = 0;
  w = 0;
  h = 0;
  private dpr = 1;
  private t = Math.random() * 10;
  private mode: 'form' | 'drift' = 'form';
  private reformTimer = 0;
  private tintSlot: ColorSlot | null = null;
  private dimmed = false;
  /** Corner radius of the rim as actually drawn (rims only). */
  private rimR = 0;
  private x = EMPTY; private y = EMPTY; private vx = EMPTY; private vy = EMPTY;
  private tx = EMPTY; private ty = EMPTY; private tw = EMPTY; private tw0 = EMPTY; private hx = EMPTY; private hy = EMPTY;
  private tc: U8 = new Uint8Array(0); private oc: U8 = new Uint8Array(0);

  constructor(el: HTMLElement, cv: HTMLCanvasElement, ctx: CanvasRenderingContext2D, opts: SurfaceOptions) {
    this.el = el;
    this.cv = cv;
    this.ctx = ctx;
    this.opts = opts;
    this.reduced = prefersReducedMotion();
    this.pad = opts.shape === 'rim' ? 5 : 2;
    readPalette();
    observers();
    byEl.set(el, this);
    io?.observe(el);
    ro?.observe(el);
    hosts.add(this);
    if (!ticking && !this.reduced) { ticking = true; addTicker(tick); }
    this.regen();
  }

  destroy() {
    io?.unobserve(this.el);
    ro?.unobserve(this.el);
    byEl.delete(this.el);
    hosts.delete(this);
    clearTimeout(this.reformTimer);
    if (hosts.size === 0 && ticking) { ticking = false; removeTicker(tick); }
    notifyBudget();
  }

  setOptions(opts: SurfaceOptions) {
    this.opts = opts;
    this.regen();
  }

  /** Change flicker without regenerating (keeps the particles where they are). */
  setFlicker(on: boolean) {
    this.opts = { ...this.opts, flicker: on };
    if (!on) { this.tw.set(this.tw0); this.draw(); }
  }

  private gen(): SurfaceTargets {
    const { shape, radius = 12, icon = 'mail', tone = 'signal', active = false } = this.opts;
    if (shape === 'rim') return rimShape(this.w, this.h, radius, Math.random, RIM_STEP);
    if (shape === 'icon') return iconShape(Math.min(this.w, this.h), icon, Math.random, active);
    if (shape === 'dot') return dotShape(this.w, this.h, TONE_SLOT[tone]);
    if (shape === 'cluster') return clusterShape(this.w, this.h, this.opts.tone ? TONE_SLOT[tone] : 0);
    if (shape === 'lines') return linesShape(this.opts.lines ?? []);
    if (shape === 'handoff') return handoffShape(this.w, this.h);
    return spinShape(this.w, this.h);
  }



  regen() {
    const w = this.el.clientWidth, h = this.el.clientHeight;
    if (w < 4 || h < 4) return;
    this.w = w;
    this.h = h;
    const pad = this.pad;
    const dpr = (this.dpr = dprCap());
    const s = this.cv.style;
    s.left = `${-pad}px`;
    s.top = `${-pad}px`;
    s.width = `${w + pad * 2}px`;
    s.height = `${h + pad * 2}px`;
    this.cv.width = Math.round((w + pad * 2) * dpr);
    this.cv.height = Math.round((h + pad * 2) * dpr);

    const P = this.gen();
    const n = P.n;
    const keep = this.x.length === n;
    const firstForm = this.x.length === 0;
    const rim = this.opts.shape === 'rim';
    this.rimR = rim ? rimRadius(w, h, this.opts.radius ?? 12) : 0;
    this.tx = P.x; this.ty = P.y; this.tw = P.w; this.tw0 = Float32Array.from(P.w); this.oc = P.c; this.tc = new Uint8Array(P.c);
    this.hx = new Float32Array(n); this.hy = new Float32Array(n);
    if (!keep) {
      this.x = new Float32Array(n); this.y = new Float32Array(n);
      this.vx = new Float32Array(n); this.vy = new Float32Array(n);
    }
    for (let i = 0; i < n; i++) {
      if (rim) {
        // A scattered rim loosens just outside its own edge, never into the box.
        roundedBoxSdf(this.tx[i], this.ty[i], w, h, this.rimR);
        const out = Math.random() * 6;
        this.hx[i] = this.tx[i] + G.x * out + gauss(Math.random) * 2;
        this.hy[i] = this.ty[i] + G.y * out + gauss(Math.random) * 2;
      } else {
        this.hx[i] = Math.random() * w;
        this.hy[i] = Math.random() * h;
      }
      // A new surface forms from a loose scatter; a resized or re-spaced one snaps in place.
      if (!keep) this.loosen(i, this.reduced || !firstForm ? 0 : 14);
    }
    const changed = this.n !== n;
    this.n = n;
    this.cv.dataset.particles = String(n);
    if (this.tintSlot !== null) this.applyTint();
    this.draw();
    if (changed) notifyBudget();
  }

  /** Burst outward from the centre. */
  kick(strength = 90) {
    if (this.reduced) return;
    const cx = this.w / 2, cy = this.h / 2;
    for (let i = 0; i < this.n; i++) {
      const dx = this.x[i] - cx, dy = this.y[i] - cy, d = Math.hypot(dx, dy) || 1;
      const k = strength * (0.4 + Math.random());
      this.vx[i] += (dx / d) * k;
      this.vy[i] += (dy / d) * k;
    }
  }

  /** Recolour the whole shape; null restores the original colours. */
  tint(tone: Tone | null) {
    this.tintSlot = tone === null ? null : TONE_SLOT[tone];
    this.applyTint();
    this.draw();
  }

  private applyTint() {
    for (let i = 0; i < this.n; i++) this.tc[i] = this.tintSlot === null ? this.oc[i] : this.tintSlot;
  }

  setDim(d: boolean) {
    this.dimmed = d;
    this.draw();
  }

  setMode(m: SurfaceMode) {
    clearTimeout(this.reformTimer);
    if (m === 'form') { this.mode = 'form'; return; }
    if (this.reduced) return;
    const cx = this.w / 2, cy = this.h / 2;
    // A rim bursts off its edge; a small mark (a failed pipeline node) loosens into a cloud it can still be seen as.
    const big = this.opts.shape === 'rim';
    for (let i = 0; i < this.n; i++) {
      const dx = this.x[i] - cx, dy = this.y[i] - cy, d = Math.hypot(dx, dy) || 1, s = big ? 160 + Math.random() * 520 : 20 + Math.random() * 50;
      this.vx[i] += (dx / d) * s;
      this.vy[i] += (dy / d) * s;
    }
    this.mode = 'drift';
  }

  /** Scatter, then re-form after `ms`. */
  scatter(ms = 650) {
    this.setMode('scatter');
    if (this.reduced) return;
    this.reformTimer = window.setTimeout(() => { this.mode = 'form'; }, ms);
  }

  reformFromLoose() {
    if (this.reduced) { this.draw(); return; }
    for (let i = 0; i < this.n; i++) {
      this.loosen(i, 14);
      this.vx[i] = this.vy[i] = 0;
    }
    this.mode = 'form';
  }

  /** Place particle i loosely around its target (a rim only spreads outward). */
  private loosen(i: number, spread: number) {
    this.x[i] = this.tx[i] + gauss(Math.random) * spread;
    this.y[i] = this.ty[i] + gauss(Math.random) * spread;
    if (this.opts.shape === 'rim') this.confine(i);
  }

  /** Keep a rim particle out of the host's interior and drop any inward velocity. */
  private confine(i: number) {
    const d = roundedBoxSdf(this.x[i], this.y[i], this.w, this.h, this.rimR);
    if (d >= -RIM_BAND) return;
    const push = -RIM_BAND - d;
    this.x[i] += G.x * push;
    this.y[i] += G.y * push;
    const vn = this.vx[i] * G.x + this.vy[i] * G.y;
    if (vn < 0) {
      this.vx[i] -= vn * G.x;
      this.vy[i] -= vn * G.y;
    }
  }

  update(dt: number) {
    const n = this.n, x = this.x, y = this.y, vx = this.vx, vy = this.vy;
    const t = (this.t += dt);
    const r = this.el.getBoundingClientRect();
    const px = pointer.x - r.left, py = pointer.y - r.top;
    const R = 64, R2 = R * R;
    // Only rims give way to the cursor. An icon or status dot is smaller than the
    // repel radius, so repelling it would wipe out the glyph under the pointer.
    const hot = this.opts.shape === 'rim' && px > -R && py > -R && px < this.w + R && py < this.h + R;
    const spin = this.opts.shape === 'spin';
    const rim = this.opts.shape === 'rim';
    const drift = this.mode === 'drift';
    // A running agent's cluster flickers: each frame a few particles change brightness.
    if (this.opts.flicker && !drift) {
      const tw = this.tw, tw0 = this.tw0;
      for (let i = 0; i < n; i++) if (Math.random() < 0.08) tw[i] = tw0[i] * (0.25 + 0.75 * Math.random());
    }
    const k = drift ? 1.6 : 45, damp = drift ? 1.6 : 7;
    const ex = Math.exp(-damp * dt);
    const cx = this.w / 2, cy = this.h / 2, TAU = Math.PI * 2;
    for (let i = 0; i < n; i++) {
      let tx = this.tx[i], ty = this.ty[i];
      if (spin) {
        const a = (i / n) * TAU * 0.92 + t * 4.2;
        tx = cx + Math.cos(a) * this.w * 0.4;
        ty = cy + Math.sin(a) * this.h * 0.4;
      } else if (drift) {
        tx = this.hx[i];
        ty = this.hy[i];
      }
      let ax = (tx - x[i]) * k, ay = (ty - y[i]) * k;
      if (!drift && !spin) {
        ax += Math.sin(t * 1.3 + i) * 3;
        ay += Math.cos(t * 1.1 + i * 1.7) * 3;
      }
      if (hot && !spin) {
        const dx = x[i] - px, dy = y[i] - py, d2 = dx * dx + dy * dy;
        if (d2 < R2 && d2 > 0.01) {
          const d = Math.sqrt(d2), f = 1 - d / R;
          ax += (dx / d) * f * f * 2600;
          ay += (dy / d) * f * f * 2600;
        }
      }
      vx[i] = (vx[i] + ax * dt) * ex;
      vy[i] = (vy[i] + ay * dt) * ex;
      x[i] += vx[i] * dt;
      y[i] += vy[i] * dt;
      // Cursor, kicks and scatters may move a rim particle outward or along the
      // edge, but never into the box where the text and inputs are.
      if (rim) this.confine(i);
    }
  }

  draw() {
    const n = this.n;
    if (!n) return;
    const ctx = this.ctx, dpr = this.dpr, pad = this.pad, x = this.x, y = this.y, tc = this.tc, tw = this.tw;
    ctx.setTransform(1, 0, 0, 1, 0, 0);
    ctx.clearRect(0, 0, this.cv.width, this.cv.height);
    ctx.setTransform(dpr, 0, 0, dpr, pad * dpr, pad * dpr);
    const dim = (this.dimmed ? 0.5 : 1) * Math.max(0, Math.min(1, this.opts.intensity ?? 1));
    const rb = 0.62, TAU = Math.PI * 2;
    // Base colour, four brightness buckets.
    ctx.fillStyle = this.opts.base === 'ink' ? INK : PAL[0];
    for (let q = 0; q < 4; q++) {
      const r = rb * (0.8 + 0.2 * q);
      let any = false;
      ctx.beginPath();
      for (let i = 0; i < n; i++) {
        if (tc[i] !== 0) continue;
        const l = Math.min(3, Math.floor(tw[i] * 4));
        if (l !== q) continue;
        ctx.moveTo(x[i] + r, y[i]);
        ctx.arc(x[i], y[i], r, 0, TAU);
        any = true;
      }
      if (any) {
        ctx.globalAlpha = (0.28 + 0.24 * q) * dim;
        ctx.fill();
      }
    }
    // Tinted / status colours, full strength.
    const rr = rb * 1.35;
    for (let c = 1; c < 5; c++) {
      let any = false;
      ctx.beginPath();
      for (let i = 0; i < n; i++) {
        if (tc[i] !== c) continue;
        ctx.moveTo(x[i] + rr, y[i]);
        ctx.arc(x[i], y[i], rr, 0, TAU);
        any = true;
      }
      if (any) {
        ctx.globalAlpha = dim;
        ctx.fillStyle = PAL[c];
        ctx.fill();
      }
    }
    ctx.globalAlpha = 1;
  }
}

/** Create a host, or mark the element for the CSS fallback when canvas is unavailable. */
export function createSurface(el: HTMLElement, cv: HTMLCanvasElement, opts: SurfaceOptions): SurfaceHost | null {
  let ctx: CanvasRenderingContext2D | null = null;
  try { ctx = cv.getContext('2d'); } catch { ctx = null; }
  if (!ctx) {
    el.dataset.pFallback = opts.shape === 'rim' ? 'rim' : 'none';
    cv.hidden = true;
    return null;
  }
  delete el.dataset.pFallback;
  return new SurfaceHost(el, cv, ctx, opts);
}
