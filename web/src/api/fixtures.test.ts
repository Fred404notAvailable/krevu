/**
 * The contract fixtures (contracts/fixtures) through the generated TypeScript
 * types. The type maps below are checked by the compiler against the generated
 * unions (a missing or extra member is a type error), and every valid fixture is
 * loaded and run through the code that uses those types.
 */
import { readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { describe, expect, test } from 'vitest';
import { replay } from '../features/runs/runView.ts';
import { RUN_EVENT_TYPES } from './events.ts';
import type { AgentId, DeveloperSubagent, Plan, RunEvent, ToolMessage, WorkerCommand } from './generated/contracts.ts';
import { planProblems } from './planRules.ts';

const FIXTURES = fileURLToPath(new URL('../../../contracts/fixtures', import.meta.url));

// Exhaustive by type: adding or removing a union member without updating these is a compile error.
const COMMAND_TYPES: Record<WorkerCommand['type'], true> = {
  start_run: true, resume_run: true, stop_run: true, pause_run: true, continue_run: true, raise_cap: true, recover_run: true,
  stop_healing: true, retry_with_hint: true,
};
const TOOL_TYPES: Record<ToolMessage['type'], true> = { tool_request: true, tool_result: true, tool_error: true, tool_needs_approval: true };
const AGENTS: Record<AgentId, true> = { prompt_optimizer: true, architect: true, developer: true, security: true, qa: true, review: true, devops: true };
const SUBAGENTS: Record<DeveloperSubagent, true> = { db: true, api_backend: true, frontend: true, test_engineer: true };

function load<T>(kind: string): Array<{ name: string; value: T }> {
  const dir = join(FIXTURES, 'valid', kind);
  return readdirSync(dir).filter((f) => f.endsWith('.json')).sort()
    .map((f) => ({ name: f, value: JSON.parse(readFileSync(join(dir, f), 'utf8')) as T }));
}

describe('contract fixtures through the generated types', () => {
  test('every valid event fixture has a known type and replays into a run view', () => {
    const events = load<RunEvent>('run-event');
    expect(events.length).toBeGreaterThanOrEqual(RUN_EVENT_TYPES.length);
    for (const { name, value } of events) {
      expect(RUN_EVENT_TYPES, name).toContain(value.type);
      expect(value.contractVersion, name).toBe(1);
      const v = replay(value.runId, [value]);
      expect(v.lastAt, name).toBe(Date.parse(value.at));
      if ('agent' in value.payload && value.payload.agent && value.payload.agent !== 'user') expect(AGENTS[value.payload.agent], name).toBe(true);
      if ('subagent' in value.payload && value.payload.subagent) expect(SUBAGENTS[value.payload.subagent], name).toBe(true);
    }
    // Every event type has at least one fixture.
    expect(new Set(events.map((e) => e.value.type))).toEqual(new Set(RUN_EVENT_TYPES));
  });

  test('every valid command and tool fixture is a member of its union', () => {
    for (const { name, value } of load<WorkerCommand>('command')) expect(COMMAND_TYPES[value.type], name).toBe(true);
    for (const { name, value } of load<ToolMessage>('tool')) expect(TOOL_TYPES[value.type], name).toBe(true);
    expect(new Set(load<WorkerCommand>('command').map((c) => c.value.type))).toEqual(new Set(Object.keys(COMMAND_TYPES)));
    expect(new Set(load<ToolMessage>('tool').map((c) => c.value.type))).toEqual(new Set(Object.keys(TOOL_TYPES)));
  });

  test('every valid plan fixture keeps the plan rules', () => {
    for (const { name, value } of load<Plan>('plan')) expect(planProblems(value), name).toEqual([]);
  });
});
