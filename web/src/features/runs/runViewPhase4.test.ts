import { describe, expect, it } from 'vitest';
import type { RunEvent } from '../../api';
import { replay } from './runView';

/** Phase 4's events, as the real backend sends them. */
let seq = 0;
const ev = (type: string, payload: Record<string, unknown>): RunEvent =>
  ({ contractVersion: 1, type, runId: 'run_p4', at: `2026-12-03T10:00:${String(seq++ % 60).padStart(2, '0')}.000Z`, payload }) as unknown as RunEvent;

describe('Phase 4 screens', () => {
  it('shows the file each Developer sub-agent wrote last', () => {
    const v = replay('run_p4', [
      ev('agent.started', { agent: 'developer', step: 'Users table', subagent: 'db' }),
      ev('file.changed', { path: 'src/db.ts', before: null, after: 'x', agent: 'developer', subagent: 'db' }),
      ev('agent.started', { agent: 'developer', step: 'Routes', subagent: 'api_backend' }),
      ev('file.changed', { path: 'src/users.ts', before: null, after: 'x', agent: 'developer', subagent: 'api_backend' }),
      ev('file.changed', { path: 'src/server.ts', before: 'a', after: 'b', agent: 'developer', subagent: 'api_backend' }),
    ]);
    expect(v.subagentFiles).toEqual({ db: 'src/db.ts', api_backend: 'src/server.ts' });
    expect(v.subagents).toEqual({ db: 'running', api_backend: 'running' });
  });

  it('says when healing stopped early because it was stuck', () => {
    const failed = { name: 'users.delete', message: 'users.delete expected 404', quote: 'expected 404' };
    const v = replay('run_p4', [
      ev('tests.failed', { failed, results: [{ name: 'users.delete', status: 'fail' }] }),
      ev('heal.attempt', { attempt: 1, max: 5, path: 'src/users.ts', diff: '+x' }),
      ev('heal.exhausted', { attempts: 2, path: 'src/users.ts', lastDiff: '+x', reason: 'stuck', detail: 'Attempts 1 and 2 gave the same failure and made the same change.', failing: ['users.delete'] }),
    ]);
    expect(v.status).toBe('handback');
    expect(v.handback).toMatchObject({ reason: 'stuck', attempts: 2, failing: ['users.delete'] });
    expect(v.handback?.detail).toContain('same failure');
    expect(v.doing).toBe('Healing stopped early: the same failure kept coming back.');
  });

  it('keeps the real diff, the tests and the flagged tests for Gate 2, and clears them when changes are asked for', () => {
    const diff = [{ path: 'src/users.ts', status: 'changed', added: 4, removed: 0, diff: '+if (!findUser(id))' }];
    const v = replay('run_p4', [
      ev('review.opened', { files: ['src/users.ts'], summary: '1 file changed', diff, tests: { passed: true, total: 5, failed: 0, skipped: 0 }, healAttempts: 1, flaggedTests: ['users.list: skipped'], round: 1 }),
      ev('gate.opened', { gateId: 'gate_r1', kind: 'review', title: 'Approve the changes?', detail: 'd', estimatedCost: 0 }),
    ]);
    expect(v.review?.diff).toEqual(diff);
    expect(v.review?.flaggedTests).toEqual(['users.list: skipped']);
    expect(v.gate?.kind).toBe('review');

    const asked = replay('run_p4', [
      ev('review.opened', { files: ['src/users.ts'], summary: '1 file changed', diff, round: 1 }),
      ev('gate.opened', { gateId: 'gate_r1', kind: 'review', title: 'Approve the changes?', detail: 'd', estimatedCost: 0 }),
      ev('gate.resolved', { gateId: 'gate_r1', kind: 'review', decision: 'changes_requested', reason: 'Answer 410.' }),
    ]);
    expect(asked.gate).toBeNull();
    expect(asked.review).toBeNull();
    expect(asked.status).toBe('building');
    expect(asked.activity.at(-1)?.text).toBe('You asked for changes: "Answer 410."');
  });
});
