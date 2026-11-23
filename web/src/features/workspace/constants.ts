import type { NodeState } from '../runs/runView';

export const EXAMPLE_PROMPTS = ['Build a REST API with auth', 'Fix the login redirect', 'Add a webhook route'];

export const STATE_WORD: Record<NodeState, string> = { waiting: 'Waiting', running: 'Running', done: 'Done', gate: 'Needs you', failed: 'Failed' };
