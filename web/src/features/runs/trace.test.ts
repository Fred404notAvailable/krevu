import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createMockApi, type MockApi } from '../../api/mock/index.ts';
import { memoryStore } from '../../api/mock/storage.ts';
import type { RunEvent } from '../../api';
import { replay } from './runView.ts';
import { buildTrace, traceable } from './trace.ts';

// Phase 6 Step 2: the web's trace (the mock backend's) follows the API's rules (docs/tracing.md).

let api: MockApi;
const PROMPT = 'Build a REST API with auth for project-zebra-secret';

beforeEach(async () => {
  vi.useFakeTimers();
  api = createMockApi({ store: memoryStore(), speed: () => 1 });
  api.settings.addModelKey('DeepSeek', 'sk-test-123');
  const project = await api.projects.addDemo();
  api.settings.update({ projectId: project.id, setupComplete: true });
});
afterEach(() => { vi.useRealTimers(); });

async function finishedRun() {
  const project = await api.projects.addDemo();
  const chat = await api.chats.create({ projectId: project.id, prompt: PROMPT });
  const r = await api.runs.start({ chatId: chat.id, prompt: PROMPT });
  if (!r.ok) throw new Error(r.reason);
  for (let i = 0; i < 6; i++) {
    vi.runAllTimers();
    const v = replay(r.runId, api.runs.events(r.runId));
    if (v.status === 'done') break;
    if (v.gate) api.runs.approve(r.runId, v.gate.gateId);
  }
  return r.runId;
}

test('a finished mock run: the totals equal the cost display and the sum of the steps', async () => {
  const runId = await finishedRun();
  const view = replay(runId, api.runs.events(runId));
  expect(view.status).toBe('done');
  expect(traceable(view)).toBe(true);
  const t = await api.runs.trace(runId);
  expect(t.totals.cost).toBeCloseTo(view.cost, 6);
  expect(t.totals.cost).toBeCloseTo(t.spans.reduce((n, s) => n + s.cost, 0), 6);
  expect(t.totals.cost).toBeCloseTo(t.agents.reduce((n, a) => n + a.cost, 0), 6);
  expect(t.totals.modelCalls).toBe(api.runs.events(runId).filter((e) => e.type === 'cost.updated').length);
  expect(t.agents.map((a) => a.agent)).toContain('developer');
  expect(t.spans.length).toBeGreaterThan(3);
  // Names, counts, times and costs only.
  const json = JSON.stringify(t);
  expect(json).not.toContain('project-zebra-secret');
  expect(json).not.toContain('export ');
});

test('steps come from the origin: a restarted step is one row, with both attempts counted', () => {
  const ev = (type: string, payload: object, node: string, step: number, attempt: number, s: number): RunEvent =>
    ({ contractVersion: 1, type, runId: 'r', at: `2026-12-04T10:00:${String(s).padStart(2, '0')}.000Z`, payload, origin: { node, step, attempt } }) as unknown as RunEvent;
  const t = buildTrace('r', 'done', [
    ev('agent.started', { agent: 'developer', subagent: 'api_backend', step: 'x' }, 'develop', 2, 1, 0),
    ev('cost.updated', { cost: 0.002, tokens: 100, cap: 1, remaining: 1 }, 'develop', 2, 1, 5),
    ev('agent.started', { agent: 'developer', subagent: 'api_backend', step: 'x' }, 'develop', 2, 2, 20),
    ev('tool.requested', { requestId: 'q', agent: 'developer', subagent: 'api_backend', tool: 'fs.write', arguments: { path: 'a', content: 'SECRET-BODY' } }, 'develop', 2, 2, 21),
    ev('tool.decided', { requestId: 'q', decision: 'denied', reason: 'no' }, 'develop', 2, 2, 21),
    ev('cost.updated', { cost: 0.005, tokens: 260, cap: 1, remaining: 1 }, 'develop', 2, 2, 30),
  ]);
  expect(t.spans).toHaveLength(1);
  expect(t.spans[0]).toMatchObject({ attempt: 2, attempts: 2, durationMs: 10_000, modelCalls: 2, cost: 0.005, tools: [{ tool: 'fs.write', decision: 'denied', count: 1 }] });
  expect(t.totals).toMatchObject({ modelCalls: 2, tokens: 260, cost: 0.005, toolCalls: 1, denied: 1 });
  expect(JSON.stringify(t)).not.toContain('SECRET-BODY');
});

test('the audit export of a mock run carries the tool calls by name, never their contents', async () => {
  const runId = await finishedRun();
  const audit = await api.runs.audit(runId);
  expect(audit.runId).toBe(runId);
  expect(audit.entries.length).toBeGreaterThan(0);
  expect(audit.entries.every((e) => Object.keys(e.arguments).every((k) => k === 'path'))).toBe(true);
});

test('the tokens split into input, cached and output only when every cost record says how', () => {
  const ev = (type: string, payload: object, s: number): RunEvent =>
    ({ contractVersion: 1, type, runId: 'r', at: `2026-12-04T10:00:${String(s).padStart(2, '0')}.000Z`, payload, origin: { node: 'architect', step: 0, attempt: 1 } }) as unknown as RunEvent;
  const events = [
    ev('agent.started', { agent: 'architect', step: 'x' }, 0),
    ev('cost.updated', { cost: 0.002, tokens: 1500, cap: 1, remaining: 1, call: { input: 1200, cached: 800, output: 300 } }, 1),
    ev('cost.updated', { cost: 0.003, tokens: 1700, cap: 1, remaining: 1, call: { input: 150, cached: 0, output: 50 } }, 2),
  ];
  const t = buildTrace('r', 'done', events);
  expect(t.totals).toMatchObject({ tokens: 1700, inputTokens: 1350, cachedTokens: 800, outputTokens: 350 });
  expect(t.agents[0]).toMatchObject({ inputTokens: 1350, cachedTokens: 800, outputTokens: 350 });
  const older = buildTrace('r', 'done', [...events, ev('cost.updated', { cost: 0.004, tokens: 1900, cap: 1, remaining: 1 }, 3)]);
  expect(older.totals.inputTokens).toBeUndefined();
  expect(older.spans[0].outputTokens).toBeUndefined();
});
