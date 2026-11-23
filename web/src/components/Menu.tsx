import { useEffect, useId, useRef, useState, type KeyboardEvent, type ReactNode } from 'react';

export interface MenuItem {
  key: string;
  label: ReactNode;
  hint?: ReactNode;
  onSelect: () => void;
  current?: boolean;
}

/** A button that opens a list. Arrow keys move, Enter picks, Escape closes. */
export function Menu({ label, button, items, footer, align = 'left', buttonClass = '' }: { label: string; button: ReactNode; items: MenuItem[]; footer?: ReactNode; align?: 'left' | 'right'; buttonClass?: string }) {
  const [open, setOpen] = useState(false);
  const root = useRef<HTMLDivElement>(null);
  const btn = useRef<HTMLButtonElement>(null);
  const id = useId();

  useEffect(() => {
    if (!open) return;
    const t = window.setTimeout(() => root.current?.querySelector<HTMLElement>('[role="menuitem"]')?.focus(), 0);
    const onDown = (e: PointerEvent) => { if (!root.current?.contains(e.target as Node)) setOpen(false); };
    window.addEventListener('pointerdown', onDown);
    return () => { window.clearTimeout(t); window.removeEventListener('pointerdown', onDown); };
  }, [open]);

  const onKey = (e: KeyboardEvent) => {
    if (!open) return;
    const els = [...(root.current?.querySelectorAll<HTMLElement>('[role="menuitem"]') ?? [])];
    const i = els.indexOf(document.activeElement as HTMLElement);
    if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); setOpen(false); btn.current?.focus(); }
    if (e.key === 'ArrowDown') { e.preventDefault(); els[(i + 1) % els.length]?.focus(); }
    if (e.key === 'ArrowUp') { e.preventDefault(); els[(i - 1 + els.length) % els.length]?.focus(); }
  };

  return (
    <div ref={root} className="relative min-w-0" onKeyDown={onKey}>
      <button ref={btn} type="button" aria-haspopup="menu" aria-expanded={open} aria-controls={open ? id : undefined} aria-label={label} onClick={() => setOpen(!open)} className={`flex h-8 min-w-0 items-center gap-1.5 rounded-[8px] px-2 text-[13px] text-bone hover:bg-graphite ${buttonClass}`}>
        {button}
      </button>
      {open && (
        <div id={id} role="menu" aria-label={label} className={`absolute top-[calc(100%+6px)] z-40 w-72 rounded-[12px] border border-line bg-graphite p-1.5 ${align === 'right' ? 'right-0' : 'left-0'}`}>
          {items.map((it) => (
            <button key={it.key} type="button" role="menuitem" aria-current={it.current || undefined} onClick={() => { setOpen(false); it.onSelect(); }} className="flex w-full items-center gap-2 rounded-[8px] px-2.5 py-2 text-left text-sm text-bone hover:bg-ink focus:bg-ink">
              <span className="min-w-0 flex-1 truncate">{it.label}</span>
              {it.hint && <span className="shrink-0 text-[12px] text-mute">{it.hint}</span>}
            </button>
          ))}
          {!items.length && <p className="m-0 px-2.5 py-2 text-sm text-mute">Nothing here yet.</p>}
          {footer && <div className="mt-1 border-t border-line pt-1" onClick={() => setOpen(false)}>{footer}</div>}
        </div>
      )}
    </div>
  );
}
