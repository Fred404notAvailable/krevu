/**
 * sceneEngine.ts — the full-bleed intro and idle backdrop behind <Scene>.
 *
 * Canvas2D, round particles batched into four brightness buckets (alpha 0.28,
 * 0.52, 0.76, 1.0) plus a faint halo on the brightest bucket. Light from the
 * lower left. Physics from docs/reference/krevu-particle-theme.html:
 * spring k ≈ 34·m² after a 0–0.8 s per-particle delay (m ramps over 0.55 s),
 * damping 1.4 → 7.9, curl-like noise 0.22 while drifting and 0.05 shimmer once
 * formed, cursor repel radius 0.3 (scene units) with force (1 − d/R)² × 70.
 *
 * Coordinates are normalised to a *region* (centre cx, cy and scale
 * sc = min(w, h) / 2 × 0.9). During the intro the region is the whole canvas;
 * at the Ring beat it glides to the host rectangle (right column on desktop,
 * top band on mobile) and drawing is clipped to that rectangle, so particles
 * never render behind the form panel or the header.
 *
 * The hot loops allocate nothing.
 */

import { ring, handoff, flow, heal, type ShapeSet } from './motifs.ts';
import { addTicker, removeTicker, pointer, dprCap } from './loop.ts';

export type Beat = 'drift' | 'flow' | 'gather' | 'handoff' | 'ring';
export type SceneState = 'idle' | 'gather' | 'handoff' | 'heal';
type Motif = 'ring' | 'flow' | 'handoff' | 'healOpen' | 'healClosed';
type Mode = 'drift' | 'gather' | 'form';

export interface Rect { x: number; y: number; w: number; h: number }

export interface SceneCallbacks {
  onBeat?: (b: Beat) => void;
  onIntroDone?: () => void;
}

/** The intro story. Times in seconds; the whole intro is 9 s. */
export const BEATS: ReadonlyArray<readonly [number, Beat]> = [
  [0, 'drift'], [1.6, 'flow'], [3.4, 'gather'], [4.6, 'handoff'], [6.6, 'ring'],
];
export const INTRO_END_S = 9.0;

const TAU = Math.PI * 2;
const ALPHA = [0.28, 0.52, 0.76, 1.0];
const RADIUS = [0.6, 0.83, 1.07, 1.3];

interface Timer { at: number; fn: () => void }

export class SceneEngine {
  readonly n: number;
  private live: number;
  private readonly cv: HTMLCanvasElement;
  private readonly ctx: CanvasRenderingContext2D;
  private readonly reduced: boolean;
  private readonly cb: SceneCallbacks;
  private colBone = '#f5f5f5';
  private colSignal = '#818cf8';

  /* layout (CSS px, relative to the canvas) */
  private W = 0;
  private H = 0;
  private dpr = 1;
  private host: Rect = { x: 0, y: 0, w: 0, h: 0 };
  private dock = 0;
  private dockTarget = 0;
  private clip = false;
  /* current region, recomputed each frame */
  private cx = 0; private cy = 0; private sc = 1; private ax = 1; private ay = 1;

  /* particles */
  private readonly x: Float32Array; private readonly y: Float32Array;
  private readonly vx: Float32Array; private readonly vy: Float32Array;
  private readonly hx0: Float32Array; private readonly hy0: Float32Array;
  private readonly del: Float32Array; private readonly rr: Float32Array; private readonly br: Float32Array;
  private readonly bucket: Int32Array[];
  private readonly bucketN = new Int32Array(5);

  private sets!: Record<Motif, ShapeSet>;
  private setsAx = -1;
  private motif: Motif = 'ring';
  private mode: Mode = 'drift';
  private t = 0;
  private modeT = 0;
  private pulseT = -9;
  private fade = 1;
  private introT = -1;
  private beatIdx = -1;
  private timers: Timer[] = [];
  visible = true;
  private running = false;

  constructor(cv: HTMLCanvasElement, ctx: CanvasRenderingContext2D, n: number, reduced: boolean, cb: SceneCallbacks) {
    this.cv = cv;
    this.ctx = ctx;
    this.n = n;
    this.live = n;
    this.reduced = reduced;
    this.cb = cb;
    this.x = new Float32Array(n); this.y = new Float32Array(n);
    this.vx = new Float32Array(n); this.vy = new Float32Array(n);
    this.hx0 = new Float32Array(n); this.hy0 = new Float32Array(n);
    this.del = new Float32Array(n); this.rr = new Float32Array(n); this.br = new Float32Array(n);
    this.bucket = [0, 1, 2, 3, 4].map(() => new Int32Array(n));
    for (let i = 0; i < n; i++) {
      this.hx0[i] = Math.random() * 2 - 1;
      this.hy0[i] = Math.random() * 2 - 1;
      this.del[i] = Math.random() * 0.8;
      this.rr[i] = 0.12 + 0.55 * Math.random();
      this.br[i] = 0.3;
    }
    const cs = getComputedStyle(document.documentElement);
    this.colBone = cs.getPropertyValue('--color-bone').trim() || this.colBone;
    this.colSignal = cs.getPropertyValue('--color-signal').trim() || this.colSignal;
  }

  /* ---------------- layout ---------------- */

  /** Canvas size and the host rectangle, both in CSS px relative to the canvas. */
  setLayout(W: number, H: number, host: Rect) {
    const dpr = dprCap();
    if (W !== this.W || H !== this.H || dpr !== this.dpr) {
      this.W = W;
      this.H = H;
      this.dpr = dpr;
      this.cv.width = Math.max(2, Math.round(W * dpr));
      this.cv.height = Math.max(2, Math.round(H * dpr));
    }
    this.host = host;
    this.region();
    this.ensureSets();
    if (this.reduced || !this.running) this.draw();
  }

  /** Limit the live count (particle budget). Index 0 — the indigo particle — is always kept. */
  setLive(k: number) {
    this.live = Math.max(1, Math.min(this.n, Math.floor(k)));
    this.cv.dataset.particles = String(this.live);
    if (this.reduced) this.draw();
  }

  private region() {
    const e = this.dock * this.dock * (3 - 2 * this.dock);
    const fw = this.W, fh = this.H, hw = this.host.w || fw, hh = this.host.h || fh;
    const fsc = (Math.min(fw, fh) / 2) * 0.9, hsc = (Math.min(hw, hh) / 2) * 0.9;
    this.cx = fw / 2 + (this.host.x + hw / 2 - fw / 2) * e;
    this.cy = fh / 2 + (this.host.y + hh / 2 - fh / 2) * e;
    this.sc = Math.max(1, fsc + (hsc - fsc) * e);
    this.ax = (fw / 2 / fsc) + ((hw / 2 / hsc) - (fw / 2 / fsc)) * e;
    this.ay = (fh / 2 / fsc) + ((hh / 2 / hsc) - (fh / 2 / fsc)) * e;
  }

  /** Flow and Handoff depend on the region's aspect; regenerate when it changes. */
  private ensureSets(force = false) {
    const target = this.dockTarget > 0 ? this.host : { x: 0, y: 0, w: this.W, h: this.H };
    const sc = (Math.min(target.w, target.h) / 2) * 0.9 || 1;
    const ax = target.w / 2 / sc;
    if (!force && this.sets && Math.abs(ax - this.setsAx) < 0.02) return;
    this.setsAx = ax;
    const n = this.n;
    const [open, closed] = heal(n);
    this.sets = { ring: this.sets?.ring ?? ring(n), flow: flow(n, ax), handoff: handoff(n, ax), healOpen: open, healClosed: closed };
  }

  /* ---------------- lifecycle ---------------- */

  private readonly tick = (dt: number) => {
    if (!this.visible) return;
    this.update(dt);
    this.draw();
  };

  private start() {
    if (this.running || this.reduced) return;
    this.running = true;
    addTicker(this.tick);
  }

  destroy() {
    if (this.running) removeTicker(this.tick);
    this.running = false;
    this.timers.length = 0;
  }

  /** Play the 9 s story from the beginning. */
  playIntro() {
    if (this.reduced) { this.still(); return; }
    this.introT = 0;
    this.beatIdx = -1;
    this.fade = 0;
    this.dock = this.dockTarget = 0;
    this.clip = false;
    this.region();
    for (let i = 0; i < this.n; i++) this.scatterHome(i);
    this.start();
  }

  /** Skip straight to the Ring (key, click, or a returning visitor). */
  skip() {
    if (this.introT < 0 && this.dockTarget === 1) return;
    const wasPlaying = this.introT >= 0;
    this.introT = -1;
    this.fade = 1;
    this.dock = this.dockTarget = 1;
    this.clip = true;
    this.timers.length = 0;
    this.region();
    this.ensureSets(true);
    if (!wasPlaying) for (let i = 0; i < this.n; i++) this.scatterHome(i);
    this.setMotif('ring');
    this.mode = 'form';
    if (this.reduced) { this.still(); return; }
    this.start();
    this.cb.onBeat?.('ring');
    this.cb.onIntroDone?.();
  }

  /** Reduced motion: the Ring, drawn once and still. */
  still() {
    this.ensureSets();
    this.introT = -1;
    this.fade = 1;
    this.dock = this.dockTarget = 1;
    this.clip = true;
    this.region();
    this.motif = 'ring';
    this.mode = 'form';
    this.snapTo(this.sets.ring);
  }

  private snapTo(S: ShapeSet) {
    for (let i = 0; i < this.n; i++) {
      this.x[i] = S.x[i];
      this.y[i] = S.y[i];
      this.vx[i] = this.vy[i] = 0;
      this.br[i] = S.w[i];
    }
    this.draw();
  }

  private scatterHome(i: number) {
    this.x[i] = this.hx0[i] * this.ax * 0.95;
    this.y[i] = this.hy0[i] * this.ay * 0.95;
    this.vx[i] = this.vy[i] = 0;
    this.br[i] = 0.3;
  }

  /* ---------------- states ---------------- */

  setState(s: SceneState) {
    this.timers.length = 0;
    if (this.reduced) {
      // No motion: show the matching still formation.
      this.motif = s === 'handoff' ? 'handoff' : 'ring';
      this.snapTo(this.sets[this.motif]);
      return;
    }
    if (s === 'idle') { this.setMotif('ring'); this.mode = 'form'; }
    else if (s === 'gather') { this.setMode('gather'); }
    else if (s === 'handoff') {
      // Success routes away after 900 ms, so this formation is quick: short
      // per-particle delays, and the indigo ripple fires at 0.45 s.
      this.setMotif('handoff', 0.2);
      this.after(0.45, () => this.pulse());
    } else if (s === 'heal') {
      // The crack scatters (open), streams back in indigo (closed), then the Ring returns.
      this.setMotif('healOpen');
      this.mode = 'form';
      this.after(1.1, () => this.setMotif('healClosed'));
      this.after(3.0, () => this.setMotif('ring'));
    }
  }

  private after(s: number, fn: () => void) {
    this.timers.push({ at: this.t + s, fn });
  }

  private setMotif(m: Motif, maxDelay = 0.8) {
    this.motif = m;
    this.setMode('form', maxDelay);
  }

  /** maxDelay: each particle starts forming after a random 0..maxDelay s (0.8 s in the story). */
  private setMode(m: Mode, maxDelay = 0.8) {
    this.mode = m;
    this.modeT = this.t;
    for (let i = 0; i < this.n; i++) this.del[i] = Math.random() * maxDelay;
  }

  /** The indigo particle pulses and sends a ripple through its neighbours. */
  private pulse() {
    this.pulseT = this.t;
    const S = this.sets[this.motif];
    const ox = this.x[0], oy = this.y[0];
    if (!S.c[0]) return;
    for (let i = 1; i < this.live; i++) {
      const dx = this.x[i] - ox, dy = this.y[i] - oy, dd = Math.hypot(dx, dy) || 0.01;
      if (dd < 0.9) {
        const f = (0.9 - dd) * 1.5;
        this.vx[i] += (dx / dd) * f;
        this.vy[i] += (dy / dd) * f;
      }
    }
  }

  private enterBeat(b: Beat) {
    if (b === 'drift') { this.setMode('drift'); }
    else if (b === 'flow') { this.setMotif('flow'); }
    else if (b === 'gather') { this.setMode('gather'); }
    else if (b === 'handoff') { this.setMotif('handoff'); this.after(0.9, () => this.pulse()); }
    else if (b === 'ring') {
      this.dockTarget = 1;
      this.clip = true;
      this.ensureSets(true);
      this.setMotif('ring');
    }
    this.cb.onBeat?.(b);
  }

  /* ---------------- simulation ---------------- */

  private update(dt: number) {
    this.t += dt;
    const t = this.t;

    if (this.introT >= 0) {
      this.introT += dt;
      this.fade = Math.min(1, this.introT / 1.2);
      while (this.beatIdx + 1 < BEATS.length && this.introT >= BEATS[this.beatIdx + 1][0]) {
        this.beatIdx++;
        this.enterBeat(BEATS[this.beatIdx][1]);
      }
      if (this.introT >= INTRO_END_S) {
        this.introT = -1;
        this.cb.onIntroDone?.();
      }
    }
    for (let k = this.timers.length - 1; k >= 0; k--) {
      const tm = this.timers[k];
      if (t >= tm.at) {
        this.timers.splice(k, 1);
        tm.fn();
      }
    }
    if (this.dock !== this.dockTarget) {
      this.dock = Math.min(1, this.dock + dt / 0.9);
    }
    this.region();

    const n = this.live, S = this.sets[this.motif], mode = this.mode;
    const x = this.x, y = this.y, vx = this.vx, vy = this.vy;
    const hxs = this.ax * 0.95, hys = this.ay * 0.95;
    // Pointer in scene units (the canvas may be fixed or inside the host).
    const r = this.cv.getBoundingClientRect();
    const pxn = (pointer.x - r.left - this.cx) / this.sc, pyn = (pointer.y - r.top - this.cy) / this.sc;
    const hot = pointer.x > -1e4;
    const R = 0.3, R2 = R * R;
    const brK = Math.min(1, dt * 3);

    for (let i = 0; i < n; i++) {
      const xi = x[i], yi = y[i];
      let vxi = vx[i], vyi = vy[i], ax = 0, ay = 0, damp = 1.5, amp = 0.05;
      const nx = Math.sin(yi * 2.3 + t * 0.45) + Math.cos(xi * 1.7 - t * 0.31);
      const ny = Math.cos(xi * 2.1 + t * 0.38) - Math.sin(yi * 1.9 - t * 0.27);
      const hx = this.hx0[i] * hxs, hy = this.hy0[i] * hys;
      let bt: number;
      if (mode === 'drift') {
        ax += (hx - xi) * 0.7;
        ay += (hy - yi) * 0.7;
        amp = 0.22;
        damp = 1.6;
        bt = 0.3;
      } else if (mode === 'gather') {
        const rad = Math.hypot(xi, yi) || 0.01, ar = (this.rr[i] - rad) * 3;
        ax += (xi / rad) * ar - yi * 1.5;
        ay += (yi / rad) * ar + xi * 1.5;
        damp = 1.3;
        amp = 0.08;
        bt = 0.6;
      } else {
        let m = (t - this.modeT - this.del[i]) / 0.55;
        m = m < 0 ? 0 : m > 1 ? 1 : m;
        const kk = 34 * m * m;
        ax += (S.x[i] - xi) * kk + (hx - xi) * 0.4 * (1 - m);
        ay += (S.y[i] - yi) * kk + (hy - yi) * 0.4 * (1 - m);
        damp = 1.4 + 6.5 * m;
        amp = 0.05; // tiny shimmer once formed
        bt = S.w[i];
      }
      ax += nx * amp;
      ay += ny * amp;
      if (hot) {
        const dx = xi - pxn, dy = yi - pyn, d2 = dx * dx + dy * dy;
        if (d2 < R2) {
          const d = Math.sqrt(d2) || 0.001, f = 1 - d / R;
          ax += (dx / d) * f * f * 70;
          ay += (dy / d) * f * f * 70;
        }
      }
      vxi += ax * dt;
      vyi += ay * dt;
      const e = Math.exp(-damp * dt);
      vxi *= e;
      vyi *= e;
      x[i] = xi + vxi * dt;
      y[i] = yi + vyi * dt;
      vx[i] = vxi;
      vy[i] = vyi;
      this.br[i] += (bt - this.br[i]) * brK;
    }
  }

  /* ---------------- render ---------------- */

  draw() {
    const ctx = this.ctx, dpr = this.dpr;
    if (!this.W || !this.sets) return;
    ctx.setTransform(1, 0, 0, 1, 0, 0);
    ctx.clearRect(0, 0, this.cv.width, this.cv.height);
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);

    const n = this.live, S = this.sets[this.motif], form = this.mode === 'form';
    const cx = this.cx, cy = this.cy, sc = this.sc, x = this.x, y = this.y, br = this.br;
    const bucket = this.bucket, bn = this.bucketN;
    let x0 = -4, y0 = -4, x1 = this.W + 4, y1 = this.H + 4;
    if (this.clip) {
      const h = this.host;
      x0 = h.x; y0 = h.y; x1 = h.x + h.w; y1 = h.y + h.h;
      ctx.save();
      ctx.beginPath();
      ctx.rect(h.x, h.y, h.w, h.h);
      ctx.clip();
    }
    bn.fill(0);
    for (let i = 0; i < n; i++) {
      const px = cx + x[i] * sc, py = cy + y[i] * sc;
      if (px < x0 - 4 || py < y0 - 4 || px > x1 + 4 || py > y1 + 4) continue;
      if (form && S.c[i]) { bucket[4][bn[4]++] = i; continue; }
      const l = Math.min(3, Math.floor(br[i] * 4));
      bucket[l][bn[l]++] = i;
    }

    ctx.fillStyle = this.colBone;
    // Faint halo on the brightest bucket only.
    if (bn[3]) {
      ctx.beginPath();
      const hr = RADIUS[3] * 2.4;
      for (let j = 0; j < bn[3]; j++) {
        const i = bucket[3][j], px = cx + x[i] * sc, py = cy + y[i] * sc;
        ctx.moveTo(px + hr, py);
        ctx.arc(px, py, hr, 0, TAU);
      }
      ctx.globalAlpha = 0.09 * this.fade;
      ctx.fill();
    }
    for (let q = 0; q < 4; q++) {
      if (!bn[q]) continue;
      const r = RADIUS[q], list = bucket[q];
      ctx.beginPath();
      for (let j = 0; j < bn[q]; j++) {
        const i = list[j], px = cx + x[i] * sc, py = cy + y[i] * sc;
        ctx.moveTo(px + r, py);
        ctx.arc(px, py, r, 0, TAU);
      }
      ctx.globalAlpha = ALPHA[q] * this.fade;
      ctx.fill();
    }

    // The one indigo element.
    if (bn[4]) {
      const single = this.motif !== 'healClosed';
      const pf = Math.min(1, Math.max(0, (this.t - this.pulseT) / 0.9));
      const pul = pf < 1 ? 1 + 0.8 * Math.sin(pf * Math.PI) : 1;
      const r = single ? 3.2 * pul : 1.1;
      ctx.globalAlpha = this.fade;
      ctx.fillStyle = this.colSignal;
      ctx.beginPath();
      for (let j = 0; j < bn[4]; j++) {
        const i = bucket[4][j], px = cx + x[i] * sc, py = cy + y[i] * sc;
        ctx.moveTo(px + r, py);
        ctx.arc(px, py, r, 0, TAU);
      }
      ctx.fill();
      if (single && pf < 1) {
        const i = bucket[4][0];
        ctx.strokeStyle = this.colSignal;
        ctx.globalAlpha = (1 - pf) * 0.7;
        ctx.lineWidth = 1.5;
        ctx.beginPath();
        ctx.arc(cx + x[i] * sc, cy + y[i] * sc, pf * 0.55 * sc, 0, TAU);
        ctx.stroke();
      }
    }
    ctx.globalAlpha = 1;
    if (this.clip) ctx.restore();
  }
}
