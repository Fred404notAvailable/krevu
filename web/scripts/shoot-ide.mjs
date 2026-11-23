// Screenshots of the IDE (/ide) with a file open mid-run, and while a test is failing.
// Usage: npm run build && npx vite preview --port 4173, then
//        node scripts/shoot-ide.mjs <baseUrl> <outDir> [label]
import { chromium } from '@playwright/test';
import fs from 'node:fs';
import path from 'node:path';

const BASE = process.argv[2] || 'http://localhost:4173/';
const OUT = path.resolve(process.argv[3] || 'screenshots/ide');
const LABEL = process.argv[4] || 'shot';
fs.mkdirSync(OUT, { recursive: true });

const browser = await chromium.launch({ channel: 'chrome' });
for (const [w, h] of [[1440, 900], [1920, 1080]]) {
  const ctx = await browser.newContext({ viewport: { width: w, height: h } });
  const page = await ctx.newPage();
  const errors = [];
  page.on('console', (m) => { if (m.type() === 'error') errors.push(m.text()); });
  await page.addInitScript(() => {
    localStorage.setItem('krevu.session', JSON.stringify({ userId: 'u_dev', email: 'dev@krevu.ai', name: 'Dev Krevu' }));
    localStorage.setItem('krevu.dev.speed', '1.5');
  });
  await page.goto(BASE + 'setup');
  await page.locator('#model-key').fill('sk-test-local-0000');
  await page.getByRole('button', { name: 'Save key' }).click();
  await page.getByRole('button', { name: 'Use demo project' }).click();
  await page.getByText('Docker is running.').waitFor();
  await page.getByRole('button', { name: 'Finish setup' }).click();
  await page.getByRole('group', { name: 'Example prompts' }).getByRole('button', { name: 'Build a REST API with auth' }).click();
  await page.getByTestId('gate-card').getByRole('button', { name: /^Approve plan/ }).click();

  await page.goto(BASE + 'ide');
  await page.getByRole('list', { name: 'Files' }).getByRole('button', { name: 'server.ts' }).click();
  await page.getByTestId('code-editor').waitFor();
  await page.waitForTimeout(1200);
  await page.screenshot({ path: path.join(OUT, `${LABEL}-editing-${w}.png`) });

  // Wait for the first failing test (the run keeps going while the IDE is open).
  await page.waitForFunction(() => /fail/i.test(document.body.innerText) && !!document.querySelector('[data-testid="heal-card"]'), null, { timeout: 90000 });
  await page.waitForTimeout(1200);
  await page.screenshot({ path: path.join(OUT, `${LABEL}-tests-failing-${w}.png`) });
  if (errors.length) console.log(`${w}: console errors`, errors);
  await ctx.close();
}
await browser.close();
console.log('saved to', OUT);
