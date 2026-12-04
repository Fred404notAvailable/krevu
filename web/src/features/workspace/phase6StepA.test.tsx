import { renderToStaticMarkup } from 'react-dom/server';
import { expect, test } from 'vitest';
import { CommitResult, ScanDbAge } from './GateReview';
import { ackReasonProblem, blockingFindings, mergeCommand, SCAN_DB_MAX_AGE_DAYS, scanDbAgeDays, scanDbIsOld, validAcks } from './gateRules';

// Phase 6 Step A: the scanner database age warning, the reason for an acknowledgement, the merge command.

const NOW = new Date('2026-12-04T12:00:00Z');
const daysAgo = (n: number) => new Date(NOW.getTime() - n * 86_400_000).toISOString();

test('the database age is whole days, and unknown dates give nothing', () => {
  expect(scanDbAgeDays(daysAgo(0), NOW)).toBe(0);
  expect(scanDbAgeDays(daysAgo(12.5), NOW)).toBe(12);
  expect(scanDbAgeDays(undefined, NOW)).toBeNull();
  expect(scanDbAgeDays('not a date', NOW)).toBeNull();
});

test('the warning starts only past 30 days', () => {
  expect(SCAN_DB_MAX_AGE_DAYS).toBe(30);
  expect(scanDbIsOld(daysAgo(30), NOW)).toBe(false);
  expect(scanDbIsOld(daysAgo(31), NOW)).toBe(true);
  expect(scanDbIsOld(undefined, NOW)).toBe(false);
});

test('Gate 2 shows the age quietly, then warns with the rebuild command, and never blocks', () => {
  const fresh = renderToStaticMarkup(<ScanDbAge osvDbDate={daysAgo(1)} now={NOW} />);
  expect(fresh).toContain('scan-db-age');
  expect(fresh).toContain('1 day old');
  expect(fresh).not.toContain('rebuild-scan-image.ps1');
  const old = renderToStaticMarkup(<ScanDbAge osvDbDate={daysAgo(45)} now={NOW} />);
  expect(old).toContain('scan-db-old');
  expect(old).toContain('45 days old');
  expect(old).toContain('does not block Approve');
  expect(old).toContain('scripts\\rebuild-scan-image.ps1');
  expect(renderToStaticMarkup(<ScanDbAge now={NOW} />)).toBe('');
});

test('a reason is required: missing, too short, too long, more than one line, valid', () => {
  expect(ackReasonProblem('')).toMatch(/Say why/);
  expect(ackReasonProblem('   ')).toMatch(/Say why/);
  expect(ackReasonProblem('ok')).toMatch(/at least 3/);
  expect(ackReasonProblem('x'.repeat(201))).toMatch(/at most 200/);
  expect(ackReasonProblem('one\ntwo')).toMatch(/one line/);
  expect(ackReasonProblem('abc')).toBeUndefined();
  expect(ackReasonProblem('x'.repeat(200))).toBeUndefined();
});

test('only a ticked finding with a good reason counts as acknowledged', () => {
  const acks = validAcks({ crit_a: '', crit_b: 'ok', crit_c: '  Fixed string, no input.  ' });
  expect(acks).toEqual([{ id: 'crit_c', reason: 'Fixed string, no input.' }]);
  const findings = ['crit_a', 'crit_c'].map((id) => ({ id, severity: 'critical' as const, state: 'open' as const, title: id, detail: id }));
  expect(blockingFindings(findings, undefined, acks.map((a) => a.id)).map((f) => f.id)).toEqual(['crit_a']);
});

test('the finished card says how to take the changes, and offers no merge of its own', () => {
  expect(mergeCommand('krevu/run-1a2b3c4d')).toBe('git merge krevu/run-1a2b3c4d');
  const html = renderToStaticMarkup(<CommitResult commit={{ sha: 'abcdef1234567', branch: 'krevu/run-1a2b3c4d', message: 'Add users' }} />);
  expect(html).toContain('Committed <span class="font-mono">abcdef1</span>');
  expect(html).toContain('git merge krevu/run-1a2b3c4d');
  expect(html).toContain('working tree are unchanged');
  expect(html).not.toMatch(/<button/);
  // A repository Krevu just created has the run's branch checked out: nothing to merge.
  const fresh = renderToStaticMarkup(<CommitResult commit={{ sha: 'abcdef1234567', branch: 'krevu/run-1a2b3c4d', message: 'x', initialized: true }} />);
  expect(fresh).toContain('in the new repository');
  expect(fresh).not.toContain('git merge');
});

test('the reasons reach the run view and the exported report', async () => {
  const { replay } = await import('../runs/runView');
  const { runReport } = await import('./report');
  const ev = (type: string, payload: object, n: number) =>
    ({ contractVersion: 1, type, runId: 'run_p6', at: `2026-12-04T10:00:0${n}.000Z`, payload }) as never;
  const v = replay('run_p6', [
    ev('run.started', { prompt: 'x' }, 0),
    ev('gate.resolved', { gateId: 'g2', kind: 'review', decision: 'approved', acknowledged: [{ id: 'sf_1', reason: 'Fixed string, no input.' }] }, 1),
  ]);
  expect(v.acknowledgements).toEqual([{ id: 'sf_1', reason: 'Fixed string, no input.' }]);
  expect(v.activity.some((a) => a.text.includes('Fixed string, no input.'))).toBe(true);
  const md = runReport({ title: 'T', projectName: 'P' } as never, v);
  expect(md).toContain('## Accepted security findings');
  expect(md).toContain('- sf_1: Fixed string, no input.');
});
