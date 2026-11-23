import { usePersistentState } from '../../lib/useMedia';

/** The IDE's pane sizes and collapsed panes, remembered in localStorage (krevu.ide.layout). */
export interface IdeLayout {
  /** Explorer width, px. */
  explorer: number;
  /** Chat dock width, px. */
  dock: number;
  /** Share of the centre column the editor takes while the terminal is open. */
  editor: number;
  explorerCollapsed: boolean;
  terminal: 'open' | 'collapsed';
  dockCollapsed: boolean;
}

export const IDE_KEY = 'krevu.ide.layout';

/** Terminal at about 35 % of the column when it opens; collapsed by default. */
export const IDE_DEFAULT: IdeLayout = { explorer: 240, dock: 340, editor: 0.65, explorerCollapsed: false, terminal: 'collapsed', dockCollapsed: false };

export const IDE_MIN = { explorer: 180, dock: 300, centre: 360, editorPx: 160, terminalPx: 96 };

export function useIdeLayout() {
  const [stored, setStored] = usePersistentState<Partial<IdeLayout>>(IDE_KEY, {});
  const layout: IdeLayout = { ...IDE_DEFAULT, ...stored };
  const set = (patch: Partial<IdeLayout>) => setStored((s) => ({ ...s, ...patch }));
  return { layout, set };
}
