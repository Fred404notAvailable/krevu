import { AGENTS, SUBAGENTS, type AgentId, type DeveloperSubagent } from '../../../api';
import type { NodeState, RunView } from '../../runs/runView';

/** One step per agent, in the order a run reaches them. */
export type StepId = AgentId;
export type StepState = NodeState | 'healing';

export interface Step {
  id: StepId;
  label: string;
  /** The label in the strip, where seven steps must fit ("Prompt" for the Prompt optimizer). */
  short: string;
  state: StepState;
  word: string;
  /** For the Developer: the subagents that have started, with their states. */
  subagents: Array<{ id: DeveloperSubagent; label: string; state: NodeState }>;
}

const WORD: Record<StepState, string> = {
  waiting: 'Waiting', running: 'Running', done: 'Done', gate: 'Needs you', failed: 'Failed', healing: 'Healing',
};

/** The seven steps of the strip, from the run view. QA shows Healing while the heal loop runs. */
export function stepsFor(v: RunView | null): Step[] {
  return AGENTS.map(({ id, label }) => {
    let state: StepState = v ? v.nodes[id] : 'waiting';
    if (id === 'qa' && v?.failedNode === 'qa') state = v.status === 'healing' ? 'healing' : 'failed';
    const subagents = id === 'developer'
      ? SUBAGENTS.filter((s) => v?.subagents[s.id]).map((s) => ({ id: s.id, label: s.label, state: v!.subagents[s.id] as NodeState }))
      : [];
    const shown = id === 'developer' && subagents.length > 1 ? `${label} · ${subagents.length}` : label;
    return { id, label: shown, short: id === 'prompt_optimizer' ? 'Prompt' : shown, state, word: WORD[state], subagents };
  });
}

/** "7 of 7 steps done": the seven agents of the crew. */
export function agentsDone(v: RunView | null): { done: number; total: number } {
  const all = Object.values(v?.nodes ?? {});
  return { done: all.filter((s) => s === 'done').length, total: all.length || AGENTS.length };
}
