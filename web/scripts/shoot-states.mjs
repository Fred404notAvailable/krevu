// Screenshots of the Workspace in four run states, with the live particle count at each.
// Usage: npm run build && npx vite preview --port 4174, then
//        node scripts/shoot-states.mjs <baseUrl> <outDir> [label]
// Runs the installed Google Chrome through Playwright (no browser download).
import { chromium } from '@playwright/test';
import fs from 'node:fs';
import path from 'node:path';

const BASE = process.argv[2] || 'http://localhost:4174/';
const OUT = path.resolve(process.argv[3] || 'screenshots/density');
const LABEL = process.argv[4] || 'shot';
fs.mkdirSync(OUT, { recursive: true });

const browser = await chromium.launch({ channel: 'chrome' });
const results = [];

for (const [w, h] of [[1440, 900], [1920, 1080]]) {
  const ctx = await browser.newContext({ viewport: { width: w, height: h } });
  const page = await ctx.newPage();
  const errors = [];
  page.on('console', (m) => { if (m.type() === 'error') errors.push(m.text()); });
  await page.addInitScript(() => {
    localStorage.setItem('krevu.session', JSON.stringify({ userId: 'u_dev', email: 'dev@krevu.ai', name: 'Dev Krevu' }));
    // Slow enough to catch each state, fast enough to finish.
    localStorage.setItem('krevu.dev.speed', '0.5');
  });
  const particles = () => page.evaluate(() => [...document.querySelectorAll('canvas[data-particles]')].reduce((a, c) => a + Number(c.dataset.particles), 0));
  // Rims only: ParticleRim is the one surface that sets an inline corner radius.
  const rims = () => page.evaluate(() => [...document.querySelectorAll('.p-host')].filter((h) => h.style.borderRadius).filter((h) => {
    const r = h.getBoundingClientRect();
    return r.width >= 40 && r.height >= 24 && r.bottom > 0 && r.right > 0 && r.top < innerHeight && r.left < innerWidth;
  }).length);
  const shot = async (state) => {
    await page.waitForTimeout(900); // let rims and clusters form
    const file = `${LABEL}-${state}-${w}.png`;
    await page.screenshot({ path: path.join(OUT, file) });
    results.push({ size: `${w}×${h}`, state, particles: await particles(), visibleRims: await rims(), file });
  };

  await page.goto(BASE + 'setup');
  await page.locator('#model-key').fill('sk-test-local-0000');
  await page.getByRole('button', { name: 'Save key' }).click();
  await page.getByRole('button', { name: 'Use demo project' }).click();
  await page.getByText('Docker is running.').waitFor();
  await page.getByRole('button', { name: 'Finish setup' }).click();
  await page.getByRole('group', { name: 'Example prompts' }).getByRole('button', { name: 'Build a REST API with auth' }).click();

  const gate = page.getByTestId('gate-card');
  await gate.filter({ hasText: 'Approve the plan?' }).waitFor();
  await shot('gate');

  await gate.getByRole('button', { name: /^Approve plan/ }).click();
  // The Build step of the pipeline strip (or the dbDev node of the M1 pipeline column).
  await page.waitForFunction(() => (document.querySelector('[data-step="build"]') ?? document.querySelector('[data-agent="dbDev"]'))?.getAttribute('data-state') === 'running', null, { timeout: 30000 });
  await page.waitForTimeout(1200);
  await shot('building');

  await page.getByTestId('heal-card').waitFor({ timeout: 60000 });
  // Let the diff settle on the proposed patch (Monaco computes diffs in a worker).
  await page.getByText(/Proposed patch, attempt/).waitFor({ timeout: 30000 }).catch(() => {});
  await page.waitForTimeout(600);
  await shot('tests-failing');

  await gate.filter({ hasText: 'Approve the changes?' }).waitFor({ timeout: 60000 });
  await gate.getByRole('button', { name: /^Approve changes/ }).click();
  await page.getByTestId('finished-card').waitFor();
  await shot('finished');

  if (errors.length) console.log(`${w}: console errors`, errors);
  await ctx.close();
}

await browser.close();
console.table(results.map((r) => ({ size: r.size, state: r.state, particles: r.particles, visibleRims: r.visibleRims })));
fs.writeFileSync(path.join(OUT, `${LABEL}-counts.json`), JSON.stringify(results, null, 2));
