// Unit tests for the shape generators. Run with: npm test (Vitest).
import { test } from 'vitest';
import assert from 'node:assert/strict';
import { ring, handoff, flow, heal, type ShapeSet } from './motifs.ts';
import { rimShape, iconShape, dotShape, spinShape, roundedBoxSdf, G, ICONS, type IconName } from './surfaceShapes.ts';

/** Deterministic PRNG so failures are reproducible. */
function seeded(seed: number) {
  let s = seed;
  return () => (s = (s * 16807) % 2147483647) / 2147483647;
}

function checkSet(S: ShapeSet, n: number, label: string) {
  assert.equal(S.n, n, `${label}: n`);
  for (const arr of [S.x, S.y, S.w, S.c]) assert.equal(arr.length, n, `${label}: array length`);
  for (let i = 0; i < n; i++) {
    assert.ok(Number.isFinite(S.x[i]) && Number.isFinite(S.y[i]), `${label}: finite position at ${i}`);
    assert.ok(S.w[i] >= 0 && S.w[i] <= 1, `${label}: brightness in [0,1] at ${i}`);
    assert.ok(S.c[i] === 0 || S.c[i] === 1, `${label}: colour slot at ${i}`);
  }
}

function indigo(S: ShapeSet) {
  let k = 0;
  for (let i = 0; i < S.n; i++) k += S.c[i];
  return k;
}

for (const n of [1, 2, 137, 2200, 4500]) {
  test(`ring(${n}) returns exactly n valid particles with one indigo`, () => {
    const S = ring(n, seeded(n));
    checkSet(S, n, 'ring');
    assert.equal(indigo(S), 1);
    assert.equal(S.c[0], 1, 'indigo particle is index 0');
    assert.equal(S.x[0], 0);
    assert.equal(S.y[0], 0);
  });

  for (const ax of [0.8, 1.07, 2.4]) {
    test(`handoff(${n}, ${ax}) returns exactly n valid particles with one indigo`, () => {
      const S = handoff(n, ax, seeded(n + 1));
      checkSet(S, n, 'handoff');
      assert.equal(indigo(S), 1);
      assert.equal(S.c[0], 1);
      assert.ok(Math.abs(S.y[0] - 0.02) < 1e-6);
    });

    test(`flow(${n}, ${ax}) returns exactly n valid particles with one indigo`, () => {
      const S = flow(n, ax, seeded(n + 2));
      checkSet(S, n, 'flow');
      assert.equal(indigo(S), 1);
      assert.equal(S.c[0], 1);
    });
  }

  test(`heal(${n}) returns two aligned sets of n`, () => {
    const [A, B] = heal(n, seeded(n + 3));
    checkSet(A, n, 'heal open');
    checkSet(B, n, 'heal closed');
    assert.equal(indigo(A), 0, 'open disc has no indigo');
  });
}

test('ring is brightest toward the lower left', () => {
  const S = ring(4500, seeded(9));
  let ll = 0, llN = 0, ur = 0, urN = 0;
  for (let i = 1; i < S.n; i++) {
    if (S.x[i] < 0 && S.y[i] > 0) { ll += S.w[i]; llN++; }
    if (S.x[i] > 0 && S.y[i] < 0) { ur += S.w[i]; urN++; }
  }
  assert.ok(llN > urN, 'denser at lower left');
  assert.ok(ll / llN > ur / urN, 'brighter at lower left');
});

test('ring annulus radius is about 0.66', () => {
  const S = ring(4500, seeded(3));
  let sum = 0;
  for (let i = 1; i < S.n; i++) sum += Math.hypot(S.x[i], S.y[i]);
  const mean = sum / (S.n - 1);
  assert.ok(Math.abs(mean - 0.66) < 0.02, `mean radius ${mean}`);
});

test('heal closed set has an indigo crack', () => {
  const [, B] = heal(4500, seeded(5));
  assert.ok(indigo(B) > 20);
});

test('surface shapes produce finite targets', () => {
  const sets = [
    rimShape(352, 44, 10, seeded(1)),
    rimShape(400, 620, 20, seeded(2)),
    dotShape(16, 16, 4, seeded(3)),
    spinShape(18, 18),
    ...(Object.keys(ICONS) as IconName[]).map((k) => iconShape(20, k, seeded(4))),
  ];
  for (const S of sets) {
    assert.ok(S.n > 0);
    for (let i = 0; i < S.n; i++) {
      assert.ok(Number.isFinite(S.x[i]) && Number.isFinite(S.y[i]));
      assert.ok(S.w[i] >= 0 && S.w[i] <= 1);
    }
  }
});

test('rim spacing is about 3.3 px', () => {
  const S = rimShape(352, 44, 10, seeded(6));
  const perimeter = 2 * (352 + 44) - 8 * 10 + 2 * Math.PI * 10;
  assert.ok(Math.abs(S.n - perimeter / 3.3) <= 1, `${S.n} vs ${perimeter / 3.3}`);
});

test('roundedBoxSdf: negative inside, zero on the edge, positive outside, gradient points out', () => {
  const w = 400, h = 620, r = 20;
  assert.ok(roundedBoxSdf(200, 310, w, h, r) < -100, 'centre is deep inside');
  assert.ok(Math.abs(roundedBoxSdf(200, 0, w, h, r)) < 1e-9, 'top edge');
  assert.deepEqual([G.x, G.y], [0, -1]);
  assert.ok(Math.abs(roundedBoxSdf(0, 300, w, h, r)) < 1e-9, 'left edge');
  assert.deepEqual([G.x, G.y], [-1, 0]);
  assert.ok(roundedBoxSdf(-3, 300, w, h, r) > 0, 'outside');
  // Corner arc: the point at 45° on the lower-right arc is on the edge.
  const c = r * Math.SQRT1_2;
  assert.ok(Math.abs(roundedBoxSdf(w - r + c, h - r + c, w, h, r)) < 1e-9, 'corner arc');
  assert.ok(G.x > 0.7 && G.y > 0.7, 'corner gradient points out');
});

test('rim targets sit on the edge band, never inside the box', () => {
  for (const [w, h, r] of [[352, 44, 10], [400, 620, 20], [80, 30, 14]]) {
    const S = rimShape(w, h, r, seeded(w));
    const rr = Math.max(0, Math.min(r, w / 2 - 1, h / 2 - 1));
    for (let i = 0; i < S.n; i++) {
      const d = roundedBoxSdf(S.x[i], S.y[i], w, h, rr);
      assert.ok(d > -2.5 && d < 2.5, `${w}×${h}: target ${i} at distance ${d}`);
    }
  }
});

test('status dot is about 28 particles at 16 px', () => {
  const S = dotShape(16, 16, 2, seeded(7));
  assert.ok(S.n >= 26 && S.n <= 32, `dot n = ${S.n}`);
});
