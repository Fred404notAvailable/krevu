import type { Locator, Page } from '@playwright/test';
import { approvePlan, expect, ready, startExample, test } from './helpers';

// The IDE layout: resizable, collapsible and maximisable panes, remembered in localStorage.

const pane = (page: Page, id: 'explorer' | 'editor' | 'terminal' | 'run') => page.locator(`section[aria-labelledby="pane-${id}"]`);
// Sizes animate over 200 ms; read them once the transition is over.
const settle = (l: Locator) => l.page().waitForTimeout(250);
const width = async (l: Locator) => { await settle(l); return (await l.boundingBox())?.width ?? 0; };
const height = async (l: Locator) => { await settle(l); return (await l.boundingBox())?.height ?? 0; };
const stored = (page: Page) => page.evaluate(() => JSON.parse(localStorage.getItem('krevu.ide.layout') ?? '{}'));

async function drag(page: Page, handle: Locator, dx: number, dy: number) {
  const b = await handle.boundingBox();
  if (!b) throw new Error('handle not visible');
  const x = b.x + b.width / 2, y = b.y + b.height / 2;
  await page.mouse.move(x, y);
  await page.mouse.down();
  await page.mouse.move(x + dx / 2, y + dy / 2, { steps: 4 });
  await page.mouse.move(x + dx, y + dy, { steps: 4 });
  await page.mouse.up();
}

async function openIde(page: Page) {
  await ready(page);
  await page.goto('/ide');
  await expect(pane(page, 'editor')).toBeVisible();
}

test('drag to resize: explorer, editor and terminal, chat dock; minimum sizes hold; double-click resets', async ({ page }) => {
  await openIde(page);
  const explorer = pane(page, 'explorer');
  await expect.poll(() => width(explorer)).toBeCloseTo(240, -1);

  await drag(page, page.getByTestId('handle-left'), 100, 0);
  await expect.poll(() => width(explorer)).toBeCloseTo(340, -1);
  await drag(page, page.getByTestId('handle-left'), -400, 0);
  await expect.poll(() => width(explorer)).toBeCloseTo(180, 0);
  await page.getByTestId('handle-left').dblclick();
  await expect.poll(() => width(explorer)).toBeCloseTo(240, -1);

  // Chat dock: dragging its handle left widens it; the editor never goes under 360 px.
  const dock = pane(page, 'run');
  const before = await width(dock);
  await drag(page, page.getByTestId('handle-right'), -80, 0);
  await expect.poll(() => width(dock)).toBeCloseTo(before + 80, -1);
  await drag(page, page.getByTestId('handle-right'), -2000, 0);
  await expect.poll(() => width(pane(page, 'editor'))).toBeGreaterThanOrEqual(359);
  await page.getByTestId('handle-right').dblclick();
  await expect.poll(() => width(dock)).toBeCloseTo(340, -1);

  // Editor | terminal (the terminal opens first; it starts collapsed with no failing test).
  await page.getByTestId('terminal-bar').click();
  const terminal = pane(page, 'terminal');
  const t0 = await height(terminal);
  await drag(page, page.getByTestId('handle-terminal'), 0, -60);
  await expect.poll(() => height(terminal)).toBeCloseTo(t0 + 60, -1);
  await drag(page, page.getByTestId('handle-terminal'), 0, 2000);
  await expect.poll(() => height(terminal)).toBeGreaterThanOrEqual(95);
  await page.getByTestId('handle-terminal').dblclick();
  await expect.poll(() => height(terminal)).toBeCloseTo(t0, -1);
});

test('keyboard resize: focus a handle, arrows move 16 px, Home resets, focus ring shows', async ({ page }) => {
  await openIde(page);
  const handle = page.getByTestId('handle-left');
  await expect(handle).toHaveAttribute('role', 'separator');
  // Reach a handle with Tab, so the focus is keyboard focus.
  await page.getByTestId('collapse-explorer').focus();
  let guard = 0;
  while (!(await handle.evaluate((el) => el === document.activeElement)) && guard++ < 40) await page.keyboard.press('Tab');
  await expect(handle).toBeFocused();
  const ring = await handle.evaluate((el) => ({ visible: el.matches(':focus-visible'), outline: getComputedStyle(el).outlineStyle, width: getComputedStyle(el).outlineWidth }));
  expect(ring.visible).toBe(true);
  expect(ring.outline).toBe('solid');
  expect(ring.width).toBe('2px');

  const explorer = pane(page, 'explorer');
  await page.keyboard.press('ArrowRight');
  await page.keyboard.press('ArrowRight');
  await expect.poll(() => width(explorer)).toBeCloseTo(272, 0);
  await page.keyboard.press('ArrowLeft');
  await expect.poll(() => width(explorer)).toBeCloseTo(256, 0);
  await page.keyboard.press('Home');
  await expect.poll(() => width(explorer)).toBeCloseTo(240, 0);

  // The editor | terminal handle: ArrowUp gives the terminal 16 px.
  await page.keyboard.press('ControlOrMeta+j');
  const terminal = pane(page, 'terminal');
  const t0 = await height(terminal);
  await page.getByTestId('handle-terminal').focus();
  await page.keyboard.press('ArrowUp');
  await expect.poll(() => height(terminal)).toBeCloseTo(t0 + 16, 0);
  await page.keyboard.press('Home');
  await expect.poll(() => height(terminal)).toBeCloseTo(t0, 0);

  // The chat dock handle: ArrowLeft widens the dock by 16 px.
  const dock = pane(page, 'run');
  const d0 = await width(dock);
  await page.getByTestId('handle-right').focus();
  await page.keyboard.press('ArrowLeft');
  await expect.poll(() => width(dock)).toBeCloseTo(d0 + 16, 0);
});

test('collapse and restore each pane, by button and by shortcut; maximise and Escape', async ({ page }) => {
  await openIde(page);
  const editor = pane(page, 'editor');

  // Explorer: collapses to nothing; the editor takes the space. Ctrl or Cmd + B brings it back.
  const e0 = await width(editor);
  await page.getByTestId('collapse-explorer').click();
  await expect(pane(page, 'explorer')).toHaveCount(0);
  await expect(page.getByTestId('handle-left')).toHaveCount(0);
  await expect.poll(() => width(editor)).toBeGreaterThan(e0 + 200);
  await page.getByTestId('show-explorer').click();
  await expect(pane(page, 'explorer')).toBeVisible();
  await page.keyboard.press('ControlOrMeta+b');
  await expect(pane(page, 'explorer')).toHaveCount(0);
  await page.keyboard.press('ControlOrMeta+b');
  await expect(pane(page, 'explorer')).toBeVisible();

  // Terminal: a 32 px status bar by default; Ctrl or Cmd + J opens and closes it.
  const bar = page.getByTestId('terminal-bar');
  await expect(bar).toBeVisible();
  await expect.poll(() => height(bar)).toBe(32);
  await page.keyboard.press('ControlOrMeta+j');
  await expect(pane(page, 'terminal')).toBeVisible();
  await page.getByRole('button', { name: /Collapse the terminal/ }).click();
  await expect(bar).toBeVisible();
  await bar.click();
  await expect(pane(page, 'terminal')).toBeVisible();
  await page.keyboard.press('ControlOrMeta+j');
  await expect(bar).toBeVisible();

  // Chat dock: collapses to the "Show chat" strip.
  await page.getByTestId('collapse-dock').click();
  await expect(pane(page, 'run')).toHaveCount(0);
  await expect(page.getByTestId('show-chat')).toBeVisible();
  await page.getByTestId('show-chat').click();
  await expect(pane(page, 'run')).toBeVisible();

  // Maximise: double-click the editor header; again restores; Escape restores.
  await editor.locator('header').dblclick({ position: { x: 120, y: 20 } });
  await expect(pane(page, 'explorer')).toHaveCount(0);
  await expect(pane(page, 'run')).toHaveCount(0);
  await expect(bar).toHaveCount(0);
  await editor.locator('header').dblclick({ position: { x: 120, y: 20 } });
  await expect(pane(page, 'explorer')).toBeVisible();
  await page.getByTestId('maximise-editor').click();
  await expect(pane(page, 'explorer')).toHaveCount(0);
  await page.keyboard.press('Escape');
  await expect(pane(page, 'explorer')).toBeVisible();

  // The terminal maximises too (even from collapsed, via its header once open).
  await page.keyboard.press('ControlOrMeta+j');
  await pane(page, 'terminal').locator('header').dblclick({ position: { x: 40, y: 20 } });
  await expect(editor).toHaveCount(0);
  await expect(pane(page, 'explorer')).toHaveCount(0);
  await page.keyboard.press('Escape');
  await expect(pane(page, 'editor')).toBeVisible();
  await expect(pane(page, 'terminal')).toBeVisible();
});

test('sizes and collapsed panes are remembered after a reload', async ({ page }) => {
  await openIde(page);
  await drag(page, page.getByTestId('handle-left'), 60, 0);
  await page.getByTestId('terminal-bar').click();
  await drag(page, page.getByTestId('handle-terminal'), 0, -48);
  const explorerW = await width(pane(page, 'explorer'));
  const terminalH = await height(pane(page, 'terminal'));
  await page.getByTestId('collapse-dock').click();
  expect(await stored(page)).toMatchObject({ terminal: 'open', dockCollapsed: true });

  await page.reload();
  await expect(pane(page, 'editor')).toBeVisible();
  await expect.poll(() => width(pane(page, 'explorer'))).toBeCloseTo(explorerW, 0);
  await expect.poll(() => height(pane(page, 'terminal'))).toBeCloseTo(terminalH, 0);
  await expect(pane(page, 'run')).toHaveCount(0);
  await expect(page.getByTestId('show-chat')).toBeVisible();

  // A collapsed explorer and terminal are remembered too.
  await page.getByTestId('collapse-explorer').click();
  await page.keyboard.press('ControlOrMeta+j');
  await page.reload();
  await expect(pane(page, 'editor')).toBeVisible();
  await expect(pane(page, 'explorer')).toHaveCount(0);
  await expect(page.getByTestId('terminal-bar')).toBeVisible();
});

test('the terminal opens by itself at about 35 % when a test fails, on Tests', async ({ page }) => {
  await ready(page, 0.25);
  await page.goto('/');
  await startExample(page);
  await approvePlan(page);
  await page.goto('/ide');
  await expect(page.getByTestId('terminal-bar')).toBeVisible();

  const terminal = pane(page, 'terminal');
  await expect(terminal).toBeVisible({ timeout: 60_000 });
  await expect(terminal.getByRole('tab', { name: /^Tests/ })).toHaveAttribute('aria-selected', 'true');
  await expect(terminal.getByRole('tab', { name: 'Problems (1)' })).toBeVisible();
  // About 35 % of the centre column (editor + gap + terminal).
  await page.waitForTimeout(300);
  const ed = await height(pane(page, 'editor'));
  const t = await height(terminal);
  expect(t / (ed + t + 12)).toBeGreaterThan(0.3);
  expect(t / (ed + t + 12)).toBeLessThan(0.4);
});

for (const w of [1280, 1440, 1920]) {
  test(`no pane label is clipped or overlaps at ${w} px`, async ({ page }) => {
    await page.setViewportSize({ width: w, height: 900 });
    await openIde(page);
    await page.keyboard.press('ControlOrMeta+j');
    const problems = await page.evaluate(() => {
      const out: string[] = [];
      const inter = (a: DOMRect, b: DOMRect) => a.left < b.right && b.left < a.right && a.top < b.bottom && b.top < a.bottom;
      for (const h of document.querySelectorAll<HTMLElement>('section > header')) {
        const label = h.querySelector('h2');
        if (!label) continue;
        if (label.scrollWidth > label.clientWidth + 1) out.push(`${label.textContent} is clipped`);
        const lr = label.getBoundingClientRect();
        for (const c of h.querySelectorAll<HTMLElement>('button, [role="tab"]')) {
          if (inter(lr, c.getBoundingClientRect())) out.push(`${label.textContent} overlaps ${c.textContent || c.getAttribute('aria-label')}`);
          if (c.scrollWidth > c.clientWidth + 1) out.push(`${c.textContent} is clipped`);
        }
        if (h.scrollWidth > h.clientWidth + 1) out.push(`${label.textContent} header overflows`);
      }
      for (const t of document.querySelectorAll<HTMLElement>('[role="tab"]')) if (t.scrollWidth > t.clientWidth + 1) out.push(`tab ${t.textContent} is clipped`);
      return out;
    });
    expect(problems).toEqual([]);
    // The explorer's view tabs sit on their own row, under the label.
    const label = await pane(page, 'explorer').locator('h2').boundingBox();
    const tabs = await pane(page, 'explorer').getByRole('tablist', { name: 'Explorer views' }).boundingBox();
    expect(tabs!.y).toBeGreaterThanOrEqual(label!.y + label!.height);
  });
}
