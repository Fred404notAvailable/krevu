import { create } from 'zustand';
import type { AgentId, StartBlock } from '../../api';

export type EditorTab = 'plan' | 'editor' | 'diff' | 'ide' | 'preview' | 'security' | 'review' | 'trace';
export type TermTab = 'terminal' | 'tests' | 'output' | 'problems';
export type NarrowPane = 'run' | 'code' | 'terminal';

interface WorkspaceState {
  /** The open chat in each project (kept in localStorage). */
  chatByProject: Record<string, string | null>;
  /** The pipeline step that the editor, terminal and feed are showing (null: everything). */
  selectedAgent: AgentId | null;
  tab: EditorTab;
  openFiles: string[];
  activeFile: string | null;
  diffFile: string | null;
  termTab: TermTab;
  narrowPane: NarrowPane;
  /** Terminal: open, or a 32 px status bar. Set by the run state; the user can toggle it (Ctrl or Cmd + J). */
  terminal: 'open' | 'collapsed';
  /** While building, the editor follows the file being written until the user opens a file themselves. */
  follow: boolean;
  /** The activity feed is folded away (a finished run). */
  feedCollapsed: boolean;
  /** The plan is being edited at the gate. */
  editingPlan: boolean;
  planDraft: string;
  /** "Reject" was pressed: the reason box is open. */
  rejecting: boolean;
  /** A prompt waiting for the user (e.g. an example prompt clicked). */
  draft: string;
  /** Why the last start was blocked (shown beside the prompt box). */
  blocked: StartBlock | null;
  setBlocked(b: StartBlock | null): void;

  setChat(projectId: string, chatId: string | null): void;
  select(agent: AgentId | null): void;
  /** Open a file. `auto` is the layout following the run; anything else is the user's choice. */
  openFile(path: string, tab?: EditorTab, auto?: boolean): void;
  setTerminal(t: 'open' | 'collapsed'): void;
  setFollow(f: boolean): void;
  setFeedCollapsed(c: boolean): void;
  closeFile(path: string): void;
  setTab(t: EditorTab): void;
  setDiffFile(p: string | null): void;
  setTermTab(t: TermTab): void;
  setNarrowPane(p: NarrowPane): void;
  startEditPlan(markdown: string): void;
  setPlanDraft(s: string): void;
  stopEditPlan(): void;
  setRejecting(r: boolean): void;
  setDraft(s: string): void;
  resetRunUi(): void;
}

const KEY = 'krevu.ws.chatByProject';

interface ChatUi { openFiles: string[]; activeFile: string | null; diffFile: string | null; tab: EditorTab }
const uiKey = (chatId: string) => `krevu.ws.ui.${chatId}`;
function saveUi(chatId: string, ui: ChatUi) {
  try { window.localStorage.setItem(uiKey(chatId), JSON.stringify(ui)); } catch { /* blocked */ }
}
function loadUi(chatId: string): ChatUi | null {
  try { return JSON.parse(window.localStorage.getItem(uiKey(chatId)) ?? 'null') as ChatUi | null; } catch { return null; }
}

/** Keep the open chat's files and tab saved as they change (survives a reload). */
export function persistChatUi(chatId: string | null) {
  if (!chatId) return;
  const s = useWorkspace.getState();
  saveUi(chatId, { openFiles: s.openFiles, activeFile: s.activeFile, diffFile: s.diffFile, tab: s.tab });
}

/** On load, restore the open chat's files and tab. */
export function restoreChatUi(chatId: string | null) {
  const ui = chatId ? loadUi(chatId) : null;
  if (ui) useWorkspace.setState(ui);
}
const load = (): Record<string, string | null> => {
  try { return JSON.parse(window.localStorage.getItem(KEY) ?? '{}') as Record<string, string | null>; } catch { return {}; }
};

export const useWorkspace = create<WorkspaceState>((set, get) => ({
  chatByProject: typeof window === 'undefined' ? {} : load(),
  selectedAgent: null,
  tab: 'plan',
  openFiles: [],
  activeFile: null,
  diffFile: null,
  termTab: 'terminal',
  narrowPane: 'run',
  terminal: 'collapsed',
  follow: true,
  feedCollapsed: false,
  editingPlan: false,
  planDraft: '',
  rejecting: false,
  draft: '',
  blocked: null,
  setBlocked(blocked) { set({ blocked }); },

  setChat(projectId, chatId) {
    const prev = get().chatByProject[projectId];
    const s = get();
    // Each chat remembers its open files, tab and diff, so reopening it restores them.
    if (prev) saveUi(prev, { openFiles: s.openFiles, activeFile: s.activeFile, diffFile: s.diffFile, tab: s.tab });
    const next = { ...s.chatByProject, [projectId]: chatId };
    try { window.localStorage.setItem(KEY, JSON.stringify(next)); } catch { /* blocked */ }
    set({ chatByProject: next });
    get().resetRunUi();
    const ui = chatId ? loadUi(chatId) : null;
    if (ui) set(ui);
  },
  select(agent) { set({ selectedAgent: agent }); },
  openFile(path, tab = 'editor', auto = false) {
    const files = get().openFiles.includes(path) ? get().openFiles : [...get().openFiles, path];
    const nextTab = auto && get().tab === 'ide' ? 'ide' : tab;
    set({ openFiles: files, activeFile: path, tab: nextTab, diffFile: nextTab === 'diff' ? path : get().diffFile, follow: auto ? get().follow : false });
  },
  setTerminal(terminal) { set({ terminal }); },
  setFollow(follow) { set({ follow }); },
  setFeedCollapsed(feedCollapsed) { set({ feedCollapsed }); },
  closeFile(path) {
    const files = get().openFiles.filter((f) => f !== path);
    set({ openFiles: files, activeFile: get().activeFile === path ? files.at(-1) ?? null : get().activeFile });
  },
  setTab(tab) { set({ tab }); },
  setDiffFile(diffFile) { set({ diffFile }); },
  setTermTab(termTab) { set({ termTab }); },
  setNarrowPane(narrowPane) { set({ narrowPane }); },
  startEditPlan(markdown) { set({ editingPlan: true, planDraft: markdown, tab: 'plan' }); },
  setPlanDraft(planDraft) { set({ planDraft }); },
  stopEditPlan() { set({ editingPlan: false }); },
  setRejecting(rejecting) { set({ rejecting }); },
  setDraft(draft) { set({ draft }); },
  resetRunUi() {
    set({ selectedAgent: null, tab: 'plan', openFiles: [], activeFile: null, diffFile: null, editingPlan: false, rejecting: false, termTab: 'terminal' });
  },
}));

/** The text "Edit plan" starts from: the Markdown, or the plan as JSON when the backend edits plans that way. */
export function planDraft(format: 'markdown' | 'json' | undefined, markdown: string, plan: unknown): string {
  return format === 'json' && plan ? JSON.stringify(plan, null, 2) : markdown;
}
