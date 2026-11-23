import { useEffect, useRef, useState } from 'react';
import { NavLink, useLocation } from 'react-router';
import { ParticleIcon } from '../../particles/ParticleSurface';
import { Wordmark } from '../../components/Wordmark';
import { useSession } from '../../api';
import { useMedia, usePersistentState } from '../../lib/useMedia';
import { useWaitingCount } from '../runs/hooks';
import { NAV, navFor, type NavItem } from './nav';
import { useShell } from './store';

export function Badge({ count }: { count: number }) {
  if (!count) return null;
  return (
    <span className="ml-auto inline-flex h-[18px] min-w-[18px] items-center justify-center rounded-full bg-signal px-1 font-mono text-[10px] font-medium leading-none text-ink">
      {count}
      <span className="sr-only"> waiting for you</span>
    </span>
  );
}

function RailLink({ item, collapsed, active, badge }: { item: NavItem; collapsed: boolean; active: boolean; badge: number }) {
  return (
    <NavLink
      to={item.to}
      end={item.to === '/'}
      aria-current={active ? 'page' : undefined}
      title={collapsed ? item.label : undefined}
      className={`relative flex h-10 items-center gap-3 rounded-[10px] px-2.5 text-sm ${active ? 'bg-graphite text-bone' : 'text-mute hover:text-bone'}`}
    >
      <ParticleIcon name={item.icon} active={active} className="h-6 w-6" />
      <span className={collapsed ? 'sr-only' : ''}>{item.label}</span>
      {badge > 0 && (collapsed ? <span className="absolute right-1 top-1"><Badge count={badge} /></span> : <Badge count={badge} />)}
    </NavLink>
  );
}

/** The left rail: 8 items, the active one carries the single indigo particle. */
export function Rail() {
  const session = useSession();
  // Below 1500 px the rail starts as icons only; the user's own choice is remembered and wins.
  const wide = useMedia('(min-width: 1500px)');
  const [choice, setChoice] = usePersistentState<boolean | null>(`krevu.rail.collapsed.${session?.userId ?? 'anon'}`, null);
  const collapsed = choice ?? !wide;
  const setCollapsed = (v: boolean | ((c: boolean) => boolean)) => setChoice(typeof v === 'function' ? v(collapsed) : v);
  const { pathname } = useLocation();
  const active = navFor(pathname);
  const waiting = useWaitingCount();
  const toggles = useShell((s) => s.railToggles);
  const first = useRef(toggles);
  useEffect(() => {
    if (toggles !== first.current) setCollapsed((c) => !c);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [toggles]);

  return (
    <nav aria-label="Main" className={`flex shrink-0 flex-col gap-1 px-1.5 py-3 ${collapsed ? 'w-[56px]' : 'w-[200px]'}`}>
      <div className={`mb-3 flex h-8 items-center ${collapsed ? 'justify-center' : 'px-1.5'}`}>
        {collapsed ? <img src="/krevu-mark.svg" alt="Krevu" width={28} height={28} className="h-7 w-7 rounded-[7px]" /> : <Wordmark />}
      </div>
      {NAV.map((item) => (
        <RailLink key={item.to} item={item} collapsed={collapsed} active={active?.to === item.to} badge={item.to === '/chats' || item.to === '/runs' ? waiting : 0} />
      ))}
      <div className="mt-auto">
        <button
          type="button"
          onClick={() => setCollapsed(!collapsed)}
          aria-expanded={!collapsed}
          className="flex h-9 w-full items-center gap-3 rounded-[10px] px-2.5 text-[13px] text-mute hover:text-bone"
        >
          <ParticleIcon name={collapsed ? 'expand' : 'collapse'} className="h-5 w-5" />
          <span className={collapsed ? 'sr-only' : ''}>{collapsed ? 'Expand rail' : 'Collapse rail'}</span>
        </button>
      </div>
    </nav>
  );
}

/** Below 900 px: the 5 most used items and a More menu. */
export function BottomBar() {
  const { pathname } = useLocation();
  const active = navFor(pathname);
  const waiting = useWaitingCount();
  const [open, setOpen] = useState(false);
  const more = NAV.filter((n) => !n.primary);
  const moreActive = more.some((m) => m.to === active?.to);
  const menuRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (!open) return;
    const onKey = (e: KeyboardEvent) => { if (e.key === 'Escape') setOpen(false); };
    const onDown = (e: PointerEvent) => { if (!menuRef.current?.contains(e.target as Node)) setOpen(false); };
    window.addEventListener('keydown', onKey);
    window.addEventListener('pointerdown', onDown);
    return () => { window.removeEventListener('keydown', onKey); window.removeEventListener('pointerdown', onDown); };
  }, [open]);

  return (
    <nav aria-label="Main" className="relative flex h-16 shrink-0 items-stretch justify-around border-t border-line px-1" style={{ paddingBottom: 'env(safe-area-inset-bottom)' }}>
      {NAV.filter((n) => n.primary).map((item) => {
        const on = active?.to === item.to;
        const badge = item.to === '/chats' || item.to === '/runs' ? waiting : 0;
        return (
          <NavLink key={item.to} to={item.to} end={item.to === '/'} aria-current={on ? 'page' : undefined} className={`relative flex min-w-0 flex-1 flex-col items-center justify-center gap-1 rounded-[10px] text-[11px] ${on ? 'text-bone' : 'text-mute'}`}>
            <ParticleIcon name={item.icon} active={on} className="h-6 w-6" />
            <span className="truncate">{item.label}</span>
            {badge > 0 && <span className="absolute right-[18%] top-1.5"><Badge count={badge} /></span>}
          </NavLink>
        );
      })}
      <div ref={menuRef} className="relative flex min-w-0 flex-1">
        <button type="button" aria-haspopup="menu" aria-expanded={open} onClick={() => setOpen(!open)} className={`flex w-full flex-col items-center justify-center gap-1 rounded-[10px] text-[11px] ${moreActive ? 'text-bone' : 'text-mute'}`}>
          <ParticleIcon name="more" active={moreActive} className="h-6 w-6" />
          More
        </button>
        {open && (
          <div role="menu" className="absolute bottom-[calc(100%+8px)] right-0 z-40 w-48 rounded-[12px] border border-line bg-graphite p-1.5">
            {more.map((m) => (
              <NavLink key={m.to} role="menuitem" to={m.to} onClick={() => setOpen(false)} className="flex h-10 items-center gap-3 rounded-[8px] px-2.5 text-sm text-bone hover:bg-ink">
                {m.label}
              </NavLink>
            ))}
          </div>
        )}
      </div>
    </nav>
  );
}
