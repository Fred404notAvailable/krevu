import { create } from 'zustand';

interface ShellState {
  paletteOpen: boolean;
  openPalette(): void;
  closePalette(): void;
  /** Bumped by "Toggle rail" in the palette; the rail listens. */
  railToggles: number;
  toggleRail(): void;
}

export const useShell = create<ShellState>((set, get) => ({
  paletteOpen: false,
  openPalette: () => set({ paletteOpen: true }),
  closePalette: () => set({ paletteOpen: false }),
  railToggles: 0,
  toggleRail: () => set({ railToggles: get().railToggles + 1 }),
}));

/** Narrow screens: bottom bar instead of the rail, 3,000-particle budget. */
export const NARROW_QUERY = '(max-width: 899px)';

/** Live particles per screen, everything included. */
export const PARTICLE_BUDGET = { desktop: 6000, narrow: 3000 } as const;
