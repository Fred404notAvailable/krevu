/**
 * Phase 8 real-API end-to-end test (prompt 11):
 * KREVU.md + @ file mention + .txt and .pdf attachments visible in the run panel.
 */
import type { Page } from '@playwright/test';
import { expect, gate, signedIn, test } from '../e2e/helpers';

const home = (page: Page) => page.getByRole('heading', { name: 'What should the crew build?' });

test.skip(process.env.KREVU_E2E_DOCKER !== '1', 'Docker is not running: the real-API tests need the sandbox.');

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

function minimalPdfBuffer(text: string): Buffer {
  const stream = `BT /F1 12 Tf 72 720 Td (${text}) Tj ET`;
  const objs = [
    '1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj\n',
    '2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj\n',
    '3 0 obj << /Type /Page /Parent 2 0 R /Resources << /Font << /F1 4 0 R >> >> /MediaBox [0 0 612 792] /Contents 5 0 R >> endobj\n',
    '4 0 obj << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> endobj\n',
    `5 0 obj << /Length ${Buffer.byteLength(stream, 'ascii')} >>\nstream\n${stream}\nendstream endobj\n`,
  ];
  const parts = ['%PDF-1.4\n'];
  const offsets: number[] = [];
  let cursor = Buffer.byteLength(parts[0], 'ascii');
  for (const o of objs) {
    offsets.push(cursor);
    parts.push(o);
    cursor += Buffer.byteLength(o, 'ascii');
  }
  const xref = cursor;
  parts.push(`xref\n0 ${objs.length + 1}\n0000000000 65535 f \n`);
  for (const off of offsets) parts.push(`${String(off).padStart(10, '0')} 00000 n \n`);
  parts.push(`trailer << /Size ${objs.length + 1} /Root 1 0 R >>\nstartxref\n${xref}\n%%EOF\n`);
  return Buffer.from(parts.join(''), 'ascii');
}

test('11. run uses KREVU.md, @ file mention, and .txt + .pdf attachments together', async ({ page }) => {
  test.setTimeout(180_000);
  await ensureReady(page);

  const settings = await (await page.request.get('/api/settings')).json();
  const projectId = settings.projectId as string;
  expect(projectId).toBeTruthy();

  // Save KREVU.md via Settings -> Project notes API (or Settings page UI).
  await page.goto('/settings');
  const notesEditor = page.getByTestId('project-notes-editor');
  // Fallback if Monaco mounts a textarea inside settings, or fill via /api/projects/:id/notes then verify UI shows it.
  const putNotes = await page.request.put(`/api/projects/${projectId}/notes`, {
    data: { content: '# Project notes\nAlways keep auth middleware strict.' },
  });
  expect(putNotes.ok()).toBe(true);
  await expect(notesEditor).toBeVisible();

  await page.goto('/');
  await expect(home(page)).toBeVisible();

  // Attach a .txt and a .pdf via the PromptBox file input.
  await page.getByTestId('attachment-input').setInputFiles([
    { name: 'brief.txt', mimeType: 'text/plain', buffer: Buffer.from('Short brief note\n') },
    { name: 'spec.pdf', mimeType: 'application/pdf', buffer: minimalPdfBuffer('PDF spec content') },
  ]);
  await expect(page.getByTestId('attachment-chips')).toContainText('brief.txt');
  await expect(page.getByTestId('attachment-chips')).toContainText('spec.pdf');

  // Use @ menu to pick src/server.ts and submit.
  const box = page.locator('#first-prompt');
  await box.focus();
  await box.type('Check @src/server');
  await expect(page.getByTestId('mention-menu')).toBeVisible();
  await page.keyboard.press('Enter');
  await box.type('against attached specs');
  await page.keyboard.press('Enter');

  // Verify the Run panel shows Project notes used, Mentioned paths, and extracted Attachments.
  await expect(gate(page)).toContainText('Approve the plan?', { timeout: 60_000 });
  await expect(page.getByTestId('project-notes-used')).toContainText('KREVU.md');
  await expect(page.getByTestId('run-mentions')).toContainText('@src/server.ts');
  await expect(page.getByTestId('run-attachments')).toContainText('brief.txt');
  await expect(page.getByTestId('run-attachments')).toContainText('spec.pdf');
  await expect(page.getByTestId('run-attachments')).toContainText('extracted');
});
