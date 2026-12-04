import { expect, test } from 'vitest';
import type { RunEvent } from '../../api';
import { replay } from './runView';

const ev = (type: string, payload: object, n: number): RunEvent =>
  ({ contractVersion: 1, type, runId: 'run_p5', at: `2026-12-04T10:00:${String(n).padStart(2, '0')}.000Z`, payload }) as unknown as RunEvent;

const counters = { heal: 1, security: 1, review: 0, changes: 0, developer: 5, developerCap: 12 };

test('the findings, the verdict and the counters reach the view, and the counters move with later rounds', () => {
  const v = replay('run_p5', [
    ev('run.started', { prompt: 'x' }, 0),
    ev('security.findings', { findings: [{ id: 'sf_1', severity: 'critical', title: 'Shell injection', detail: 'd', state: 'open', file: 'src/a.ts', line: 3 }],
      round: 1, scanned: 4, notRun: [{ scanner: 'osv-scanner', reason: 'no database' }] }, 1),
    ev('review.verdict', { verdict: 'request_changes', summary: 's', comments: [], round: 0,
      acceptance: [{ task: 't', check: 'c', status: 'not_met' }] }, 2),
    ev('review.opened', { files: ['src/a.ts'], summary: 's', counters }, 3),
    ev('review.verdict', { verdict: 'approve', summary: 's2', comments: [], round: 1, acceptance: [] }, 4),
  ]);
  expect(v.findings?.[0].state).toBe('open');
  expect(v.scan).toEqual({ notRun: [{ scanner: 'osv-scanner', reason: 'no database' }], osvDbDate: undefined, round: 1, scanned: 4 });
  expect(v.verdict?.summary).toBe('s2');
  expect(v.counters).toEqual({ ...counters, review: 1 });
});

test('a failed commit after Export ends the run done, with errors; a commit shows its branch and merge', () => {
  const failed = replay('run_p5', [
    ev('run.started', { prompt: 'x' }, 0),
    ev('run.finished', { stats: { filesChanged: 1, testsPassing: 1, testsTotal: 1, cost: 0, durationMs: 1 }, outcome: 'completed_with_errors', detail: 'Commit them yourself.' }, 1),
  ]);
  expect(failed.outcome).toEqual({ outcome: 'completed_with_errors', detail: 'Commit them yourself.' });
  const ok = replay('run_p5', [
    ev('run.started', { prompt: 'x' }, 0),
    ev('commit.created', { sha: 'abcdef1234', message: 'Add x', branch: 'krevu/run-1a2b3c4d', files: ['a'], merge: 'git merge krevu/run-1a2b3c4d' }, 1),
  ]);
  expect(ok.commit?.merge).toBe('git merge krevu/run-1a2b3c4d');
});

test('the round cap hands back with the history', () => {
  const v = replay('run_p5', [
    ev('run.started', { prompt: 'x' }, 0),
    ev('rounds.exhausted', { counters: { ...counters, developer: 12 }, history: [{ round: 1, kind: 'plan', summary: 'Wave 1' }], detail: 'Used them all.' }, 1),
  ]);
  expect(v.status).toBe('handback');
  expect(v.handback?.reason).toBe('rounds');
  expect(v.handback?.history).toHaveLength(1);
  expect(v.counters?.developer).toBe(12);
});
