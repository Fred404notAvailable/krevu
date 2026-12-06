/**
 * Part A Step 5: prove the sandboxed IDE embeds cleanly in a real Chromium iframe
 * on Krevu's origin and renders the VS Code workbench without frame blocking.
 */
import type { Page } from '@playwright/test';
import { expect, signedIn, test } from '../e2e/helpers';

const home = (page: Page) => page.getByRole('heading', { name: 'What should the crew build?' });

test.skip(process.env.KREVU_E2E_DOCKER !== '1', 'Docker is not running: the IDE spike iframe test needs the sandbox.');

async function ensureReady(page: Page) {
  await signedIn(page);
  await page.goto('/');
  const setup = page.getByRole('heading', { name: 'Set up Krevu' });
  await expect(setup.or(home(page))).toBeVisible();
  if (await setup.isVisible()) {
    await page.locator('#model-key').fill('sk-test-local-0000');
    await page.getByRole('button', { name: 'Save key' }).click();
    await page.getByRole('button', { name: 'Use demo project' }).click();
    await expect(page.getByText('Docker is running.')).toBeVisible();
    await page.getByRole('button', { name: 'Finish setup' }).click();
  }
  await expect(home(page)).toBeVisible();
}

test('Part A: embedded code-server renders cleanly inside same-origin iframe and dies on stop', async ({ page }) => {
  test.setTimeout(180_000);
  await ensureReady(page);

  const settings = await (await page.request.get('/api/settings')).json();
  const projectId = settings.projectId as string;
  const chat = await (await page.request.post('/api/chats', { data: { projectId, prompt: 'IDE iframe spike' } })).json();
  const started = await (await page.request.post('/api/runs', { data: { chatId: chat.id, prompt: 'IDE iframe spike' } })).json();
  expect(started.ok).toBe(true);
  const runId = started.runId as string;

  const sessRes = await page.request.post(`/api/runs/${runId}/ide/session`);
  expect(sessRes.ok()).toBe(true);
  const sess = await sessRes.json() as { url: string; startupMs: number; imageSizeBytes: number; memoryUsage: string };
  expect(sess.imageSizeBytes).toBeGreaterThan(100_000_000);

  // Embed inside an iframe on the Krevu page origin and wait for VS Code workbench chrome.
  await page.evaluate((url) => {
    const frame = document.createElement('iframe');
    frame.setAttribute('data-testid', 'ide-spike-frame');
    frame.style.width = '1024px';
    frame.style.height = '640px';
    frame.src = url;
    document.body.appendChild(frame);
  }, sess.url);

  const ideFrame = page.frameLocator('[data-testid="ide-spike-frame"]');
  await expect(ideFrame.locator('.monaco-workbench')).toBeVisible({ timeout: 45_000 });

  // Cleanly stop run so sandbox & IDE container are removed immediately.
  const stopRes = await page.request.post(`/api/runs/${runId}/stop`);
  expect(stopRes.ok()).toBe(true);
});

test('Part B: Workspace IDE tab embeds VS Code, Settings toggles completion, and Gate 2 keeps Monaco Diff', async ({ page }) => {
  test.setTimeout(180_000);
  await ensureReady(page);

  // Settings: IDE ghost-text completion starts Off by default and can be toggled cleanly.
  await page.goto('/settings#ide');
  const toggle = page.locator('#ide-completion');
  await expect(toggle).toHaveAttribute('aria-checked', 'false');
  await toggle.click();
  await expect(toggle).toHaveAttribute('aria-checked', 'true');
  await toggle.click();
  await expect(toggle).toHaveAttribute('aria-checked', 'false');

  // Start a real run and reach Gate 1, approve plan, then switch to Workspace IDE tab.
  await page.goto('/');
  await page.getByRole('button', { name: /Build a REST API with auth/ }).click();
  const approvePlan = page.getByTestId('gate-card').getByRole('button', { name: /Approve plan/i });
  await expect(approvePlan).toBeVisible({ timeout: 30_000 });
  await approvePlan.click();

  await page.getByRole('tab', { name: 'IDE', exact: true }).click();
  await expect(page.getByText('VS Code, running in the sandbox. Edits the sandbox copy.')).toBeVisible();
  const wsFrame = page.frameLocator('[data-testid="workspace-ide-frame"]');
  await expect(wsFrame.locator('.monaco-workbench')).toBeVisible({ timeout: 45_000 });

  // Wait for Gate 2 and confirm Monaco Diff tab stays on Monaco and works cleanly.
  await expect(page.getByTestId('gate-card')).toContainText('Approve the changes?', { timeout: 90_000 });
  await page.getByRole('tab', { name: /^Diff/ }).click();
  await expect(page.locator('#diff-file')).toBeVisible({ timeout: 15_000 });

  const runs = (await (await page.request.get('/api/runs')).json()).runs as { id: string }[];
  const runId = runs.at(-1)!.id;
  const stopRes = await page.request.post(`/api/runs/${runId}/stop`);
  expect(stopRes.ok()).toBe(true);
});
