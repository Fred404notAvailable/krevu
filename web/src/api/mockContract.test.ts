/**
 * Every event the mock backend emits follows the contract (contracts/schema).
 * The mock and a real backend are interchangeable only if both speak it, so a
 * full simulated run, and the paths that stop, reject, pause and give up, are
 * all checked against the schema files themselves.
 */
import { readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';
import type { RunEvent } from './events.ts';
import { createMockApi, type MockApi } from './mock/index.ts';
import { memoryStore } from './mock/storage.ts';

type Schema = {
  $ref?: string; $defs?: Record<string, Schema>; oneOf?: Schema[]; anyOf?: Schema[]; enum?: unknown[]; const?: unknown;
  type?: string | string[]; required?: string[]; properties?: Record<string, Schema>; additionalProperties?: boolean;
  items?: Schema; minimum?: number; minLength?: number; minItems?: number; pattern?: string;
};

const DIR = fileURLToPath(new URL('../../../contracts/schema', import.meta.url));
const FILES: Record<string, Schema> = Object.fromEntries(
  readdirSync(DIR).filter((f) => f.endsWith('.schema.json')).map((f) => [f, JSON.parse(readFileSync(join(DIR, f), 'utf8'))]),
);

/** Resolve `#/$defs/X` (in `file`) or `other.schema.json#/$defs/X`; returns the node and the file it lives in. */
function resolve(s: Schema, file: string): [Schema, string] {
  if (!s.$ref) return [s, file];
  const [target, frag] = s.$ref.split('#');
  const inFile = target || file;
  let node: unknown = FILES[inFile];
  for (const part of frag.replace(/^\//, '').split('/')) node = (node as Record<string, unknown>)[part];
  return resolve(node as Schema, inFile);
}

const typeOf = (v: unknown) => (v === null ? 'null' : Array.isArray(v) ? 'array' : Number.isInteger(v) ? 'integer' : typeof v);

/** The JSON Schema keywords the contract uses. Returns problems; empty when valid. */
function check(value: unknown, schema: Schema, file: string, at = '$'): string[] {
  const [s, f] = resolve(schema, file);
  if (s.oneOf) {
    const ok = s.oneOf.filter((alt) => check(value, alt, f, at).length === 0).length;
    return ok === 1 ? [] : [`${at}: matches ${ok} of oneOf`];
  }
  if (s.anyOf) return s.anyOf.some((alt) => check(value, alt, f, at).length === 0) ? [] : [`${at}: matches none of anyOf`];
  const out: string[] = [];
  if (s.enum && !s.enum.includes(value)) out.push(`${at}: ${JSON.stringify(value)} not in ${JSON.stringify(s.enum)}`);
  if ('const' in s && s.const !== value) out.push(`${at}: expected ${JSON.stringify(s.const)}`);
  if (s.type) {
    const want = Array.isArray(s.type) ? s.type : [s.type];
    const got = typeOf(value);
    if (!want.includes(got) && !(got === 'integer' && want.includes('number'))) out.push(`${at}: ${got}, want ${want.join('|')}`);
  }
  if (typeof value === 'number' && s.minimum !== undefined && value < s.minimum) out.push(`${at}: below ${s.minimum}`);
  if (typeof value === 'string' && s.minLength !== undefined && value.length < s.minLength) out.push(`${at}: too short`);
  if (typeof value === 'string' && s.pattern && !new RegExp(s.pattern).test(value)) out.push(`${at}: does not match ${s.pattern}`);
  if (Array.isArray(value)) {
    if (s.minItems !== undefined && value.length < s.minItems) out.push(`${at}: fewer than ${s.minItems} items`);
    if (s.items) value.forEach((v, i) => out.push(...check(v, s.items as Schema, f, `${at}[${i}]`)));
  }
  if (value && typeof value === 'object' && !Array.isArray(value)) {
    const obj = value as Record<string, unknown>;
    for (const k of s.required ?? []) if (obj[k] === undefined) out.push(`${at}.${k}: required`);
    for (const [k, v] of Object.entries(obj)) {
      if (v === undefined) continue;
      const p = s.properties?.[k];
      if (p) out.push(...check(v, p, f, `${at}.${k}`));
      else if (s.additionalProperties === false) out.push(`${at}.${k}: not in the contract`);
    }
  }
  return out;
}

const checkEvent = (e: RunEvent) => check(e, FILES['run-event.schema.json'], 'run-event.schema.json').map((p) => `${e.type} ${p}`);

describe('the mock backend speaks the contract', () => {
  let api: MockApi;
  beforeEach(() => {
    vi.useFakeTimers();
    api = createMockApi({ store: memoryStore(), speed: () => 1 });
    api.settings.addModelKey('Anthropic', 'sk-test-123');
  });
  afterEach(() => { vi.useRealTimers(); });

  async function start() {
    const project = await api.projects.addDemo();
    api.settings.update({ projectId: project.id, setupComplete: true });
    const chat = await api.chats.create({ projectId: project.id, prompt: 'Build a REST API with auth' });
    const r = await api.runs.start({ chatId: chat.id, prompt: 'Build a REST API with auth' });
    if (!r.ok) throw new Error(r.reason);
    return r.runId;
  }
  const gate = (runId: string) => {
    const g = api.runs.events(runId).filter((e) => e.type === 'gate.opened').at(-1);
    return g?.type === 'gate.opened' ? g.payload.gateId : '';
  };

  test('the checker refuses what the contract forbids', () => {
    const ok = { contractVersion: 1, type: 'agent.started', runId: 'r', at: '2026-12-02T09:30:00.000Z', payload: { agent: 'architect', step: 'x' } } as RunEvent;
    expect(checkEvent(ok)).toEqual([]);
    expect(checkEvent({ ...ok, payload: { agent: 'apiDev', step: 'x' } } as unknown as RunEvent)).not.toEqual([]);
    expect(checkEvent({ ...ok, payload: { agent: 'architect' } } as unknown as RunEvent)).not.toEqual([]);
    expect(checkEvent({ ...ok, payload: { agent: 'architect', step: 'x', extra: 1 } } as unknown as RunEvent)).not.toEqual([]);
  });

  test('a whole run: every event, including the new ones, follows the contract', async () => {
    const runId = await start();
    vi.runAllTimers();
    api.runs.approve(runId, gate(runId));
    vi.runAllTimers();
    api.runs.approve(runId, gate(runId));
    vi.runAllTimers();
    const events = api.runs.events(runId);
    const types = new Set(events.map((e) => e.type));
    for (const t of ['skills.selected', 'tool.requested', 'tool.decided', 'tool.result', 'security.findings', 'review.verdict', 'commit.created', 'run.finished'] as const) {
      expect(types, t).toContain(t);
    }
    expect(events.flatMap(checkEvent)).toEqual([]);
  });

  test('reject, pause, edit, steer and stop also follow it', async () => {
    const runId = await start();
    vi.runAllTimers();
    api.runs.reject(runId, gate(runId), 'Use sessions, not JWT.');
    vi.runAllTimers();
    api.runs.approve(runId, gate(runId));
    vi.advanceTimersByTime(1500);
    api.runs.steer(runId, 'Keep the routes small.');
    api.runs.pause(runId);
    vi.runAllTimers();
    api.runs.userEdit(runId, 'src/auth.ts', '// mine\n');
    api.runs.resume(runId);
    vi.advanceTimersByTime(2000);
    api.runs.stop(runId);
    const events = api.runs.events(runId);
    expect(events.map((e) => e.type)).toContain('run.stopped');
    expect(events.flatMap(checkEvent)).toEqual([]);
  });

  test('giving up and rolling back follow it', async () => {
    api.settings.update({ dev: { healingExhausted: true } });
    const runId = await start();
    vi.runAllTimers();
    api.runs.approve(runId, gate(runId));
    vi.runAllTimers();
    api.runs.rollBack(runId);
    const events = api.runs.events(runId);
    expect(events.map((e) => e.type)).toContain('heal.exhausted');
    expect(events.flatMap(checkEvent)).toEqual([]);
  });
});
