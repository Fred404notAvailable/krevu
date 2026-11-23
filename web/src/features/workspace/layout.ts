import { usePersistentState } from '../../lib/useMedia';
import type { RunView } from '../runs/runView';
import type { EditorTab, TermTab } from './store';

export interface Layout {
  /** Run panel width, px. */
  run: number;
  /** Share of the centre column given to the editor when the terminal is open. */
  editor: number;
}

export const MIN = { run: 300, centre: 420, editorPx: 160, terminalPx: 120 };

/** The run states the layout follows. */
export type LayoutState = 'empty' | 'waiting' | 'building' | 'healing' | 'handback' | 'finished';

export interface StateLayout {
  /** The centre tab to show. */
  tab: EditorTab;
  terminal: 'hidden' | 'collapsed' | 'open';
  termTab: TermTab;
  run: 'hidden' | 'open';
  /** Default sizes for this state (a manual change is remembered per state). */
  sizes: Layout;
  /** The activity feed starts collapsed. */
  feedCollapsed: boolean;
}

export function layoutState(v: RunView | null, hasChat: boolean): LayoutState {
  if (!hasChat || !v) return hasChat ? 'building' : 'empty';
  switch (v.status) {
    case 'waiting': return 'waiting';
    case 'healing': return 'healing';
    case 'handback': return 'handback';
    case 'done':
    case 'failed': return 'finished';
    default: return 'building';
  }
}

const RUN_W = 360;

/**
 * What the Workspace shows in each run state (density brief, step 5):
 * the human's next decision gets the room, everything else steps back.
 */
export function layoutForState(s: LayoutState, gateKind?: 'plan' | 'write' | 'review'): StateLayout {
  switch (s) {
    case 'empty':
      return { tab: 'plan', terminal: 'hidden', termTab: 'terminal', run: 'hidden', sizes: { run: RUN_W, editor: 1 }, feedCollapsed: false };
    case 'waiting':
      // A plan gate shows the plan; a write or review gate shows what would change.
      return { tab: gateKind && gateKind !== 'plan' ? 'diff' : 'plan', terminal: 'collapsed', termTab: 'terminal', run: 'open', sizes: { run: RUN_W, editor: 1 }, feedCollapsed: false };
    case 'building':
      return { tab: 'editor', terminal: 'collapsed', termTab: 'terminal', run: 'open', sizes: { run: RUN_W, editor: 1 }, feedCollapsed: false };
    case 'healing':
      return { tab: 'diff', terminal: 'open', termTab: 'tests', run: 'open', sizes: { run: RUN_W, editor: 0.6 }, feedCollapsed: false };
    case 'handback':
      return { tab: 'diff', terminal: 'open', termTab: 'tests', run: 'open', sizes: { run: RUN_W, editor: 0.6 }, feedCollapsed: false };
    case 'finished':
      return { tab: 'diff', terminal: 'collapsed', termTab: 'tests', run: 'open', sizes: { run: RUN_W, editor: 1 }, feedCollapsed: true };
  }
}

/** Manual sizes, remembered per project and per run state in localStorage. */
export function useLayout(projectId: string, state: LayoutState) {
  const defaults = layoutForState(state).sizes;
  const [layout, setLayout] = usePersistentState<Layout | null>(`krevu.layout.${projectId || 'none'}.${state}`, null);
  const value: Layout = layout ? { run: layout.run, editor: layout.editor < 1 ? layout.editor : defaults.editor < 1 ? defaults.editor : 0.6 } : { ...defaults, editor: defaults.editor < 1 ? defaults.editor : 0.6 };
  return {
    layout: value,
    setLayout: (l: Layout | ((p: Layout) => Layout)) => setLayout(typeof l === 'function' ? l(value) : l),
    reset: () => setLayout(null),
  };
}
