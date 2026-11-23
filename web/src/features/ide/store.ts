import { create } from 'zustand';

export interface EditorGroup {
  files: string[];
  active: string | null;
  /** Show this file as a diff (from the Git panel). */
  diff: boolean;
}

interface IdeState {
  groups: EditorGroup[];
  focused: number;
  explorerTab: 'files' | 'search' | 'git';
  quickOpen: boolean;
  /** Line to reveal in the focused editor (search results). */
  line: number | undefined;
  /** Crew changes the developer accepted (their gutter marks go away). */
  accepted: Record<string, true>;
  branch: string;
  narrowPane: 'files' | 'editor' | 'terminal' | 'chat';

  open(path: string, opts?: { line?: number; diff?: boolean }): void;
  close(group: number, path: string): void;
  focus(group: number): void;
  toggleSplit(): void;
  setExplorerTab(t: IdeState['explorerTab']): void;
  setQuickOpen(open: boolean): void;
  accept(path: string): void;
  unaccept(path: string): void;
  setBranch(b: string): void;
  setNarrowPane(p: IdeState['narrowPane']): void;
}

export const useIde = create<IdeState>((set, get) => ({
  groups: [{ files: [], active: null, diff: false }],
  focused: 0,
  explorerTab: 'files',
  quickOpen: false,
  line: undefined,
  accepted: {},
  branch: 'main',
  narrowPane: 'files',

  open(path, opts = {}) {
    const { groups, focused } = get();
    const g = groups[focused] ?? groups[0];
    const files = g.files.includes(path) ? g.files : [...g.files, path];
    const next = groups.map((x, i) => (i === focused ? { files, active: path, diff: !!opts.diff } : x));
    set({ groups: next, line: opts.line, narrowPane: 'editor' });
  },
  close(group, path) {
    set({
      groups: get().groups.map((g, i) => {
        if (i !== group) return g;
        const files = g.files.filter((f) => f !== path);
        return { ...g, files, active: g.active === path ? files.at(-1) ?? null : g.active };
      }),
    });
  },
  focus(focused) { set({ focused }); },
  toggleSplit() {
    const { groups, focused } = get();
    if (groups.length > 1) { set({ groups: [groups[0]], focused: 0 }); return; }
    const g = groups[focused];
    set({ groups: [g, { files: g.active ? [g.active] : [], active: g.active, diff: false }], focused: 1 });
  },
  setExplorerTab(explorerTab) { set({ explorerTab }); },
  setQuickOpen(quickOpen) { set({ quickOpen }); },
  accept(path) { set({ accepted: { ...get().accepted, [path]: true } }); },
  unaccept(path) { const a = { ...get().accepted }; delete a[path]; set({ accepted: a }); },
  setBranch(branch) { set({ branch }); },
  setNarrowPane(narrowPane) { set({ narrowPane }); },
}));
