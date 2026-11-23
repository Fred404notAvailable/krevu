/**
 * surfaceShapes.ts — pixel-space generators for ParticleSurface.
 *
 * Shapes: rim (rounded-rect edge), icon (polylines on a 24-unit grid),
 * dot (status disc), spin (orbiting loader). All lit from the lower left.
 * Ported from docs/reference/krevu-particle-ui.html.
 */

import { gauss, handoff as handoffMotif, type Rand } from './motifs.ts';

/** Colour slots: 0 = base (bone, or ink inside a bone button), 1 signal, 2 pass, 3 caution, 4 fail. */
export type ColorSlot = 0 | 1 | 2 | 3 | 4;

export interface SurfaceTargets {
  n: number;
  x: Float32Array;
  y: Float32Array;
  w: Float32Array;
  c: Uint8Array;
}

const TAU = Math.PI * 2;

class Builder {
  x: number[] = [];
  y: number[] = [];
  w: number[] = [];
  c: number[] = [];
  push(x: number, y: number, w: number, c: number) {
    this.x.push(x);
    this.y.push(y);
    this.w.push(w < 0 ? 0 : w > 1 ? 1 : w);
    this.c.push(c);
  }
  done(): SurfaceTargets {
    return {
      n: this.x.length,
      x: Float32Array.from(this.x),
      y: Float32Array.from(this.y),
      w: Float32Array.from(this.w),
      c: Uint8Array.from(this.c),
    };
  }
}

/** Brightness by position: brighter toward the lower left. */
export function lit(x: number, y: number, w: number, h: number): number {
  const v = 0.2 + 0.8 * ((1 - x / w) * 0.55 + (y / h) * 0.45) * 1.15;
  return v < 0.18 ? 0.18 : v > 1 ? 1 : v;
}

function line(pts: ReadonlyArray<readonly [number, number]>, step: number, wf: (x: number, y: number) => number, rand: Rand, B: Builder) {
  for (let k = 0; k < pts.length - 1; k++) {
    const a = pts[k], b = pts[k + 1];
    const L = Math.hypot(b[0] - a[0], b[1] - a[1]);
    const n = Math.max(1, Math.round(L / step));
    for (let j = 0; j < n; j++) {
      const t = (j + rand() * 0.5) / n;
      const x = a[0] + (b[0] - a[0]) * t + gauss(rand) * 0.25;
      const y = a[1] + (b[1] - a[1]) * t + gauss(rand) * 0.25;
      B.push(x, y, wf(x, y), 0);
    }
  }
}

/** Outward normal from the last roundedBoxSdf() call (reused, so hot loops allocate nothing). */
export const G = { x: 0, y: 0 };

/** Signed distance from (px, py) to a w × h rounded rectangle of corner radius r (negative inside). */
export function roundedBoxSdf(px: number, py: number, w: number, h: number, r: number): number {
  const hx = w / 2, hy = h / 2;
  const sx = px < hx ? -1 : 1, sy = py < hy ? -1 : 1;
  const qx = Math.abs(px - hx) - (hx - r), qy = Math.abs(py - hy) - (hy - r);
  if (qx > 0 && qy > 0) {
    const l = Math.hypot(qx, qy) || 1;
    G.x = (sx * qx) / l;
    G.y = (sy * qy) / l;
    return l - r;
  }
  if (qx > qy) { G.x = sx; G.y = 0; } else { G.x = 0; G.y = sy; }
  return Math.max(qx, qy) - r;
}

/** Default spacing between rim particles, in px. */
export const RIM_STEP = 3.3;

/** Rim corner radius as actually drawn (clamped to the box). */
export function rimRadius(w: number, h: number, radius: number): number {
  return Math.max(0, Math.min(radius, w / 2 - 1, h / 2 - 1));
}

/** Particles a rim needs at the default spacing (used for the particle budget). */
export function rimDemand(w: number, h: number, radius: number): number {
  const r = rimRadius(w, h, radius);
  return Math.floor((2 * (w + h) - 8 * r + 2 * Math.PI * r) / RIM_STEP);
}

/**
 * Rounded-rectangle edge, spacing 3.3 px, lit from the lower left.
 * `step` is wider only when a screen would otherwise go over its particle budget.
 */
export function rimShape(w: number, h: number, radius: number, rand: Rand = Math.random, step = RIM_STEP): SurfaceTargets {
  const B = new Builder();
  const r = rimRadius(w, h, radius);
  type Seg = ['l', number, number, number, number] | ['a', number, number, number];
  const segs: Seg[] = [
    ['l', r, 0, w - r, 0], ['a', w - r, r, -90],
    ['l', w, r, w, h - r], ['a', w - r, h - r, 0],
    ['l', w - r, h, r, h], ['a', r, h - r, 90],
    ['l', 0, h - r, 0, r], ['a', r, r, 180],
  ];
  const lens = segs.map((s) => (s[0] === 'l' ? Math.hypot(s[3] - s[1], s[4] - s[2]) : (Math.PI * r) / 2));
  const tot = lens.reduce((a, b) => a + b, 0);
  const n = Math.floor(tot / step);
  for (let k = 0; k < n; k++) {
    let s = ((k + rand() * 0.7) * tot) / n;
    let i = 0;
    while (i < segs.length - 1 && s > lens[i]) { s -= lens[i]; i++; }
    const sg = segs[i];
    const t = lens[i] > 0 ? s / lens[i] : 0;
    let x: number, y: number;
    if (sg[0] === 'l') {
      x = sg[1] + (sg[3] - sg[1]) * t;
      y = sg[2] + (sg[4] - sg[2]) * t;
    } else {
      const a = ((sg[3] + 90 * t) * Math.PI) / 180;
      x = sg[1] + Math.cos(a) * r;
      y = sg[2] + Math.sin(a) * r;
    }
    x += gauss(rand) * 0.3;
    y += gauss(rand) * 0.3;
    B.push(x, y, lit(x, y, w, h), 0);
  }
  return B.done();
}

/* ---------- icons, 24-unit grid ---------- */

type IconOp =
  | ['p', ...number[]]                                   // polyline x0,y0,x1,y1,…
  | ['c', number, number, number]                        // circle cx,cy,r
  | ['a', number, number, number, number, number]        // arc cx,cy,r,deg0,deg1 (clockwise, y down)
  | ['q', number, number, number, number, number, number] // quadratic x0,y0,cx,cy,x1,y1
  | ['d', number, number];                               // small filled cluster

export type IconName =
  | 'mail' | 'lock' | 'eye' | 'eyeOff' | 'github' | 'google'
  // rail
  | 'workspace' | 'ide' | 'chats' | 'runs' | 'crews' | 'vault' | 'sandbox' | 'settings' | 'more'
  // actions
  | 'pause' | 'stop' | 'play' | 'search' | 'plus' | 'folder' | 'file' | 'branch' | 'terminal'
  | 'check' | 'close' | 'chevron' | 'pin' | 'collapse' | 'expand' | 'split' | 'maximise' | 'restore';

const EYE: IconOp[] = [['q', 2, 12, 12, 2.5, 22, 12], ['q', 2, 12, 12, 21.5, 22, 12], ['c', 12, 12, 3.2]];
// A generic branch mark (not the GitHub logo), always shown beside a word.
const BRANCH: IconOp[] = [['c', 7, 5.5, 2.2], ['c', 7, 18.5, 2.2], ['c', 17, 7.5, 2.2], ['p', 7, 7.7, 7, 16.3], ['q', 17, 9.7, 17, 15, 8.6, 17]];

/** Every icon sits beside a text label; none is used on its own. */
export const ICONS: Record<IconName, IconOp[]> = {
  mail: [['p', 3, 6, 21, 6, 21, 18, 3, 18, 3, 6], ['p', 3.5, 7, 12, 13.5, 20.5, 7]],
  lock: [['p', 5, 11, 19, 11, 19, 21, 5, 21, 5, 11], ['a', 12, 11, 4.5, 180, 360], ['d', 12, 16]],
  eye: EYE,
  eyeOff: [...EYE, ['p', 4, 4, 20, 20]],
  github: BRANCH,
  // A plain letter G, always shown beside the word "Google".
  google: [['a', 12, 12, 8, 20, 330], ['p', 12.5, 12, 20, 12, 20, 14]],

  workspace: [['p', 3, 4, 21, 4, 21, 20, 3, 20, 3, 4], ['p', 9, 4, 9, 20], ['p', 9, 13, 21, 13]],
  ide: [['p', 8, 7, 3, 12, 8, 17], ['p', 16, 7, 21, 12, 16, 17], ['p', 14, 5, 10, 19]],
  chats: [['p', 4, 5, 20, 5, 20, 15, 11, 15, 7, 19, 7, 15, 4, 15, 4, 5]],
  runs: [['c', 12, 12, 9], ['p', 10, 8, 16, 12, 10, 16, 10, 8]],
  crews: [['c', 12, 6.5, 3.2], ['c', 5.5, 17, 3.2], ['c', 18.5, 17, 3.2], ['p', 11, 9.5, 6.5, 14.2], ['p', 13, 9.5, 17.5, 14.2], ['p', 8.7, 17, 15.3, 17]],
  vault: [['d', 6, 6], ['d', 12, 6], ['d', 18, 6], ['d', 6, 12], ['d', 18, 12], ['d', 6, 18], ['d', 12, 18], ['d', 18, 18]],
  sandbox: [['p', 12, 3, 21, 8, 21, 16, 12, 21, 3, 16, 3, 8, 12, 3], ['p', 12, 12, 12, 21], ['p', 3, 8, 12, 12, 21, 8]],
  settings: [['c', 12, 12, 8.5], ['c', 12, 12, 3]],
  more: [['d', 5, 12], ['d', 12, 12], ['d', 19, 12]],

  pause: [['p', 9, 6, 9, 18], ['p', 15, 6, 15, 18]],
  stop: [['p', 6, 6, 18, 6, 18, 18, 6, 18, 6, 6]],
  play: [['p', 8, 5, 19, 12, 8, 19, 8, 5]],
  search: [['c', 10.5, 10.5, 6], ['p', 15, 15, 20, 20]],
  plus: [['p', 12, 5, 12, 19], ['p', 5, 12, 19, 12]],
  folder: [['p', 3, 7, 3, 19, 21, 19, 21, 9, 11, 9, 9, 6, 3, 6, 3, 7]],
  file: [['p', 6, 3, 14, 3, 19, 8, 19, 21, 6, 21, 6, 3], ['p', 14, 3, 14, 8, 19, 8]],
  branch: BRANCH,
  terminal: [['p', 4, 7, 9, 12, 4, 17], ['p', 11, 17, 20, 17]],
  check: [['p', 5, 12.5, 10, 17, 19, 7]],
  close: [['p', 6, 6, 18, 18], ['p', 18, 6, 6, 18]],
  chevron: [['p', 7, 10, 12, 15, 17, 10]],
  pin: [['p', 9, 4, 15, 4, 15, 11, 18, 14, 6, 14, 9, 11, 9, 4], ['p', 12, 14, 12, 21]],
  collapse: [['p', 15, 6, 9, 12, 15, 18]],
  expand: [['p', 9, 6, 15, 12, 9, 18]],
  split: [['p', 3, 4, 21, 4, 21, 20, 3, 20, 3, 4], ['p', 12, 4, 12, 20]],
  // Corners pointing out (maximise) and in (restore).
  maximise: [['p', 4, 9, 4, 4, 9, 4], ['p', 15, 4, 20, 4, 20, 9], ['p', 20, 15, 20, 20, 15, 20], ['p', 9, 20, 4, 20, 4, 15]],
  restore: [['p', 4, 9, 9, 9, 9, 4], ['p', 15, 4, 15, 9, 20, 9], ['p', 20, 15, 15, 15, 15, 20], ['p', 9, 20, 9, 15, 4, 15]],
};

function sampleQuad(o: ['q', number, number, number, number, number, number], sc: number) {
  const pts: [number, number][] = [];
  for (let k = 0; k <= 16; k++) {
    const t = k / 16, u = 1 - t;
    pts.push([
      (u * u * o[1] + 2 * u * t * o[3] + t * t * o[5]) * sc,
      (u * u * o[2] + 2 * u * t * o[4] + t * t * o[6]) * sc,
    ]);
  }
  return pts;
}

/**
 * Icon strokes as particles. `size` is the host's width in px (icons are square).
 * `active` adds the single indigo particle (a tight cluster that reads as one dot)
 * at the top right, where it never hides a stroke.
 */
export function iconShape(size: number, name: IconName, rand: Rand = Math.random, active = false): SurfaceTargets {
  const B = new Builder();
  const sc = size / 24;
  const step = 1.5;
  const wf = (x: number, y: number) => 0.55 + 0.45 * lit(x, y, size, size);
  for (const o of ICONS[name] ?? []) {
    if (o[0] === 'p') {
      const pts: [number, number][] = [];
      for (let i = 1; i < o.length; i += 2) pts.push([(o[i] as number) * sc, (o[i + 1] as number) * sc]);
      line(pts, step, wf, rand, B);
    } else if (o[0] === 'q') {
      line(sampleQuad(o, sc), step, wf, rand, B);
    } else if (o[0] === 'c' || o[0] === 'a') {
      const cx = o[1] * sc, cy = o[2] * sc, r = o[3] * sc;
      const a0 = o[0] === 'a' ? (o[4] * Math.PI) / 180 : 0;
      const a1 = o[0] === 'a' ? (o[5] * Math.PI) / 180 : TAU;
      const n = Math.max(3, Math.round(((a1 - a0) * r) / step));
      for (let k = 0; k < n; k++) {
        const a = a0 + ((k + rand() * 0.3) / n) * (a1 - a0);
        const x = cx + Math.cos(a) * r + gauss(rand) * 0.2;
        const y = cy + Math.sin(a) * r + gauss(rand) * 0.2;
        B.push(x, y, wf(x, y), 0);
      }
    } else {
      for (let q = 0; q < 10; q++) B.push(o[1] * sc + gauss(rand) * 0.6 * sc, o[2] * sc + gauss(rand) * 0.6 * sc, 0.9, 0);
    }
  }
  if (active) {
    for (let q = 0; q < 6; q++) B.push(22 * sc + gauss(rand) * 0.35 * sc, 2 * sc + gauss(rand) * 0.35 * sc, 1, 1);
  }
  return B.done();
}

/** Status dot: a disc of ~28 particles (16 px host) in one colour slot. */
export function dotShape(w: number, h: number, color: ColorSlot, rand: Rand = Math.random): SurfaceTargets {
  const B = new Builder();
  const r = Math.min(w, h) * 0.36;
  const n = Math.max(6, Math.round(r * r * 0.9));
  for (let i = 0; i < n; i++) {
    const a = i * 2.39996, d = r * Math.sqrt((i + 0.5) / n);
    const x = w / 2 + Math.cos(a) * d + gauss(rand) * 0.3;
    const y = h / 2 + Math.sin(a) * d + gauss(rand) * 0.3;
    B.push(x, y, 0.6 + 0.4 * lit(x, y, w, h), color);
  }
  return B.done();
}

/**
 * Pipeline node: a lit disc of particles (about 120 at 36 px), brightest at the
 * lower left. `color` 1 makes the whole cluster indigo (the approval gate).
 */
export function clusterShape(w: number, h: number, color: ColorSlot = 0, rand: Rand = Math.random): SurfaceTargets {
  const B = new Builder();
  const r = Math.min(w, h) * 0.36;
  const n = Math.max(12, Math.round(r * r * 0.7));
  for (let i = 0; i < n; i++) {
    const a = i * 2.39996, d = r * Math.sqrt((i + 0.5) / n);
    const x = w / 2 + Math.cos(a) * d + gauss(rand) * 0.3;
    const y = h / 2 + Math.sin(a) * d + gauss(rand) * 0.3;
    B.push(x, y, 0.5 + 0.5 * lit(x, y, w, h), color);
  }
  return B.done();
}

export type Polyline = ReadonlyArray<readonly [number, number]>;

/** Flow lines joining pipeline nodes, sampled every 4.2 px, dim. */
export function linesShape(lines: ReadonlyArray<Polyline>, rand: Rand = Math.random): SurfaceTargets {
  const B = new Builder();
  for (const pts of lines) if (pts.length > 1) line(pts, 4.2, () => 0.38, rand, B);
  return B.done();
}

/**
 * The Handoff motif, small (the approval gate card): two arcs reaching across a
 * gap with one indigo particle between them. Uses the motif generator from
 * motifs.ts, mapped into the host box as in krevu-particle-ui.html.
 */
export function handoffShape(w: number, h: number, rand: Rand = Math.random): SurfaceTargets {
  const B = new Builder();
  const n = Math.max(60, Math.min(260, Math.round(w * h * 0.04)));
  const S = handoffMotif(n, 1, rand);
  const sc = Math.min(w / 2, h) * 0.95;
  for (let i = 0; i < n; i++) {
    const x = w / 2 + S.x[i] * sc * 0.95;
    const y = h / 2 + S.y[i] * sc * 0.55 + h * 0.12;
    if (i > 0 && (x < 0 || y < 0 || x > w || y > h)) continue;
    B.push(x, y, S.w[i], S.c[i] ? 1 : 0);
  }
  return B.done();
}

/** Loader: 110 particles that orbit a ring; the last few form a bright indigo head. */
export function spinShape(w: number, h: number): SurfaceTargets {
  const B = new Builder();
  const n = 110;
  // Targets are the resting arc (what reduced motion shows); the engine spins them.
  for (let k = 0; k < n; k++) {
    const a = (k / n) * TAU * 0.92;
    B.push(w / 2 + Math.cos(a) * w * 0.4, h / 2 + Math.sin(a) * h * 0.4, 0.15 + 0.85 * Math.pow(k / n, 2), k > n - 6 ? 1 : 0);
  }
  return B.done();
}
