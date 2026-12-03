import { describe, expect, it } from 'vitest';
import type { RunEvent } from '../../api';
import { readRunView } from './hooks';
import { latestAttempts, replay } from './runView';
import recording from './restart-mid-architect.json';

/**
 * A recording of a real graph run (worker/tests/test_graph.py keeps it in step): the worker died
 * inside the Architect's node after its first events reached the API, started again, and the
 * Architect's node ran again from its start as attempt 2.
 */
const events = recording as unknown as RunEvent[];
const architect = (v: ReturnType<typeof replay>) => v.activity.filter((a) => a.agent === 'architect');

describe('a step restarted after a worker restart', () => {
  it('keeps every attempt in the history, and the view shows the latest attempt once', () => {
    const attempts = events.filter((e) => e.type === 'agent.started' && e.payload.agent === 'architect').map((e) => e.origin?.attempt);
    expect(attempts).toEqual([1, 2]);

    const shown = latestAttempts(events);
    expect(shown.filter((e) => e.type === 'agent.started' && e.payload.agent === 'architect')).toHaveLength(1);
    expect(shown.some((e) => e.origin?.attempt === 1 && e.origin.node === 'architect')).toBe(false);

    const view = replay('run_graph', events);
    // The Architect's progress line appears once, not once per attempt; its log once too.
    const lines = architect(view).map((a) => a.text);
    expect(new Set(lines).size).toBe(lines.length);
    expect(view.logs.filter((l) => l.agent === 'architect')).toHaveLength(1);
    expect(view.nodes.architect).toBe('gate');
    expect(view.gate?.title).toBe('Approve the plan?');
    // Nothing else is dropped: the optimizer's only attempt and the restart note stay.
    expect(view.skills.map((s) => s.name)).toEqual(['api-design-principles', 'owasp-audit']);
  });

  it('the live view drops the superseded attempt when the later one arrives', () => {
    const before = events.findIndex((e) => e.type === 'run.resumed');
    const stored: RunEvent[] = events.slice(0, before);
    const runs = { events: () => stored } as unknown as Parameters<typeof readRunView>[0];
    const midway = readRunView(runs, 'run_graph');
    expect(midway.logs.filter((l) => l.agent === 'architect')).toHaveLength(1);
    stored.push(...events.slice(before));
    const after = readRunView(runs, 'run_graph');
    expect(after.logs.filter((l) => l.agent === 'architect')).toHaveLength(1);
    expect(after).toEqual(replay('run_graph', events));
  });
});
