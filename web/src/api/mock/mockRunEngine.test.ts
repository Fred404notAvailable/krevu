import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';
import { createMockApi, type MockApi } from './index.ts';
import { memoryStore, type KeyValueStore } from './storage.ts';
import { replay } from '../../features/runs/runView.ts';
import { RUN_EVENT_TYPES } from '../events.ts';
import { diffLines, unifiedDiff, changedLines } from '../../lib/diff.ts';

let store: KeyValueStore;
let api: MockApi;

async function setup(s: KeyValueStore = memoryStore()) {
  store = s;
  api = createMockApi({ store, speed: () => 1 });
  if (!api.settings.get().modelKeys.length) api.settings.addModelKey('Anthropic', 'sk-test-123');
  const project = await api.projects.addDemo();
  api.settings.update({ projectId: project.id, setupComplete: true });
  return project;
}

async function startRun(prompt = 'Build a REST API with auth') {
  const project = await api.projects.addDemo();
  const chat = await api.chats.create({ projectId: project.id, prompt });
  const r = await api.runs.start({ chatId: chat.id, prompt });
  if (!r.ok) throw new Error(`blocked: ${r.reason}`);
  return { chat, runId: r.runId };
}

const view = (runId: string) => replay(runId, api.runs.events(runId));
const types = (runId: string) => api.runs.events(runId).map((e) => e.type);
/** Run every pending timer until the run waits for a person or ends. */
const settle = () => vi.runAllTimers();

beforeEach(async () => { vi.useFakeTimers(); await setup(); });
afterEach(() => { vi.useRealTimers(); });

describe('run simulator', () => {
  test('plays the whole lifecycle from events only', async () => {
    const { runId, chat } = await startRun();
    settle();
    let v = view(runId);
    expect(v.status).toBe('waiting');
    expect(v.gate?.kind).toBe('plan');
    expect(v.plan?.markdown).toContain('# Plan: Build a REST API with auth');
    expect(api.chats.get(chat.id)?.status).toBe('needs-you');

    api.runs.approve(runId, v.gate!.gateId);
    // Parallel build: the Developer's DB and API subagents are running at the same time.
    vi.advanceTimersByTime(1200);
    v = view(runId);
    expect(v.nodes.developer).toBe('running');
    expect([v.subagents.db, v.subagents.api_backend]).toEqual(['running', 'running']);

    settle();
    v = view(runId);
    const t = types(runId);
    expect(t.filter((x) => x === 'tests.failed')).toHaveLength(2);
    expect(t.filter((x) => x === 'heal.attempt')).toHaveLength(2);
    expect(t).toContain('tests.passed');
    expect(v.gate?.kind).toBe('review');
    expect(v.heal?.attempt).toBe(2);

    api.runs.approve(runId, v.gate!.gateId);
    v = view(runId);
    expect(v.status).toBe('done');
    expect(v.finished?.filesChanged).toBe(5);
    expect(v.finished?.testsPassing).toBe(5);
    expect(Object.values(v.nodes).every((s) => s === 'done')).toBe(true);
    expect(api.chats.get(chat.id)?.status).toBe('done');
    // The review approval keeps the changes in the project.
    expect(api.projects.files((await api.projects.addDemo()).id).map((f) => f.path)).toContain('src/users.ts');
  });

  test('emits every required event type with runId, at and a payload', async () => {
    const { runId } = await startRun();
    settle();
    api.runs.approve(runId, view(runId).gate!.gateId);
    settle();
    api.runs.approve(runId, view(runId).gate!.gateId);
    const seen = new Set(types(runId));
    for (const t of ['plan.proposed', 'gate.opened', 'gate.resolved', 'agent.started', 'agent.progress', 'agent.finished', 'file.changed', 'tests.started', 'tests.failed', 'heal.attempt', 'tests.passed', 'review.opened', 'run.finished', 'cost.updated'] as const) {
      expect(seen.has(t), t).toBe(true);
      expect(RUN_EVENT_TYPES).toContain(t);
    }
    for (const e of api.runs.events(runId)) {
      expect(e.runId).toBe(runId);
      // The contract: ISO 8601 times (UTC, milliseconds, Z) and a contract version on every event.
      expect(e.at).toMatch(/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$/);
      expect(Number.isNaN(Date.parse(e.at))).toBe(false);
      expect(e.contractVersion).toBe(1);
      expect(e.payload).toBeTypeOf('object');
    }
  });

  test('is deterministic: the same prompt gives the same events', async () => {
    const a = await startRun('Add a webhook route');
    settle();
    const b = await startRun('Add a webhook route');
    settle();
    expect(types(a.runId)).toEqual(types(b.runId));
    expect(view(a.runId).plan?.markdown).toBe(view(b.runId).plan?.markdown);
  });

  test('reject with a reason re-plans once, then stops', async () => {
    const { runId } = await startRun();
    settle();
    api.runs.reject(runId, view(runId).gate!.gateId, 'Use sessions, not JWT');
    settle();
    const v = view(runId);
    expect(v.plan?.version).toBe(2);
    expect(v.plan?.markdown).toContain('> Use sessions, not JWT');
    expect(v.gate?.kind).toBe('plan');
    api.runs.reject(runId, v.gate!.gateId, 'Still no');
    expect(view(runId).status).toBe('failed');
    expect(view(runId).failure?.reason).toBe('rejected');
  });

  test('pause waits for the next safe step; resume continues', async () => {
    const { runId } = await startRun();
    settle();
    api.runs.approve(runId, view(runId).gate!.gateId);
    vi.advanceTimersByTime(800);
    api.runs.pause(runId);
    vi.advanceTimersByTime(5000);
    expect(view(runId).status).toBe('paused');
    const n = api.runs.events(runId).length;
    vi.advanceTimersByTime(5000);
    expect(api.runs.events(runId).length).toBe(n);
    api.runs.resume(runId);
    settle();
    expect(view(runId).gate?.kind).toBe('review');
  });

  test('an edit by hand pauses the run, is recorded, and the crew keeps your version', async () => {
    const { runId } = await startRun();
    settle();
    api.runs.approve(runId, view(runId).gate!.gateId);
    vi.advanceTimersByTime(700 + 1400 + 50); // build started, db.ts written
    api.runs.userEdit(runId, 'src/auth.ts', '// mine\n');
    vi.advanceTimersByTime(3000);
    let v = view(runId);
    expect(v.status).toBe('paused');
    expect(v.pausedReason).toBe('user-edit');
    expect(v.activity.some((a) => a.text === 'You edited auth.ts')).toBe(true);
    api.runs.resume(runId);
    settle();
    v = view(runId);
    expect(v.activity.some((a) => a.text === 'Continuing from your edit to src/auth.ts.')).toBe(true);
    expect(v.files['src/auth.ts'].current).toBe('// mine\n');
    expect(v.activity.some((a) => a.text === 'Kept your version of src/auth.ts.')).toBe(true);
  });

  test('healing exhausted hands back; each action works', async () => {
    api.settings.update({ dev: { healingExhausted: true } });
    const go = async () => {
      const { runId } = await startRun();
      settle();
      api.runs.approve(runId, view(runId).gate!.gateId);
      settle();
      return runId;
    };
    // Retry with a hint
    let runId = await go();
    let v = view(runId);
    expect(v.status).toBe('handback');
    expect(v.handback?.attempts).toBe(5);
    expect(types(runId).filter((t) => t === 'heal.attempt')).toHaveLength(5);
    api.runs.retryWithHint(runId, 'Check that the user exists first');
    settle();
    v = view(runId);
    expect(v.gate?.kind).toBe('review');
    expect(v.heal?.hint).toBe('Check that the user exists first');
    // Edit by hand, then run the tests again
    runId = await go();
    api.runs.userEdit(runId, 'src/users.ts', 'fixed by hand\n');
    api.runs.resume(runId);
    settle();
    expect(view(runId).gate?.kind).toBe('review');
    // Roll back
    runId = await go();
    api.runs.rollBack(runId);
    v = view(runId);
    expect(v.status).toBe('failed');
    expect(v.failure?.reason).toBe('rolled-back');
    expect(Object.keys(v.files)).toHaveLength(0);
  });

  test('stop healing hands back', async () => {
    const { runId } = await startRun();
    settle();
    api.runs.approve(runId, view(runId).gate!.gateId);
    for (let i = 0; i < 200 && view(runId).status !== 'healing'; i++) vi.advanceTimersByTime(100);
    api.runs.stopHealing(runId);
    expect(view(runId).status).toBe('handback');
    expect(view(runId).handback?.reason).toBe('stopped');
  });

  test('a reload mid-run continues from the saved step', async () => {
    const { runId, chat } = await startRun();
    vi.advanceTimersByTime(1000); // part-way through planning
    const before = api.runs.events(runId).length;
    // A new page load over the same storage.
    api = createMockApi({ store, speed: () => 1 });
    expect(api.runs.events(runId)).toHaveLength(before);
    expect(api.chats.get(chat.id)?.status).toBe('running');
    api.engine.resumeAll();
    settle();
    expect(view(runId).gate?.kind).toBe('plan');
  });

  test('the cost cap pauses the run; raising it continues', async () => {
    api.settings.update({ costCap: 0.05 });
    const { runId } = await startRun();
    settle();
    let v = view(runId);
    expect(v.status).toBe('budget');
    expect(v.budget?.cap).toBe(0.05);
    api.runs.raiseCap(runId, 1);
    settle();
    v = view(runId);
    expect(v.gate?.kind).toBe('plan');
  });

  test('a gate before each file write, when switched on', async () => {
    api.settings.update({ approvals: { gateBeforeWrite: true } });
    const { runId } = await startRun();
    settle();
    api.runs.approve(runId, view(runId).gate!.gateId);
    settle();
    const v = view(runId);
    expect(v.gate?.kind).toBe('write');
    expect(v.gate?.path).toBe('src/db.ts');
    api.runs.approve(runId, v.gate!.gateId);
    settle();
    expect(view(runId).gate?.path).toBe('src/users.ts');
  });

  test('blocked starts say why', async () => {
    const project = await api.projects.addDemo();
    const chat = await api.chats.create({ projectId: project.id, prompt: 'x' });
    api.settings.update({ dev: { dockerDown: true } });
    expect(await api.runs.start({ chatId: chat.id, prompt: 'x' })).toEqual({ ok: false, reason: 'docker' });
    api.settings.update({ dev: { dockerDown: false, noModelKey: true } });
    expect(await api.runs.start({ chatId: chat.id, prompt: 'x' })).toEqual({ ok: false, reason: 'no-key' });
  });
});

describe('chats', () => {
  test('demo data covers every status and the special states', () => {
    api.settings.resetDemoData!();
    const list = api.chats.list();
    const by = Object.fromEntries(list.map((c) => [c.title, c]));
    expect(by['REST API with auth'].status).toBe('needs-you');
    expect(by['Fix login redirect'].status).toBe('done');
    expect(by['Add webhook route'].status).toBe('failed');
    expect(by['Rate limit the API'].folderMissing).toBe(true);
    expect(by['Refactor the billing module'].messages.length).toBeGreaterThan(40);
    expect(list[0].title).toBe('REST API with auth');
  });

  test('search, pin, rename, archive, delete with undo, duplicate, export', async () => {
    const project = await api.projects.addDemo();
    const a = await api.chats.create({ projectId: project.id, prompt: 'Fix the login redirect' });
    const b = await api.chats.create({ projectId: project.id, prompt: 'Add a webhook route' });
    api.chats.append(a.id, { role: 'crew', text: 'Tests passing, 3 files changed' });
    expect(api.chats.list({ query: 'webhook' }).map((c) => c.id)).toEqual([b.id]);
    expect(api.chats.list({ query: '3 files' }).map((c) => c.id)).toEqual([a.id]);
    api.chats.pin(a.id, true);
    expect(api.chats.list()[0].id).toBe(a.id);
    api.chats.rename(a.id, 'Login redirect');
    expect(api.chats.get(a.id)?.title).toBe('Login redirect');
    api.chats.archive(b.id, true);
    expect(api.chats.list().map((c) => c.id)).not.toContain(b.id);
    api.chats.remove(a.id);
    expect(api.chats.get(a.id)).toBeUndefined();
    api.chats.restore(a.id);
    expect(api.chats.get(a.id)?.title).toBe('Login redirect');
    const d = await api.chats.duplicate(a.id);
    expect(d.title).toBe('Login redirect (copy)');
    expect(api.chats.exportMarkdown(a.id)).toContain('# Login redirect');
  });
});

describe('diff', () => {
  test('line diff, unified diff and changed lines', () => {
    expect(diffLines('a\nb\nc', 'a\nx\nc').map((o) => o.kind)).toEqual(['same', 'add', 'del', 'same']);
    expect(unifiedDiff('f.ts', 'a\nb', 'a\nc')).toContain('+c');
    expect(changedLines('a\nb', 'a\nb\nc')).toEqual([3]);
    expect(changedLines(null, 'x\ny')).toEqual([1, 2]);
  });
});
