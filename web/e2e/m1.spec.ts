import fs from 'node:fs';
import path from 'node:path';
import { approvePlan, completeSetup, expect, gate, healTitles, noHorizontalScroll, particles, ready, recordHealTitles, signedIn, speed, startExample, test } from './helpers';

const shots = path.resolve('screenshots/m1');
fs.mkdirSync(shots, { recursive: true });

test('1. fresh profile: sign in, setup in 3 steps, then the empty Workspace', async ({ page, errors }) => {
  await speed(page, 0.1);
  await page.goto('/');
  await expect(page).toHaveURL(/\/login$/);
  await page.keyboard.press('Escape'); // skip the intro
  await page.locator('#email').fill('dev@krevu.ai');
  await page.locator('#password').fill('secret123');
  await page.getByRole('button', { name: 'Sign in', exact: true }).click();
  await expect(page).toHaveURL(/\/setup$/, { timeout: 10_000 });
  await expect(page.getByRole('heading', { name: 'Add a model key' })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Choose a project folder' })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Check Docker' })).toBeVisible();
  await page.locator('#model-key').fill('sk-test-local-0000');
  await page.getByRole('button', { name: 'Test' }).click();
  await expect(page.getByText('Key works.')).toBeVisible();
  await page.getByRole('button', { name: 'Save key' }).click();
  await page.getByRole('button', { name: 'Use demo project' }).click();
  await expect(page.getByText('Docker is running.')).toBeVisible();
  await page.getByRole('button', { name: 'Finish setup' }).click();
  await expect(page).toHaveURL(/\/$/);
  await expect(page.getByRole('heading', { name: 'What should the crew build?' })).toBeVisible();
  await expect(page.getByRole('group', { name: 'Example prompts' }).getByRole('button')).toHaveCount(3);
  await expect(page.getByRole('button', { name: 'Open an existing folder' })).toBeVisible();
  expect(errors).toEqual([]);
});

test('2. a run from an example prompt plays the whole story', async ({ page }) => {
  await ready(page, 0.25);
  await startExample(page);
  await expect(page.getByRole('tabpanel')).toContainText('Plan: Build a REST API with auth');
  const rail = page.getByRole('navigation', { name: 'Main' });
  await expect(rail.getByRole('link', { name: /Chats.*1 waiting for you/ })).toBeVisible();
  await expect(rail.getByRole('link', { name: /Runs.*1 waiting for you/ })).toBeVisible();
  await page.screenshot({ path: path.join(shots, 'workspace-gate-open-1440.png') });

  await recordHealTitles(page);
  await approvePlan(page);
  // The Developer's subagents run in parallel: the strip shows Developer running, the graph (G) lists each subagent.
  await expect(page.locator('[data-step="developer"]')).toHaveAttribute('data-state', 'running');
  // All seven steps fit in the strip at 1440 px: nothing is clipped or runs into the Run panel.
  expect(await page.getByTestId('pipeline-strip').evaluate((el) => el.scrollWidth <= el.clientWidth + 1)).toBe(true);
  await page.locator('body').click({ position: { x: 5, y: 5 } });
  await page.keyboard.press('g');
  await expect(page.getByTestId('pipeline-graph')).toBeVisible();
  await expect.poll(() => page.evaluate(() => ['db', 'api_backend'].map((a) => document.querySelector(`[data-subagent="${a}"]`)?.getAttribute('data-state'))), { intervals: [50] })
    .toEqual(['running', 'running']);
  await page.keyboard.press('Escape');
  await expect(page.getByTestId('pipeline-graph')).toHaveCount(0);
  await page.screenshot({ path: path.join(shots, 'workspace-mid-run-1440.png') });

  // One test fails and heals on attempt 2 of 5.
  const heal = page.getByTestId('heal-card');
  await expect(heal).toContainText('users.delete expected 404', { timeout: 30_000 });
  await expect(heal.getByRole('button', { name: 'Stop healing' })).toBeVisible();
  await page.screenshot({ path: path.join(shots, 'workspace-failed-healing-1440.png') });

  await expect(gate(page)).toContainText('Approve the changes?', { timeout: 30_000 });
  // The heal card showed both attempts before the tests passed.
  expect(await healTitles(page)).toEqual(expect.arrayContaining(['Healing, attempt 1 of 5', 'Healing, attempt 2 of 5']));
  await expect(page.locator('[data-step="qa"]')).toHaveAttribute('data-state', 'done');
  await gate(page).getByRole('button', { name: /^Approve changes/ }).click();
  const done = page.getByTestId('finished-card');
  await expect(done).toContainText('Done');
  await expect(done).toContainText('5 of 5');
  await expect(page.getByTestId('status-chip')).toContainText('Done');
  await page.screenshot({ path: path.join(shots, 'workspace-finished-1440.png') });
});

test('3. reject with a reason: the plan is revised once and the gate re-opens', async ({ page }) => {
  await ready(page);
  await startExample(page);
  await gate(page).getByRole('button', { name: /^Reject/ }).click();
  await page.locator('#reject-reason').fill('Use sessions instead of JWT');
  await page.getByRole('button', { name: 'Send reason' }).click();
  await expect(gate(page)).toContainText('Approve the revised plan?');
  await expect(page.getByRole('tabpanel')).toContainText('Version 2');
  await expect(page.getByRole('tabpanel')).toContainText('Use sessions instead of JWT');
});

test('4. healing exhausted: Edit by hand, Retry with a hint and Roll back each work', async ({ page }) => {
  await ready(page);
  await page.goto('/settings#developer');
  await page.getByRole('switch', { name: 'Healing exhausted' }).click();
  await expect(page.getByRole('switch', { name: 'Healing exhausted' })).toHaveAttribute('aria-checked', 'true');
  const toHandback = async () => {
    await page.goto('/');
    await startExample(page);
    await approvePlan(page);
    const card = page.getByTestId('handback-card');
    await expect(card).toContainText("Couldn't fix this in 5 attempts.", { timeout: 30_000 });
    await expect(card.getByRole('button', { name: 'Edit by hand' })).toBeVisible();
    await expect(card.getByRole('button', { name: 'Retry with a hint' })).toBeVisible();
    await expect(card.getByRole('button', { name: 'Roll back' })).toBeVisible();
    return card;
  };
  const newRun = async () => {
    await page.keyboard.press('Control+k');
    await page.locator('#palette-input').fill('new run');
    await page.keyboard.press('Enter');
    await expect(page.getByRole('heading', { name: 'What should the crew build?' })).toBeVisible();
  };

  // Retry with a hint
  let card = await toHandback();
  await card.getByRole('button', { name: 'Retry with a hint' }).click();
  await page.locator('#hint').fill('Check that the user exists before reading its id');
  await page.getByRole('button', { name: 'Retry with this hint' }).click();
  await expect(gate(page)).toContainText('Approve the changes?', { timeout: 30_000 });

  // Edit by hand
  await newRun();
  card = await toHandback();
  await card.getByRole('button', { name: 'Edit by hand' }).click();
  const editor = page.getByTestId('code-editor');
  await expect(editor).toHaveAttribute('data-path', 'src/users.ts');
  await editor.locator('.view-lines').click();
  await page.keyboard.press('Control+End');
  await page.keyboard.type('\n// checked by hand');
  await expect(page.getByTestId('handback-card').getByRole('button', { name: 'Run tests again' })).toBeVisible({ timeout: 5000 });
  await page.getByTestId('handback-card').getByRole('button', { name: 'Run tests again' }).click();
  await expect(gate(page)).toContainText('Approve the changes?', { timeout: 30_000 });

  // Roll back
  await newRun();
  card = await toHandback();
  await card.getByRole('button', { name: 'Roll back' }).click();
  await expect(page.getByTestId('failed-card')).toContainText('Rolled back. Your files are as they were before this run.');
});

test('5. editing a file mid-run pauses it, records the edit, and Resume continues from it', async ({ page }) => {
  await ready(page, 0.6);
  await startExample(page);
  await approvePlan(page);
  // While building, the editor follows the file being written; opening a file yourself stops that.
  await page.keyboard.press('Control+k');
  await page.locator('#palette-input').fill('src/server.ts');
  await page.keyboard.press('Enter');
  const editor = page.getByTestId('code-editor');
  await expect(editor).toHaveAttribute('data-path', 'src/server.ts');
  await editor.locator('.view-lines').click();
  await page.keyboard.press('Control+End');
  await page.keyboard.type('\n// my change');
  await expect(page.getByTestId('paused-card')).toContainText('Paused because you edited src/server.ts.', { timeout: 15_000 });
  await expect(page.getByRole('list', { name: 'Activity' }).getByText('You edited server.ts')).toBeVisible();
  await expect(page.getByTestId('status-chip')).toContainText('Paused');
  await page.getByTestId('paused-card').getByRole('button', { name: 'Resume' }).click();
  await expect(page.getByRole('list', { name: 'Activity' }).getByText('Continuing from your edit to src/server.ts.')).toBeVisible();
  await expect(gate(page)).toContainText('Approve the changes?', { timeout: 60_000 });
  // The API developer kept your version instead of writing src/server.ts: open its steps in the feed.
  const collapsedApi = page.getByRole('list', { name: 'Activity' }).getByRole('button', { name: /^API developer/, expanded: false });
  for (let i = 0; i < 6 && (await collapsedApi.count()) > 0; i++) await collapsedApi.first().click();
  await expect(page.getByRole('list', { name: 'Activity' }).getByText('Kept your version of src/server.ts.')).toBeVisible();
  await page.getByRole('tab', { name: 'Editor', exact: true }).click();
  await page.getByRole('tab', { name: 'server.ts' }).click();
  await expect(page.getByTestId('code-editor')).toContainText('// my change');
});

test('6. reload mid-run: the chat is in Recent chats, opens with its state, and continues', async ({ page }) => {
  await ready(page, 0.6);
  await startExample(page);
  await approvePlan(page);
  await expect(page.locator('[data-step="developer"]')).toHaveAttribute('data-state', 'running');
  await page.reload();
  await page.goto('/chats');
  const row = page.getByTestId('chat-row').filter({ hasText: 'Build a REST API with auth' });
  await expect(row).toContainText('Running');
  await page.screenshot({ path: path.join(shots, 'recent-chats-1440.png') });
  await row.getByRole('button', { name: /^Build a REST API with auth/ }).click();
  await expect(page).toHaveURL(/\/$/);
  await expect(page.getByTestId('status-chip')).toContainText(/Running|Healing|Needs you/);
  await expect(page.locator('[data-step="architect"]')).toHaveAttribute('data-state', 'done');
  await expect(gate(page)).toContainText('Approve the changes?', { timeout: 60_000 });
  await gate(page).getByRole('button', { name: /^Approve changes/ }).click();
  await expect(page.getByTestId('finished-card')).toBeVisible();
  // Continuing: the next message starts a follow-up run in the same chat.
  await page.locator('#run-prompt').fill('Add a test for listing users');
  await page.keyboard.press('Enter');
  await expect(gate(page)).toContainText('Approve the plan?', { timeout: 30_000 });
  await expect(page.getByRole('list', { name: 'Activity' }).getByText('Add a test for listing users')).toBeVisible();
});

test('7. command palette: Ctrl K, type "chat", open a recent chat with the keyboard only', async ({ page }) => {
  await ready(page);
  await startExample(page);
  await page.keyboard.press('Control+k');
  await page.locator('#palette-input').fill('new run');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { name: 'What should the crew build?' })).toBeVisible();

  await page.keyboard.press('Control+k');
  const input = page.locator('#palette-input');
  await expect(input).toBeFocused();
  await page.keyboard.type('chat');
  // Every key lands in the palette, none in the prompt box behind it.
  await expect(input).toHaveValue('chat');
  await expect(page.locator('#first-prompt')).toHaveValue('');
  await expect(page.getByRole('option', { selected: true })).toContainText('Open recent chat');
  await page.screenshot({ path: path.join(shots, 'command-palette-1440.png') });
  await page.keyboard.press('Enter');
  await expect(page.getByRole('option', { selected: true })).toContainText('Build a REST API with auth');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('dialog', { name: 'Command palette' })).toHaveCount(0);
  await expect(gate(page)).toContainText('Approve the plan?');
  await expect(page.getByRole('button', { name: /Chat: Build a REST API with auth/ })).toBeVisible();
});

test('8. keyboard: Escape closes the drawer and the palette; controls show focus rings', async ({ page }) => {
  await ready(page);
  await startExample(page);
  await page.goto('/chats');
  await expect(page.getByTestId('chats-drawer')).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(page).toHaveURL(/\/$/);
  await page.keyboard.press('Control+k');
  await expect(page.getByRole('dialog', { name: 'Command palette' })).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(page.getByRole('dialog', { name: 'Command palette' })).toHaveCount(0);
  // Tab through the first 40 stops: each focused control has a visible 2 px outline.
  await page.locator('body').click({ position: { x: 5, y: 5 } });
  const missing: string[] = [];
  for (let i = 0; i < 40; i++) {
    await page.keyboard.press('Tab');
    const r = await page.evaluate(() => {
      const el = document.activeElement as HTMLElement | null;
      if (!el || el === document.body) return null;
      const cs = getComputedStyle(el);
      return { name: el.getAttribute('aria-label') || el.textContent?.trim().slice(0, 30) || el.tagName, ok: el.matches(':focus-visible') && cs.outlineStyle !== 'none' && parseFloat(cs.outlineWidth) >= 2 };
    });
    if (r && !r.ok) missing.push(r.name);
  }
  expect(missing).toEqual([]);
  // A gate is answerable from the keyboard alone.
  await page.locator('body').click({ position: { x: 5, y: 5 } });
  await page.keyboard.press('a');
  await expect(page.getByTestId('status-chip')).not.toContainText('Needs you');
});

test('9. reduced motion: no continuous animation, still formations, states in words', async ({ page }) => {
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await page.addInitScript(() => {
    (window as unknown as { __raf: number }).__raf = 0;
    const raf = window.requestAnimationFrame.bind(window);
    window.requestAnimationFrame = (cb) => raf((t) => { (window as unknown as { __raf: number }).__raf++; cb(t); });
  });
  await ready(page);
  await startExample(page);
  await page.waitForTimeout(500);
  const r0 = await page.evaluate(() => (window as unknown as { __raf: number }).__raf);
  await page.waitForTimeout(1500);
  const r1 = await page.evaluate(() => (window as unknown as { __raf: number }).__raf);
  expect(r1 - r0).toBe(0);
  await expect(page.getByTestId('status-chip')).toContainText('Needs you');
  await expect(page.getByRole('button', { name: /Architect Needs you/ })).toBeVisible();
  const lit = await page.evaluate(() => {
    const c = document.querySelector<HTMLCanvasElement>('[data-step="architect"] canvas');
    const d = c?.getContext('2d')?.getImageData(0, 0, c.width, c.height).data ?? new Uint8ClampedArray();
    let n = 0;
    for (let i = 3; i < d.length; i += 4) if (d[i] > 0) n++;
    return n;
  });
  expect(lit).toBeGreaterThan(8);
});

test('10a. 1440×900: no horizontal scroll, at most 6,000 live particles', async ({ page }) => {
  await ready(page);
  expect(await noHorizontalScroll(page)).toBe(true);
  expect(await particles(page)).toBeLessThanOrEqual(6000);
  await startExample(page);
  await page.waitForTimeout(400);
  expect(await noHorizontalScroll(page)).toBe(true);
  expect(await particles(page)).toBeLessThanOrEqual(6000);
  await page.goto('/ide');
  await page.getByRole('list', { name: 'Files' }).getByRole('button', { name: 'server.ts' }).click();
  await expect(page.getByTestId('code-editor')).toBeVisible();
  await page.waitForTimeout(400);
  expect(await noHorizontalScroll(page)).toBe(true);
  expect(await particles(page)).toBeLessThanOrEqual(6000);
  await page.screenshot({ path: path.join(shots, 'ide-1440.png') });
});

test('10b. 390×844: no horizontal scroll, panes usable, at most 3,000 live particles', async ({ browser }) => {
  const ctx = await browser.newContext({ viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true, deviceScaleFactor: 2 });
  const page = await ctx.newPage();
  await speed(page, 0.25);
  await signedIn(page);
  await completeSetup(page);
  expect(await noHorizontalScroll(page)).toBe(true);
  expect(await particles(page)).toBeLessThanOrEqual(3000);
  await startExample(page);
  await page.waitForTimeout(400);
  expect(await particles(page)).toBeLessThanOrEqual(3000);
  expect(await noHorizontalScroll(page)).toBe(true);
  await page.screenshot({ path: path.join(shots, 'workspace-gate-open-390.png') });
  await approvePlan(page);
  await expect(page.locator('[data-step="developer"]')).toBeVisible();
  // On a phone the strip shows the current step and where it is in the seven; nothing is clipped.
  await expect(page.getByTestId('pipeline-strip')).toContainText(/of 7/);
  expect(await page.getByTestId('pipeline-strip').evaluate((el) => el.scrollWidth <= el.clientWidth + 1)).toBe(true);
  await page.getByRole('tab', { name: 'Code' }).click();
  await page.screenshot({ path: path.join(shots, 'workspace-mid-run-390.png') });
  await page.getByRole('tab', { name: 'Run' }).click();
  await expect(page.getByTestId('heal-card')).toContainText(/Healing, attempt/, { timeout: 30_000 });
  await page.screenshot({ path: path.join(shots, 'workspace-failed-healing-390.png') });
  await expect(gate(page)).toContainText('Approve the changes?', { timeout: 30_000 });
  await gate(page).getByRole('button', { name: /^Approve changes/ }).click();
  await expect(page.getByTestId('finished-card')).toBeVisible();
  await page.screenshot({ path: path.join(shots, 'workspace-finished-390.png') });
  expect(await particles(page)).toBeLessThanOrEqual(3000);
  await page.goto('/chats');
  await expect(page.getByTestId('chat-row').first()).toBeVisible();
  expect(await noHorizontalScroll(page)).toBe(true);
  await page.screenshot({ path: path.join(shots, 'recent-chats-390.png') });
  await page.goto('/ide');
  expect(await noHorizontalScroll(page)).toBe(true);
  await expect(page.getByRole('tablist', { name: 'IDE panes' })).toBeVisible();
  await page.getByRole('list', { name: 'Files' }).getByRole('button', { name: 'users.ts' }).click();
  await expect(page.getByTestId('code-editor')).toBeVisible();
  await page.waitForTimeout(800);
  await page.screenshot({ path: path.join(shots, 'ide-390.png') });
  await page.keyboard.press('Control+k');
  await page.locator('#palette-input').fill('chat');
  await page.screenshot({ path: path.join(shots, 'command-palette-390.png') });
  await ctx.close();
});

test('12. no DevCrew anywhere in the app', async () => {
  const hits: string[] = [];
  const walk = (p: string) => {
    if (fs.statSync(p).isDirectory()) { for (const f of fs.readdirSync(p)) walk(path.join(p, f)); return; }
    fs.readFileSync(p, 'utf8').split('\n').forEach((l, i) => {
      if (/devcrew/i.test(l) && !l.includes("LEGACY_INTRO_SEEN_KEY = 'devcrewIntroSeen'")) hits.push(`${p}:${i + 1}`);
    });
  };
  for (const r of ['src', 'public', 'index.html', 'README.md', 'package.json']) walk(r);
  expect(hits).toEqual([]);
});
