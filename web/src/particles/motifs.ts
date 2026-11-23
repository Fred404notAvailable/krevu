/**
 * motifs.ts — the four Krevu motifs as pure target generators.
 *
 * Normalised coordinates, y down, origin at the centre of the scene. The scene
 * scales them by min(w, h) / 2 × 0.9. Light comes from the lower left.
 *
 * Only these four shapes exist: Ring, Flow, Handoff, Heal. Do not add others.
 * Each generator returns exactly `n` particles. Ring, Flow and Handoff contain
 * exactly one indigo particle (c = 1), always at index 0.
 *
 * Ported from docs/reference/krevu-particle-theme.html.
 */

export type Rand = () => number;

export interface ShapeSet {
  readonly n: number;
  /** target x, y (normalised) */
  readonly x: Float32Array;
  readonly y: Float32Array;
  /** brightness 0..1 */
  readonly w: Float32Array;
  /** colour: 0 = bone, 1 = signal (indigo) */
  readonly c: Uint8Array;
}

const TAU = Math.PI * 2;

/** Cheap approximate Gaussian (sum of 4 uniforms), mean 0, sd ≈ 1. */
export function gauss(rand: Rand): number {
  let u = 0;
  for (let i = 0; i < 4; i++) u += rand();
  return (u - 2) / 0.5774;
}

function clamp(v: number, a: number, b: number) {
  return v < a ? a : v > b ? b : v;
}

function mk(n: number): ShapeSet {
  return { n, x: new Float32Array(n), y: new Float32Array(n), w: new Float32Array(n), c: new Uint8Array(n) };
}

function put(S: ShapeSet, i: number, x: number, y: number, w: number, c: 0 | 1) {
  S.x[i] = x;
  S.y[i] = y;
  S.w[i] = clamp(w, 0.12, 1);
  S.c[i] = c;
}

/**
 * Ring: one indigo particle at the centre; the rest on an annulus of radius
 * 0.66 ± 0.065 (Gaussian), accepted with probability 0.35 + 0.65·side where
 * side = 0.5 + 0.5·cos(angle − 2.356). Brightness 0.25 + 0.75·side.
 */
export function ring(n: number, rand: Rand = Math.random): ShapeSet {
  const S = mk(n);
  if (n <= 0) return S;
  let i = 0;
  put(S, i++, 0, 0, 1, 1);
  while (i < n) {
    const a = rand() * TAU;
    const r = clamp(0.66 + gauss(rand) * 0.065, 0.3, 0.95);
    const side = 0.5 + 0.5 * Math.cos(a - 2.356);
    if (rand() > 0.35 + 0.65 * side) continue;
    put(S, i++, Math.cos(a) * r, Math.sin(a) * r, 0.25 + 0.75 * side, 0);
  }
  return S;
}

function bez2(a0: number, a1: number, b0: number, b1: number, c0: number, c1: number, t: number, out: number[]) {
  const u = 1 - t;
  out[0] = u * u * a0 + 2 * u * t * b0 + t * t * c0;
  out[1] = u * u * a1 + 2 * u * t * b1 + t * t * c1;
}

function bez3(
  a0: number, a1: number, b0: number, b1: number, c0: number, c1: number, d0: number, d1: number,
  t: number, out: number[],
) {
  const u = 1 - t, A = u * u * u, B = 3 * u * u * t, C = 3 * u * t * t, D = t * t * t;
  out[0] = A * a0 + B * b0 + C * c0 + D * d0;
  out[1] = A * a1 + B * b1 + C * c1 + D * d1;
}

/**
 * Handoff: for each side s = ±1 a quadratic Bézier from (s·0.95·L, 0.5) via
 * (s·0.45·L, −0.6) to (s·0.09, 0.02); t = rand^0.85; spread 0.075(1−t)+0.012;
 * brightness 0.3 + 0.7·t^1.2; 6 % stray dust. One indigo particle at (0, 0.02).
 * `halfWidth` is the scene half-width in normalised units (L = min(halfWidth, 1.5)).
 */
export function handoff(n: number, halfWidth = 1, rand: Rand = Math.random): ShapeSet {
  const S = mk(n);
  if (n <= 0) return S;
  const L = Math.min(Math.max(halfWidth, 0.6), 1.5);
  const p = [0, 0];
  let i = 0;
  put(S, i++, 0, 0.02, 1, 1);
  while (i < n) {
    const s = rand() < 0.5 ? -1 : 1;
    if (rand() < 0.06) {
      put(S, i++, (rand() * 2 - 1) * L, (rand() * 2 - 1) * 0.9, 0.2, 0);
      continue;
    }
    const t = Math.pow(rand(), 0.85);
    bez2(s * 0.95 * L, 0.5, s * 0.45 * L, -0.6, s * 0.09, 0.02, t, p);
    const sp = 0.075 * (1 - t) + 0.012;
    put(S, i++, p[0] + gauss(rand) * sp, p[1] + gauss(rand) * sp, 0.3 + 0.7 * Math.pow(t, 1.2), 0);
  }
  return S;
}

/**
 * Flow: 7 streams per side. Left half Bézier (−L, k·0.17) → (−0.35L, k·0.17) →
 * (−0.25L, 0) → (0, 0); right half mirrored with k·0.19. Spread
 * 0.008 + 0.012·|x|/L, brightest at the centre. 6 % sit at the convergence
 * point. One indigo particle at the centre.
 */
export function flow(n: number, halfWidth = 1, rand: Rand = Math.random): ShapeSet {
  const S = mk(n);
  if (n <= 0) return S;
  const L = Math.min(Math.max(halfWidth, 0.6), 1.5) * 0.95;
  const p = [0, 0];
  let i = 0;
  put(S, i++, 0, 0, 1, 1);
  while (i < n) {
    if (rand() < 0.06) {
      put(S, i++, gauss(rand) * 0.03, gauss(rand) * 0.03, 1, 0);
      continue;
    }
    const k = Math.floor(rand() * 7) - 3;
    const t = rand();
    if (rand() < 0.5) bez3(-L, k * 0.17, -L * 0.35, k * 0.17, -L * 0.25, 0, 0, 0, t, p);
    else bez3(0, 0, L * 0.25, 0, L * 0.35, k * 0.19, L, k * 0.19, t, p);
    const sp = 0.008 + (0.012 * Math.abs(p[0])) / L;
    put(S, i++, p[0] + gauss(rand) * sp, p[1] + gauss(rand) * sp, 0.3 + 0.7 * Math.exp(-Math.pow(p[0] / (0.6 * L), 2)), 0);
  }
  return S;
}

function segDist(px: number, py: number, ax: number, ay: number, bx: number, by: number) {
  const dx = bx - ax, dy = by - ay;
  const t = clamp(((px - ax) * dx + (py - ay) * dy) / (dx * dx + dy * dy), 0, 1);
  return Math.hypot(px - (ax + t * dx), py - (ay + t * dy));
}

const CRACK: ReadonlyArray<readonly [number, number]> = [
  [0.02, -0.78], [-0.07, -0.4], [0.06, -0.15], [-0.05, 0.15], [0.07, 0.42], [0, 0.78],
];

/**
 * Heal: a disc lit from the lower left with a vertical crack.
 * Returns [open, closed]: in `open` the crack particles have scattered to the
 * edge of the scene; in `closed` they are back in the crack, in indigo.
 * Both sets have the same length and particle order, so a scene can blend
 * from one to the other.
 */
export function heal(n: number, rand: Rand = Math.random): [ShapeSet, ShapeSet] {
  const A = mk(n), B = mk(n);
  const Lx = -0.55, Ly = 0.55, Lz = 0.62, ln = Math.hypot(Lx, Ly, Lz);
  let i = 0;
  while (i < n) {
    const a = rand() * TAU, r = 0.72 * Math.sqrt(rand());
    const x = Math.cos(a) * r, y = Math.sin(a) * r;
    const nx = x / 0.72, ny = y / 0.72, nz = Math.sqrt(Math.max(0, 1 - nx * nx - ny * ny));
    const lam = Math.max(0, (nx * Lx + ny * Ly + nz * Lz) / ln);
    if (rand() > 0.3 + 0.7 * lam) continue;
    let d = 9;
    for (let k = 0; k < CRACK.length - 1; k++) {
      d = Math.min(d, segDist(x, y, CRACK[k][0], CRACK[k][1], CRACK[k + 1][0], CRACK[k + 1][1]));
    }
    const w = 0.15 + 0.85 * lam;
    if (d < 0.055) {
      put(B, i, x, y, 1, 1);
      const ra = rand() * TAU, rr = 0.85 + rand() * 0.2;
      put(A, i, Math.cos(ra) * rr, Math.sin(ra) * rr, 0.25, 0);
    } else {
      put(A, i, x, y, w, 0);
      put(B, i, x, y, w, 0);
    }
    i++;
  }
  return [A, B];
}
