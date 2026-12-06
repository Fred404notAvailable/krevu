import { approvePlan, expect, gate, ready, test } from './helpers';

// Phase 7 Step 4: a web-page run reaches Gate 2 with the Visual check filled (the mock backend), and the
// trace lists the MCP tools the QA agent used.
test('8. the Visual check at Gate 2: three screenshots that open larger, the facts, the advisory notes; the trace lists the MCP tools', async ({ page, errors }) => {
  await ready(page, 0.1);
  const box = page.getByPlaceholder(/Build a REST API/);
  await box.fill('Build a landing page for a bakery');
  await box.press('Enter');
  await expect(gate(page)).toContainText('Approve the plan?');
  await approvePlan(page);
  await expect(gate(page)).toContainText('Approve the changes?', { timeout: 30_000 });

  const visual = gate(page).getByTestId('visual-check');
  await expect(visual.getByTestId('visual-shot')).toHaveCount(3);
  for (const w of [390, 768, 1280]) await expect(visual.getByRole('img', { name: `The page at ${w} px` })).toBeVisible();
  await expect(visual.getByTestId('visual-facts').locator('[data-ok="true"]')).toHaveCount(5);
  await expect(visual.getByTestId('visual-observations')).toContainText('Advisory');

  await visual.getByRole('button', { name: 'Open the 768 px screenshot larger' }).click();
  const dialog = page.getByRole('dialog', { name: 'Screenshot at 768 px' });
  await expect(dialog.getByTestId('visual-shot-large')).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(dialog).toHaveCount(0);

  await gate(page).getByRole('button', { name: /^Approve changes/ }).click();
  await expect(page.getByTestId('finished-card')).toContainText('Done');
  await page.getByRole('tab', { name: 'Trace' }).click();
  const qa = page.getByTestId('trace-panel').locator('[data-agent="qa"]');
  await expect(qa.getByTestId('mcp-tools')).toContainText('playwright/browser_take_screenshot ×3');
  expect(errors).toEqual([]);
});
