import { createContext, useContext, useState, type ReactNode } from 'react';
import { createPortal } from 'react-dom';
import { useLocation } from 'react-router';
import { Kbd } from '../../components/Button';
import { ParticleIcon } from '../../particles/ParticleSurface';
import { isMac } from '../../lib/keys';
import { navFor } from './nav';
import { useShell } from './store';

const SlotContext = createContext<{ node: HTMLElement | null; set: (n: HTMLElement | null) => void } | null>(null);

export function TopBarProvider({ children }: { children: ReactNode }) {
  const [node, set] = useState<HTMLElement | null>(null);
  return <SlotContext.Provider value={{ node, set }}>{children}</SlotContext.Provider>;
}

/** A page puts its own controls in the top bar by rendering them inside <TopBarContent>. */
export function TopBarContent({ children }: { children: ReactNode }) {
  const ctx = useContext(SlotContext);
  return ctx?.node ? createPortal(children, ctx.node) : null;
}

export function PaletteHint() {
  const open = useShell((s) => s.openPalette);
  return (
    // One search field (it opens the command palette).
    <button type="button" onClick={open} aria-label={`Search or jump ${isMac() ? 'Cmd' : 'Ctrl'} K`} className="flex h-8 shrink-0 items-center gap-2 rounded-[8px] px-2 text-[13px] text-mute hover:text-bone min-[900px]:w-[220px] min-[900px]:bg-ink min-[900px]:px-3">
      <ParticleIcon name="search" className="h-4 w-4" />
      <span className="hidden flex-1 text-left min-[900px]:inline">Search or jump</span>
      <span className="hidden min-[900px]:inline"><Kbd>{isMac() ? '⌘ K' : 'Ctrl K'}</Kbd></span>
    </button>
  );
}

/** The top bar: page controls on the left (from the page), the palette hint on the right. */
export function TopBar() {
  const ctx = useContext(SlotContext);
  const { pathname } = useLocation();
  const nav = navFor(pathname);
  return (
    <header className="flex h-12 shrink-0 items-center gap-3 px-3 min-[900px]:px-4">
      <div ref={ctx?.set} className="flex min-w-0 flex-1 items-center gap-3">
      </div>
      <span className="sr-only" aria-live="polite">{nav?.label}</span>
      <PaletteHint />
    </header>
  );
}
