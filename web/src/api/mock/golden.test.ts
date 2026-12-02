/**
 * The mock's events for a few whole runs, kept in contracts/golden/*.json. The
 * Python fake worker is tested against the same files (worker/tests), so the
 * real backend plays the same events in the same order as the mock.
 *
 * After a deliberate change to the mock's script: UPDATE_GOLDEN=1 npm test.
 */
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import type { RunEvent } from '../events.ts';
import { createMockApi, type MockApi } from './index.ts';
import { memoryStore } from './storage.ts';
import { normalizeRun } from './golden.ts';

const DIR = new URL('../../../../contracts/golden/', import.meta.url);
const PROMPT = 'Build a REST API with auth';

let api: MockApi;
beforeEach(() => {
  vi.useFakeTimers();
  api = createMockApi({ store: memoryStore(), speed: () => 1 });
});
afterEach(() => { vi.useRealTimers(); });

async function play(answer: (gate: { kind: string; gateId: string }, n: number) => 'approve' | 'reject' | 'stop', healingExhausted = false) {
  api.settings.addModelKey('Anthropic', 'sk-test-123');
  api.settings.update({ dev: { healingExhausted } });
  const project = await api.projects.addDemo();
  const chat = await api.chats.create({ projectId: project.id, prompt: PROMPT });
  const r = await api.runs.start({ chatId: chat.id, prompt: PROMPT });
  if (!r.ok) throw new Error(r.reason);
  for (let n = 0; n < 10; n++) {
    vi.runAllTimers();
    const events = api.runs.events(r.runId);
    const last = [...events].reverse().find((e) => e.type === 'gate.opened' || e.type === 'heal.exhausted' || e.type === 'run.finished' || e.type === 'run.failed' || e.type === 'run.stopped');
    if (!last || last.type === 'run.finished' || last.type === 'run.failed' || last.type === 'run.stopped') break;
    const gate = last.type === 'gate.opened' ? { kind: last.payload.kind, gateId: last.payload.gateId } : { kind: 'handback', gateId: '' };
    const a = answer(gate, n);
    if (a === 'stop' || gate.kind === 'handback') api.runs.stop(r.runId);
    else if (a === 'reject') api.runs.reject(r.runId, gate.gateId, 'Use sessions.');
    else api.runs.approve(r.runId, gate.gateId);
  }
  vi.runAllTimers();
  return api.runs.events(r.runId);
}

const SCENARIOS: Record<string, () => Promise<RunEvent[]>> = {
  approve: () => play(() => 'approve'),
  'reject-then-approve': () => play((_, n) => (n === 0 ? 'reject' : 'approve')),
  'reject-twice': () => play(() => 'reject'),
  'stop-at-plan': () => play(() => 'stop'),
  'heal-exhausted': () => play(() => 'approve', true),
};

for (const [name, run] of Object.entries(SCENARIOS)) {
  test(`golden run: ${name}`, async () => {
    const got = normalizeRun(await run());
    const file = new URL(`${name}.json`, DIR);
    if (process.env.UPDATE_GOLDEN === '1' || !existsSync(file)) {
      mkdirSync(DIR, { recursive: true });
      writeFileSync(file, JSON.stringify(got, null, 2) + '\n', 'utf-8');
    }
    expect(got).toEqual(JSON.parse(readFileSync(file, 'utf-8')));
  });
}
