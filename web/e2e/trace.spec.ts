import { approvePlan, expect, gate, ready, startExample, test } from './helpers';

// Phase 6 Step 2: a finished run has a Trace tab whose total is the run's cost (the mock backend).
test('7. the Trace tab of a finished run: a timeline, the cost by agent, and the same total as the cost display', async ({ page, errors }) => {
  await ready(page, 0.1);
  await startExample(page);
  await expect(page.getByRole('tab', { name: 'Trace' })).toHaveCount(0);           // only a finished run has one
  await approvePlan(page);
  await expect(gate(page)).toContainText('Approve the changes?', { timeout: 30_000 });
  await gate(page).getByRole('button', { name: /^Approve changes/ }).click();
  const done = page.getByTestId('finished-card');
  await expect(done).toContainText('Done');
  const cost = (await done.locator('dt', { hasText: 'Cost' }).locator('xpath=following-sibling::dd').innerText()).trim();

  await page.getByRole('tab', { name: 'Trace' }).click();
  const panel = page.getByTestId('trace-panel');
  await expect(panel).toBeVisible();
  await expect(panel.getByTestId('trace-cost')).toHaveText(cost);
  await expect(panel.getByRole('region', { name: 'Cost by agent' }).locator('[data-agent="developer"]')).toBeVisible();
  await expect(panel.getByRole('region', { name: 'Timeline' }).locator('li').first()).toBeVisible();
  const download = page.waitForEvent('download');
  await panel.getByRole('button', { name: 'Download audit' }).click();
  expect((await download).suggestedFilename()).toMatch(/^krevu-audit-run_.+\.json$/);
  expect(errors).toEqual([]);
});
