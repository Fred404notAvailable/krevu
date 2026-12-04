import { expect, test as base, type Page } from '@playwright/test';

/** Every test collects console errors and fails if there are any. */
export const test = base.extend<{ errors: string[] }>({
  errors: async ({ page }, provide) => {
    const errors: string[] = [];
    page.on('console', (m) => { if (m.type() === 'error') errors.push(m.text()); });
    page.on('pageerror', (e) => errors.push(String(e)));
    await provide(errors);
    expect(errors, 'console errors').toEqual([]);
  },
});
export { expect };

/**
 * Simulated steps run at this fraction of their normal length. KREVU_E2E_SLOWDOWN (CI sets it) stretches every
 * factor on a slower machine, so the mock's run does not race past the state a test is checking.
 */
export async function speed(page: Page, factor: number) {
  const slowdown = Math.max(1, Number(process.env.KREVU_E2E_SLOWDOWN ?? '1') || 1);
  await page.addInitScript((f) => localStorage.setItem('krevu.dev.speed', String(f)), factor * slowdown);
}

/** A signed-in session without going through the sign-in page (tests other than 1). */
export async function signedIn(page: Page) {
  await page.addInitScript(() => {
    if (!localStorage.getItem('krevu.session')) {
      localStorage.setItem('krevu.session', JSON.stringify({ userId: 'u_dev', email: 'dev@krevu.ai', name: 'Dev Krevu' }));
    }
  });
}

export async function completeSetup(page: Page) {
  await page.goto('/setup');
  await page.locator('#model-key').fill('sk-test-local-0000');
  await page.getByRole('button', { name: 'Save key' }).click();
  await page.getByRole('button', { name: 'Use demo project' }).click();
  await expect(page.getByText('Docker is running.')).toBeVisible();
  await page.getByRole('button', { name: 'Finish setup' }).click();
  await expect(page.getByRole('heading', { name: 'What should the crew build?' })).toBeVisible();
}

export async function ready(page: Page, factor = 0.1) {
  await speed(page, factor);
  await signedIn(page);
  await completeSetup(page);
}

export const gate = (page: Page) => page.getByTestId('gate-card');

export async function startExample(page: Page, name = 'Build a REST API with auth') {
  await page.getByRole('group', { name: 'Example prompts' }).getByRole('button', { name }).click();
  await expect(gate(page)).toContainText('Approve the plan?');
}

export async function approvePlan(page: Page) {
  await gate(page).getByRole('button', { name: /^Approve plan/ }).click();
}

/** Total live particles on screen (every canvas reports its count). */
export const particles = (page: Page) => page.evaluate(() =>
  [...document.querySelectorAll<HTMLCanvasElement>('canvas[data-particles]')].reduce((a, c) => a + Number(c.dataset.particles), 0));

export const noHorizontalScroll = (page: Page) => page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth);

/**
 * Record every heal-card title the page shows. Heal attempts can be on screen for
 * well under a second at test speed, too short to poll for reliably.
 */
export async function recordHealTitles(page: Page) {
  await page.evaluate(() => {
    const w = window as unknown as { __heal: string[] };
    w.__heal = [];
    new MutationObserver(() => {
      const t = document.querySelector('[data-testid="heal-card"] h3')?.textContent?.trim();
      if (t && w.__heal.at(-1) !== t) w.__heal.push(t);
    }).observe(document.body, { subtree: true, childList: true, characterData: true });
  });
}

export const healTitles = (page: Page) => page.evaluate(() => (window as unknown as { __heal: string[] }).__heal);
