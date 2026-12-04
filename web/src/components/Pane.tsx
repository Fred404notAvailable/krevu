import type { ReactNode } from 'react';

/**
 * A working pane: solid ink on the void page, 12 px radius, no border and no
 * rim (a rim marks importance, not structure). Panes are told apart by space
 * and tone. The header is 40 px with a quiet divider.
 */
export function Pane({ title, actions, children, className = '', labelledBy, bodyClass = '', onHeaderDoubleClick, headerHint }: {
  title: ReactNode; actions?: ReactNode; children: ReactNode; className?: string; labelledBy?: string; bodyClass?: string;
  /** Double-clicking the header (not one of its buttons), e.g. to maximise the pane. */
  onHeaderDoubleClick?: () => void;
  /** Tooltip for the header, e.g. "Double-click to maximise". */
  headerHint?: string;
}) {
  const id = labelledBy ?? (typeof title === 'string' ? `pane-${title.toLowerCase().replace(/\W+/g, '-')}` : undefined);
  return (
    <section aria-labelledby={id} className={`flex min-h-0 flex-1 flex-col overflow-hidden rounded-[12px] bg-ink ${className}`}>
      <header
        className="flex h-10 shrink-0 items-center gap-2 border-b border-line/60 px-4 min-[1600px]:px-5"
        title={headerHint}
        onDoubleClick={onHeaderDoubleClick ? (e) => { if (!(e.target as HTMLElement).closest('button, [role="tab"], select, input')) onHeaderDoubleClick(); } : undefined}
      >
        <h2 id={id} className="pane-label m-0 shrink-0">{title}</h2>
        <div className="flex min-w-0 flex-1 items-center justify-end gap-1">{actions}</div>
      </header>
      <div className={`relative flex min-h-0 flex-1 flex-col ${bodyClass}`}>{children}</div>
    </section>
  );
}

/** Tabs in a pane header (role="tablist"). Text only, no rim; the selected tab is bone on graphite. */
export function Tabs<T extends string>({ value, onChange, items, label }: { value: T; onChange: (v: T) => void; items: ReadonlyArray<{ id: T; label: ReactNode }>; label: string }) {
  return (
    <div role="tablist" aria-label={label} className="flex min-w-0 items-center gap-1 overflow-x-auto">
      {items.map((it) => (
        <button
          key={it.id}
          type="button"
          role="tab"
          id={`tab-${it.id}`}
          aria-selected={value === it.id}
          onClick={() => onChange(it.id)}
          className={`h-7 shrink-0 whitespace-nowrap rounded-[7px] px-2.5 text-[13px] ${value === it.id ? 'bg-graphite text-bone' : 'text-mute hover:text-bone'}`}
        >
          {it.label}
        </button>
      ))}
    </div>
  );
}
