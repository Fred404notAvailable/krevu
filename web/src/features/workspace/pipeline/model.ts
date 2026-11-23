import type { AgentId } from '../../../api';
import type { NodeState, RunView } from '../../runs/runView';

export const DEVS: AgentId[] = ['apiDev', 'dbDev', 'authDev'];

export type StepId = 'architect' | 'build' | 'tests' | 'review';
export type StepState = NodeState | 'healing';

export interface Step {
  id: StepId;
  label: string;
  state: StepState;
  word: string;
  /** The agents behind this step (Build is the three devs). */
  agents: AgentId[];
}

const WORD: Record<StepState, string> = {
  waiting: 'Waiting', running: 'Running', done: 'Done', gate: 'Needs you', failed: 'Failed', healing: 'Healing',
};

/** The four steps of the strip, from the run view. */
export function stepsFor(v: RunView | null): Step[] {
  const n = (a: AgentId): NodeState => (v ? v.nodes[a] : 'waiting');
  const devs = DEVS.map(n);
  const build: NodeState = devs.includes('failed') ? 'failed'
    : devs.includes('running') ? 'running'
    : devs.every((s) => s === 'done') ? 'done'
    : 'waiting';
  const testsFailed = v?.failedNode === 'tests';
  const tests: StepState = testsFailed ? (v?.status === 'healing' ? 'healing' : 'failed') : n('tests');
  const steps: Array<Omit<Step, 'word'>> = [
    { id: 'architect', label: 'Architect', state: n('architect'), agents: ['architect'] },
    { id: 'build', label: 'Build · 3', state: build, agents: DEVS },
    { id: 'tests', label: 'Tests', state: tests, agents: ['tests'] },
    { id: 'review', label: 'Review', state: n('review'), agents: ['review'] },
  ];
  return steps.map((s) => ({ ...s, word: WORD[s.state] }));
}

/** "6 of 6 steps done": the six agents of the crew. */
export function agentsDone(v: RunView | null): { done: number; total: number } {
  const all = Object.values(v?.nodes ?? {});
  return { done: all.filter((s) => s === 'done').length, total: all.length || 6 };
}
