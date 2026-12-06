/**
 * The key end-to-end tests again, against the real API and the Python worker's graph engine
 * (playwright.real.config.ts). The tests share one API, so each one starts its own chat.
 */
import type { Page } from '@playwright/test';
import { approvePlan, expect, gate, signedIn, startExample, test } from '../e2e/helpers';

const home = (page: Page) => page.getByRole('heading', { name: 'What should the crew build?' });

// Runs on the graph engine need the Docker sandbox (playwright.real.config.ts checks for it).
test.skip(process.env.KREVU_E2E_DOCKER !== '1', 'Docker is not running: the real-API tests need the sandbox.');

/** Signed in, and setup done once for the shared API. */
async function ready(page: Page) {
  await signedIn(page);
  await page.goto('/');
  // The app loads from the API first, then shows setup or the Workspace.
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

async function startPrompt(page: Page, prompt: string) {
  await page.locator('#first-prompt').fill(prompt);
  await page.keyboard.press('Enter');
  await expect(gate(page)).toContainText('Approve the plan?');
}

test('1. setup goes through the API and a run plays the whole story (15: through Security, Review and a commit)', async ({ page }) => {
  test.setTimeout(180_000);
  await ready(page);
  // What setup saved is on the server: a new tab (no local state but the session) sees it.
  const api = await page.request.get('/api/settings');
  const settings = await api.json();
  expect(settings.setupComplete).toBe(true);
  expect(settings.modelKeys).toHaveLength(1);
  expect(JSON.stringify(settings)).not.toContain('sk-test-local-0000');

  await startExample(page);
  await expect(page.getByRole('tabpanel')).toContainText('Plan: Build a REST API with auth');
  await approvePlan(page);
  await expect(page.locator('[data-step="developer"]')).toHaveAttribute('data-state', /running|done/);
  await expect(page.getByTestId('heal-card')).toContainText('users.delete expected 404', { timeout: 30_000 });
  await expect(gate(page)).toContainText('Approve the changes?', { timeout: 90_000 });
  await expect(page.locator('[data-step="qa"]')).toHaveAttribute('data-state', 'done');

  // 15. The real scan found the shell command in src/auth.ts (critical); one security round fixed it.
  const findings = gate(page).getByTestId('security-findings');
  await expect(findings.locator('li[data-state="fixed"]')).toContainText('src/auth.ts');
  await expect(findings.locator('li[data-state="open"]')).toHaveCount(0);
  await expect(gate(page).getByTestId('run-counters')).toContainText('security rounds 1');
  await expect(gate(page).getByTestId('review-verdict')).toContainText('Review approves');
  await expect(gate(page).getByTestId('review-verdict').locator('li[data-status="met"]')).toHaveCount(5);
  await expect(gate(page).getByTestId('export-list')).toContainText('Approving copies 5 of 5 files');
  await page.getByRole('tab', { name: 'Security' }).click();
  await expect(page.getByTestId('security-panel')).toContainText('fixed');
  await page.getByRole('tab', { name: 'Review' }).click();
  await expect(page.getByTestId('review-panel')).toContainText('Met');

  // Gate 2 shows the real diff from the sandbox: every file, its lines, the tests and the heal attempt.
  const review = page.getByTestId('review-diff');
  await expect(review).toContainText('5 files changed');
  await expect(review).toContainText('after 1 heal attempt');
  await expect(review).toContainText('Tests: 5 of 5 pass · 1 heal attempt');
  await expect(review.locator('li[data-file]')).toHaveCount(5);
  const server = review.locator('li[data-file="src/server.ts"]');
  await expect(server).toContainText('changed');
  await expect(server).toContainText('+2 -0');
  await server.locator('summary').click();
  await expect(server.getByLabel('Proposed diff')).toContainText("import { usersRoutes } from './users.ts';");
  // Nothing is in the project yet; approving copies the files there.
  const runs = (await (await page.request.get('/api/runs')).json()).runs as { id: string; projectId: string }[];
  const files = async () => ((await (await page.request.get(`/api/projects/${runs.at(-1)!.projectId}/files`)).json()).files as { path: string }[]).map((f) => f.path);
  expect(await files()).not.toContain('src/users.ts');

  // The demo folder is not a git repository: Approve waits for the choice, then for the commit's author.
  const approve = gate(page).getByRole('button', { name: /^Approve changes/ });
  await expect(approve).toBeDisabled();
  await gate(page).getByLabel('Create a repository here and commit').check();
  await expect(approve).toBeDisabled();
  await gate(page).getByLabel('Commit author').fill('Krevu E2E');
  await gate(page).getByLabel('Email').fill('e2e@example.test');
  await approve.click();
  const done = page.getByTestId('finished-card');
  // Export, git init, the preflight, the commit message and the commit: under the whole suite's load this took over
  // 15 s once (2026-12-06), so it gets a minute.
  await expect(done).toContainText('Done', { timeout: 60_000 });
  await expect(done).toContainText('5 of 5');
  await expect(page.getByTestId('commit-result')).toContainText(/Committed [0-9a-f]{7} to krevu\/run-[0-9a-z]{8} in the new repository/);
  await expect(page.getByTestId('status-chip')).toContainText('Done');
  expect(await files()).toEqual(expect.arrayContaining(['src/db.ts', 'src/auth.ts', 'src/users.ts', 'src/server.ts', 'tests/users.test.ts']));

  // Phase 6, test 12: the Trace tab (GET /api/runs/{id}/trace) shows the same total as the cost display.
  const cost = (await done.locator('dt', { hasText: 'Cost' }).locator('xpath=following-sibling::dd').innerText()).trim();
  await page.getByRole('tab', { name: 'Trace' }).click();
  const trace = page.getByTestId('trace-panel');
  await expect(trace.getByTestId('trace-cost')).toHaveText(cost);
  await expect(trace.getByTestId('trace-token-split')).toContainText(/[\d,]+ in \([\d,]+ cached\) · [\d,]+ out/);
  for (const agent of ['architect', 'developer', 'review']) await expect(trace.locator(`[data-agent="${agent}"]`)).toBeVisible();
  for (const node of ['develop', 'qa', 'security', 'commit']) await expect(trace.locator(`[data-node="${node}"]`).first()).toBeVisible();
});

test('2. reject with a reason: the plan is revised once and the gate re-opens', async ({ page }) => {
  await ready(page);
  await startPrompt(page, 'Build a REST API with auth (reject test)');
  await gate(page).getByRole('button', { name: /^Reject/ }).click();
  await page.locator('#reject-reason').fill('Use sessions instead of JWT');
  await page.getByRole('button', { name: 'Send reason' }).click();
  await expect(gate(page)).toContainText('Approve the revised plan?');
  await expect(page.getByRole('tabpanel')).toContainText('Version 2');
  await expect(page.getByRole('tabpanel')).toContainText('Use sessions instead of JWT');
});

test('3. reload mid-run: the chat opens with its state and the stream carries on', async ({ page }) => {
  await ready(page);
  const prompt = 'Build a REST API with auth (reload test)';
  await startPrompt(page, prompt);
  await approvePlan(page);
  await expect(page.locator('[data-step="developer"]')).toHaveAttribute('data-state', 'running');
  await page.reload();
  await page.goto('/chats');
  const row = page.getByTestId('chat-row').filter({ hasText: prompt }).first();
  await expect(row).toContainText(/Running|Needs you/);
  await row.getByRole('button', { name: new RegExp(`^${prompt.replace(/[()]/g, '\\$&')}`) }).click();
  await expect(page).toHaveURL(/\/$/);
  await expect(page.locator('[data-step="architect"]')).toHaveAttribute('data-state', 'done');
  await expect(gate(page)).toContainText('Approve the changes?', { timeout: 60_000 });
  // The tests share the demo folder: test 1 may already have made it a repository (with an author).
  const skip = gate(page).getByLabel('Skip the commit (the files still go into the project)');
  if (await skip.count()) await skip.check();
  await gate(page).getByRole('button', { name: /^Approve changes/ }).click();
  await expect(page.getByTestId('finished-card')).toBeVisible();

  // Every event arrived once and in order: the page's run matches the API's.
  const runs = await (await page.request.get('/api/runs')).json();
  const run = runs.runs.find((r: { prompt?: string }) => r.prompt === prompt) ?? runs.runs[0];
  const events = (await (await page.request.get(`/api/runs/${run.id}/events`)).json()).events as { seq: number }[];
  expect(events.map((e) => e.seq)).toEqual(events.map((_, i) => i + 1));
  // The page shows each step once: nothing was repeated across the reload.
  await page.getByRole('region', { name: 'Activity' }).getByRole('button', { name: /^Activity/ }).click();
  const activity = page.getByRole('list', { name: 'Activity' });
  await expect(activity.getByText('Plan approved. The crew is building.')).toHaveCount(1);
  await expect(activity.getByText('Changes ready for your review')).toHaveCount(1);
});

test('4. stop: the run ends and the chat says so', async ({ page }) => {
  await ready(page);
  await startPrompt(page, 'Build a REST API with auth (stop test)');
  await approvePlan(page);
  await expect(page.locator('[data-step="developer"]')).toHaveAttribute('data-state', 'running');
  await page.getByRole('button', { name: 'Stop', exact: true }).click();
  await expect(page.getByTestId('status-chip')).toContainText(/Stopped|Failed/, { timeout: 30_000 });
});

test('6. the Developer\'s sub-agents show the files they write', async ({ page }) => {
  await ready(page);
  await startPrompt(page, 'Build a REST API with auth (sub-agents test)');
  await approvePlan(page);
  // The pipeline is a one-line summary until it is opened; the graph lists the sub-agents.
  await page.getByRole('button', { name: /Show the graph/ }).click();
  const subagents = page.getByRole('list', { name: 'Developer subagents' });
  await expect(subagents.locator('[data-subagent="db"]')).toContainText('db.ts', { timeout: 30_000 });
  await expect(subagents.locator('[data-subagent="test_engineer"]')).toContainText('users.test.ts', { timeout: 30_000 });
  await expect(gate(page)).toContainText('Approve the changes?', { timeout: 60_000 });
  await gate(page).getByRole('button', { name: /^Reject/ }).click();
  await page.locator('#reject-reason').fill('Not now.');
  await page.getByRole('button', { name: 'Send reason' }).click();
  await expect(page.getByTestId('status-chip')).toContainText(/Failed|Stopped/, { timeout: 30_000 });
});

test('5. the plan comes from the real Prompt Optimizer and Architect (scripted model)', async ({ page }) => {
  await ready(page);
  await startPrompt(page, 'Build a REST API with auth (graph test)');
  const runs = (await (await page.request.get('/api/runs')).json()).runs as { id: string; prompt: string }[];
  const run = runs.find((r) => r.prompt === 'Build a REST API with auth (graph test)')!;
  const events = ((await (await page.request.get(`/api/runs/${run.id}/events`)).json()).events as { event: { type: string; payload: Record<string, unknown> } }[]).map((e) => e.event);
  // The Architect read the project through the tool gate and priced its plan from the model's usage.
  expect(events.some((e) => e.type === 'agent.progress' && e.payload.agent === 'architect' && String(e.payload.message).startsWith('Read package.json'))).toBe(true);
  const skills = events.find((e) => e.type === 'skills.selected')!.payload.skills as { name: string }[];
  expect(skills.map((s) => s.name)).toEqual(['api-design-principles', 'owasp-audit']);
  expect(events.filter((e) => e.type === 'cost.updated').length).toBe(2);
  // The screens show it like any plan, and the gate waits.
  await expect(page.getByRole('tabpanel')).toContainText('src/server.ts (change)');
  await expect(gate(page)).toContainText('Approve the plan?');
});
