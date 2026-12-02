// Acceptance checks for the density fix (docs/krevu-m1-density-fix-prompt.md).
import type { Page } from '@playwright/test';
import { approvePlan, expect, gate, particles, ready, startExample, test } from './helpers';

/** Rims that are on screen (ParticleRim is the one surface with an inline corner radius). */
const visibleRims = (page: Page) => page.evaluate(() => [...document.querySelectorAll<HTMLElement>('.p-host')]
  .filter((h) => h.style.borderRadius)
  .filter((h) => { const r = h.getBoundingClientRect(); return r.width >= 40 && r.height >= 24 && r.bottom > 0 && r.top < innerHeight && r.right > 0 && r.left < innerWidth; }).length);

/** Workspace text larger than 16 px (the empty-state headline is the one exception). */
const oversizedText = (page: Page) => page.evaluate(() => {
  const out: string[] = [];
  const walker = document.createTreeWalker(document.querySelector('#main') ?? document.body, NodeFilter.SHOW_TEXT);
  for (let n = walker.nextNode(); n; n = walker.nextNode()) {
    const el = n.parentElement;
    if (!el || !n.textContent?.trim() || el.closest('#empty-title')) continue;
    const r = el.getBoundingClientRect();
    if (!r.width || !r.height) continue;
    if (parseFloat(getComputedStyle(el).fontSize) > 16.01) out.push(`${n.textContent.trim().slice(0, 30)} (${getComputedStyle(el).fontSize})`);
  }
  return out;
});

/** Martian Mono only on the wordmark, pane labels, code, paths, the terminal, numbers and timestamps. */
const monoOutsideAllowed = (page: Page) => page.evaluate(() => {
  const out: string[] = [];
  const walker = document.createTreeWalker(document.querySelector('#main') ?? document.body, NodeFilter.SHOW_TEXT);
  for (let n = walker.nextNode(); n; n = walker.nextNode()) {
    const el = n.parentElement;
    if (!el || !n.textContent?.trim()) continue;
    if (!/Martian/.test(getComputedStyle(el).fontFamily)) continue;
    if (el.closest('.font-mono, .pane-label, code, kbd, pre, .monaco-editor, [role="log"]')) continue;
    out.push(n.textContent.trim().slice(0, 30));
  }
  return out;
});

const selectedTab = (page: Page, list: string) => page.getByRole('tablist', { name: list }).getByRole('tab', { selected: true });

test('the layout follows the run state, with at most 3 rims and calm type', async ({ page }) => {
  await ready(page, 0.4);
  await startExample(page);
  await page.waitForTimeout(900);

  // Waiting for approval: Plan tab, terminal a bar, gate card pinned.
  await expect(selectedTab(page, 'Editor views')).toHaveText('Plan');
  await expect(page.getByTestId('terminal-bar')).toBeVisible();
  expect(await visibleRims(page)).toBeLessThanOrEqual(3);
  expect(await oversizedText(page)).toEqual([]);
  expect(await monoOutsideAllowed(page)).toEqual([]);
  const gateParticles = await particles(page);
  // Before the fix this state had 5,915 live particles at 1440×900.
  expect(gateParticles).toBeLessThan(4000);

  // Manual resizing still works: the run panel handle moves with the keyboard.
  const handle = page.getByRole('separator', { name: 'Resize the run panel' });
  const before = Number(await handle.getAttribute('aria-valuenow'));
  await handle.focus();
  await page.keyboard.press('ArrowLeft');
  await page.keyboard.press('ArrowLeft');
  await expect.poll(async () => Number(await handle.getAttribute('aria-valuenow'))).toBeGreaterThan(before);

  // Building: the editor follows the file being written; terminal still a bar.
  await approvePlan(page);
  await expect(page.locator('[data-step="developer"]')).toHaveAttribute('data-state', 'running');
  await expect(selectedTab(page, 'Editor views')).toHaveText(/Editor/);
  await expect(page.getByTestId('code-editor')).toHaveAttribute('data-path', /src\//);
  await expect(page.getByTestId('terminal-bar')).toBeVisible();
  expect(await visibleRims(page)).toBeLessThanOrEqual(3);

  // Tests failing: the terminal opens by itself on Tests, the diff shows the patch,
  // and only the failing test's name and the error's first line are red.
  await expect(page.getByTestId('heal-card')).toBeVisible({ timeout: 30_000 });
  await expect(page.getByTestId('terminal-bar')).toHaveCount(0);
  await expect(selectedTab(page, 'Terminal views')).toHaveText(/Tests/);
  await expect(selectedTab(page, 'Editor views')).toHaveText(/Diff/);
  await expect(page.locator('#diff-file')).toHaveValue('src/users.ts');
  const red = await page.evaluate(() => {
    const term = document.querySelector('section[aria-labelledby="pane-terminal"]');
    return [...(term?.querySelectorAll<HTMLElement>('*') ?? [])]
      .filter((e) => getComputedStyle(e).color === 'rgb(248, 113, 113)' && e.childNodes.length && [...e.childNodes].some((c) => c.nodeType === 3 && c.textContent?.trim()))
      .map((e) => e.textContent?.trim() ?? '');
  });
  expect(red.length).toBeGreaterThan(0);
  for (const t of red) expect(t, t).toMatch(/^(✗ )?users\.delete$|^TypeError: Cannot read properties of undefined/);
  expect(await visibleRims(page)).toBeLessThanOrEqual(3);

  // Finished: summary card and diff, terminal one bar, pipeline one line, feed folded.
  await expect(gate(page)).toContainText('Approve the changes?', { timeout: 30_000 });
  await gate(page).getByRole('button', { name: /^Approve changes/ }).click();
  const done = page.getByTestId('finished-card');
  await expect(done).toBeVisible();
  await expect(selectedTab(page, 'Editor views')).toHaveText(/Diff/);
  await expect(page.getByTestId('terminal-bar')).toContainText('5 of 5 tests passing');
  await expect(page.getByTestId('pipeline-strip')).toContainText(/7 of 7 steps done · \d+ s/);
  await expect(page.getByRole('button', { name: /^Activity/ })).toHaveAttribute('aria-expanded', 'false');
  await page.waitForTimeout(600);
  expect(await visibleRims(page)).toBeLessThanOrEqual(3);
  expect(await oversizedText(page)).toEqual([]);
  expect(await monoOutsideAllowed(page)).toEqual([]);
  // "Done" appears in the top bar chip and in the summary card, nowhere else.
  const doneWords = await page.evaluate(() => {
    const out: string[] = [];
    const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
    for (let n = walker.nextNode(); n; n = walker.nextNode()) if (n.textContent?.trim() === 'Done' && (n.parentElement?.getBoundingClientRect().width ?? 0) > 0) out.push(n.parentElement?.closest('[data-testid]')?.getAttribute('data-testid') ?? 'elsewhere');
    return out;
  });
  expect(doneWords.sort()).toEqual(['finished-card', 'status-chip']);
});

test('Ctrl J toggles the terminal; the rail is icons only below 1500 px', async ({ page }) => {
  await ready(page);
  await startExample(page);
  await expect(page.getByTestId('terminal-bar')).toBeVisible();
  await page.keyboard.press('Control+j');
  await expect(page.getByRole('log', { name: 'Run logs' })).toBeVisible();
  await page.keyboard.press('Control+j');
  await expect(page.getByTestId('terminal-bar')).toBeVisible();
  const rail = page.getByRole('navigation', { name: 'Main' });
  expect((await rail.boundingBox())?.width).toBe(56);
  await page.setViewportSize({ width: 1600, height: 900 });
  await expect.poll(async () => (await rail.boundingBox())?.width).toBe(200);
});

test('the folder dialog takes only a path and names the project after its last folder', async ({ page }) => {
  await ready(page);
  await page.getByRole('button', { name: 'Open an existing folder' }).click();
  const dialog = page.getByRole('dialog', { name: 'Open an existing folder' });
  await dialog.locator('#open-folder').fill('jiopipjpj[');
  await dialog.getByRole('button', { name: 'Open folder' }).click();
  await expect(dialog.getByText('That is not a folder path.')).toBeVisible();
  await dialog.locator('#open-folder').fill('~/code/shop-api');
  await expect(dialog.getByText('~/code/shop-api')).toBeVisible();
  await dialog.getByRole('button', { name: 'Open folder' }).click();
  await expect(dialog).toHaveCount(0);
  await expect(page.getByRole('button', { name: /shop-api, switch project/ })).toBeVisible();
});
