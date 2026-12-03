import { expect, test } from 'vitest';
import type { SecurityFinding } from '../../api/generated/contracts';
import { blockingFindings } from './GateReview';

const f = (id: string, severity: SecurityFinding['severity'], state: SecurityFinding['state'], file?: string): SecurityFinding =>
  ({ id, severity, state, file, title: id, detail: id });

const FINDINGS = [
  f('crit_open', 'critical', 'open', 'src/users.ts'),
  f('crit_fixed', 'critical', 'fixed', 'src/db.ts'),
  f('high_open', 'high', 'open', 'src/auth.ts'),
  f('crit_nofile', 'critical', undefined),
];

test('only open critical findings block, and high ones never do', () => {
  expect(blockingFindings(FINDINGS, undefined, []).map((x) => x.id)).toEqual(['crit_open', 'crit_nofile']);
});

test('acknowledging a finding, or leaving its file out, lifts the block', () => {
  expect(blockingFindings(FINDINGS, undefined, ['crit_open', 'crit_nofile'])).toEqual([]);
  expect(blockingFindings(FINDINGS, ['src/db.ts'], ['crit_nofile'])).toEqual([]);
  expect(blockingFindings(null, undefined, [])).toEqual([]);
});
