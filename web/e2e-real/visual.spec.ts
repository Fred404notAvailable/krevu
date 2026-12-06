/**
 * Phase 7 Step 5, test 15, against the real API (playwright.real.config.ts): a run on a web project reaches Gate 2
 * with the Visual check filled. The project names its dev server in .krevu/sandbox.json, so the scripted run (the
 * same story as the other tests) gets a real visual check: the dev server in the sandbox, the approved Playwright
 * MCP server in the browser sidecar, three screenshots fetched through the run-files endpoint.
 */
import { mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import type { Page } from '@playwright/test';
import { approvePlan, expect, gate, signedIn, test } from '../e2e/helpers';

test.skip(process.env.KREVU_E2E_DOCKER !== '1', 'Docker is not running: the real-API tests need the sandbox.');

const PAGE = '<!doctype html><html><head><title>Krevu bakery</title><meta name="viewport" content="width=device-width"></head>'
  + '<body style="margin:0;font-family:sans-serif"><h1>Fresh bread daily</h1><p>Open 7 to 7.</p></body></html>\n';
const SERVE = "import http from 'node:http';\nimport { readFileSync } from 'node:fs';\n"
  + "http.createServer((q, s) => { s.setHeader('content-type', 'text/html'); s.end(readFileSync('web/index.html')); }).listen(4173, '127.0.0.1');\n";

/** The demo project's files, plus a page and the dev server that serves it. */
function webProject(): string {
  const dir = path.join(os.tmpdir(), `krevu-e2e-web-${process.pid}-${Date.now()}`);
  const demo = JSON.parse(readFileSync(path.resolve('../contracts/demo-project.json'), 'utf8')) as Record<string, string>;
  for (const [p, content] of Object.entries({
    ...demo,
    'web/index.html': PAGE,
    'web/serve.mjs': SERVE,
    '.krevu/sandbox.json': JSON.stringify({ serve: 'node web/serve.mjs', port: 4173 }, null, 2) + '\n',
  })) {
    mkdirSync(path.dirname(path.join(dir, p)), { recursive: true });
    writeFileSync(path.join(dir, p), content);
  }
  return dir;
}

async function ready(page: Page) {
  await signedIn(page);
  await page.goto('/');
  const home = page.getByRole('heading', { name: 'What should the crew build?' });
  const setup = page.getByRole('heading', { name: 'Set up Krevu' });
  await expect(setup.or(home)).toBeVisible();
  if (await setup.isVisible()) {
    await page.locator('#model-key').fill('sk-test-local-0000');
    await page.getByRole('button', { name: 'Save key' }).click();
    await page.getByRole('button', { name: 'Use demo project' }).click();
    await expect(page.getByText('Docker is running.')).toBeVisible();
    await page.getByRole('button', { name: 'Finish setup' }).click();
  }
  await expect(home).toBeVisible();
}

test('7. a web project reaches Gate 2 with three screenshots and the Visual check filled', async ({ page }) => {
  test.setTimeout(300_000);
  await ready(page);
  const before = (await (await page.request.get('/api/settings')).json()).projectId as string;
  const folder = webProject();
  try {
    const project = await page.request.post('/api/projects', { data: { folder } });
    expect(project.ok()).toBe(true);
    const projectId = (await project.json()).id as string;
    expect((await page.request.patch('/api/settings', { data: { projectId } })).ok()).toBe(true);
    await page.reload();
    await expect(page.getByRole('heading', { name: 'What should the crew build?' })).toBeVisible();

    await page.locator('#first-prompt').fill('Build a REST API with auth (web project)');
    await page.keyboard.press('Enter');
    await expect(gate(page)).toContainText('Approve the plan?');
    await approvePlan(page);
    await expect(gate(page)).toContainText('Approve the changes?', { timeout: 240_000 });

    const visual = gate(page).getByTestId('visual-check');
    await expect(visual.getByTestId('visual-shot')).toHaveCount(3);
    for (const w of [390, 768, 1280]) {
      const img = visual.getByRole('img', { name: `The page at ${w} px` });
      await expect(img).toBeVisible();
      // Fetched with the web app's header and shown as an object URL, and really drawn.
      expect(await img.getAttribute('src')).toMatch(/^blob:/);
      await expect.poll(() => img.evaluate((i: HTMLImageElement) => i.naturalWidth)).toBeGreaterThan(0);
    }
    const facts = visual.getByTestId('visual-facts');
    await expect(facts).toContainText('HTTP 200');
    await expect(facts.locator('[data-ok="true"]')).toHaveCount(5);
    await expect(visual.getByTestId('visual-open')).toHaveCount(0);

    // A bare request for a screenshot, without the web app's header, is refused.
    const runs = (await (await page.request.get('/api/runs')).json()).runs as { id: string; prompt: string }[];
    const run = runs.find((r) => r.prompt === 'Build a REST API with auth (web project)')!;
    const events = ((await (await page.request.get(`/api/runs/${run.id}/events`)).json()).events as { event: { type: string; payload: { shots?: { fileId: string }[] } } }[]).map((e) => e.event);
    const shot = events.filter((e) => e.type === 'visual.finished').at(-1)!.payload.shots![0].fileId;
    expect((await page.request.get(`/api/runs/${run.id}/files/${shot}`)).status()).toBe(403);
    expect((await page.request.get(`/api/runs/${run.id}/files/${shot}`, { headers: { 'X-Krevu-Client': 'web' } })).status()).toBe(200);

    await page.getByRole('button', { name: 'Stop', exact: true }).click();
    await expect(page.getByTestId('status-chip')).toContainText(/Stopped|Failed/, { timeout: 30_000 });
  } finally {
    await page.request.patch('/api/settings', { data: { projectId: before } });
    rmSync(folder, { recursive: true, force: true });
  }
});
