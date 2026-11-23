import { useRef, useState, type KeyboardEvent, type PointerEvent, type ReactNode } from 'react';

interface HandleProps {
  label: string;
  orientation: 'vertical' | 'horizontal';
  value: number;
  min: number;
  max: number;
  /** Pointer drag, in px since the last move. */
  onDrag(delta: number): void;
  /** Keyboard step, in px (arrow keys 16, with Shift 48). */
  onStep(delta: number): void;
  /** Double-click, Home or Enter: back to the default size. */
  onReset(): void;
  onDragging(d: boolean): void;
  testId?: string;
}

/**
 * The 12 px gap between panes is also the drag handle. It takes keyboard focus
 * (with the global focus ring): arrow keys move it 16 px (48 with Shift), Home
 * or Enter resets, double-click resets.
 */
export function ResizeHandle({ label, orientation, value, min, max, onDrag, onStep, onReset, onDragging, testId }: HandleProps) {
  const start = useRef<number | null>(null);
  const vertical = orientation === 'vertical';
  const down = (e: PointerEvent<HTMLDivElement>) => {
    (e.target as HTMLElement).setPointerCapture?.(e.pointerId);
    start.current = vertical ? e.clientX : e.clientY;
    onDragging(true);
  };
  const move = (e: PointerEvent<HTMLDivElement>) => {
    if (start.current === null) return;
    const p = vertical ? e.clientX : e.clientY;
    onDrag(p - start.current);
    start.current = p;
  };
  const up = () => { start.current = null; onDragging(false); };
  const key = (e: KeyboardEvent<HTMLDivElement>) => {
    const step = e.shiftKey ? 48 : 16;
    if ((vertical && e.key === 'ArrowLeft') || (!vertical && e.key === 'ArrowUp')) { e.preventDefault(); onStep(-step); }
    if ((vertical && e.key === 'ArrowRight') || (!vertical && e.key === 'ArrowDown')) { e.preventDefault(); onStep(step); }
    if (e.key === 'Home' || e.key === 'Enter') { e.preventDefault(); onReset(); }
  };
  return (
    <div
      role="separator"
      aria-label={label}
      aria-orientation={vertical ? 'vertical' : 'horizontal'}
      aria-valuenow={Math.round(value)}
      aria-valuemin={Math.round(min)}
      aria-valuemax={Math.round(Math.max(min, max))}
      title={`${label}. Drag or use the arrow keys; double-click or Home to reset.`}
      tabIndex={0}
      onPointerDown={down}
      onPointerMove={move}
      onPointerUp={up}
      onPointerCancel={up}
      onDoubleClick={onReset}
      onKeyDown={key}
      data-testid={testId}
      className={`group relative z-10 flex shrink-0 items-center justify-center rounded ${vertical ? 'w-3 cursor-col-resize' : 'h-3 cursor-row-resize'}`}
      style={{ touchAction: 'none' }}
    >
      <span className={`rounded-full bg-transparent group-hover:bg-line group-focus-visible:bg-signal ${vertical ? 'h-8 w-[3px]' : 'h-[3px] w-8'}`} />
    </div>
  );
}

/** A side pane (the IDE explorer, the run panel or chat dock). */
export interface SidePane {
  node: ReactNode;
  /** Requested width, px; clamped to [min, what leaves the centre its minimum]. */
  width: number;
  min: number;
  /** Collapsed: the pane takes no space, or only `collapsedNode` (e.g. the "Show chat" strip). */
  collapsed?: boolean;
  collapsedNode?: ReactNode;
  onWidth(w: number): void;
  onReset(): void;
  label: string;
}

interface SplitProps {
  width: number;
  height: number;
  left?: SidePane;
  right?: SidePane;
  /** Across the top of the centre area (the Workspace's pipeline strip). */
  strip?: ReactNode;
  editor: ReactNode;
  terminal: ReactNode;
  /** open: a resizable share of the centre column; collapsed: a 32 px bar. */
  terminalMode: 'open' | 'collapsed';
  /** Share of the centre column the editor takes while the terminal is open. */
  editorShare: number;
  onEditorShare(v: number): void;
  onEditorReset(): void;
  /** Minimum centre width, editor height and terminal height, px. */
  mins: { centre: number; editorPx: number; terminalPx: number };
  /** One pane fills the whole area (double-click its header; Escape restores). */
  maximised?: 'editor' | 'terminal' | null;
}

const PAD = 12, GAP = 12, STRIP = 44, BAR = 32;

/**
 * [left] | centre (strip, editor over terminal) | [right]. Shared by the
 * Workspace and the IDE. Panes are separated by 12 px gaps that double as drag
 * handles; minimum sizes always hold. Size changes animate over 200 ms (none
 * under reduced motion, none while dragging).
 */
export function SplitLayout({ width, height, left, right, strip, editor, terminal, terminalMode, editorShare, onEditorShare, onEditorReset, mins, maximised = null }: SplitProps) {
  const [dragging, setDragging] = useState(false);
  const anim = dragging ? '' : 'transition-[height,width] duration-200 ease-out';

  const leftOpen = !!left && !left.collapsed && !maximised;
  const rightOpen = !!right && !right.collapsed && !maximised;
  const rightStrip = !!right && !!right.collapsed && !!right.collapsedNode && !maximised;
  const inner = Math.max(0, width - PAD * 2);
  const stripW = rightStrip ? 36 + GAP : 0;
  // Each side pane gets at most what leaves the centre its minimum.
  const clampLeft = (w: number, other: number) => Math.max(left?.min ?? 0, Math.min(w, inner - other - mins.centre - GAP * 2 - stripW));
  const clampRight = (w: number, other: number) => Math.max(right?.min ?? 0, Math.min(w, inner - other - mins.centre - GAP * 2 - stripW));
  const rightW = rightOpen && right ? clampRight(right.width, leftOpen && left ? left.width : 0) : 0;
  const leftW = leftOpen && left ? clampLeft(left.width, rightW) : 0;

  const colH = Math.max(1, height - PAD * 2 - (strip ? STRIP + GAP : 0) - GAP);
  const clampEd = (v: number) => Math.max(mins.editorPx / colH, Math.min(v, 1 - mins.terminalPx / colH));
  const ed = clampEd(editorShare);
  const termOpen = terminalMode === 'open';

  const showEditor = maximised !== 'terminal';
  const showTerminal = maximised !== 'editor';
  // colH is the column less the 12 px handle, so editor + terminal = colH and both minimums hold.
  const editorHeight = !showTerminal ? '100%' : termOpen ? `${Math.round(ed * colH)}px` : `calc(100% - ${BAR + GAP}px)`;

  return (
    <div className="flex h-full min-h-0 w-full p-3">
      {leftOpen && left && (
        <>
          <div style={{ width: leftW }} className={`flex min-h-0 shrink-0 flex-col ${anim}`}>{left.node}</div>
          <ResizeHandle label={`Resize the ${left.label}`} orientation="vertical" value={leftW} min={left.min} max={inner - rightW - mins.centre}
            onDrag={(d) => left.onWidth(clampLeft(leftW + d, rightW))} onStep={(d) => left.onWidth(clampLeft(leftW + d, rightW))}
            onReset={left.onReset} onDragging={setDragging} testId="handle-left" />
        </>
      )}
      <div className="flex min-h-0 min-w-0 flex-1 flex-col gap-3">
        {strip}
        <div className="flex min-h-0 flex-1 flex-col">
          {showEditor && <div style={{ height: editorHeight }} className={`flex min-h-0 flex-col ${anim}`}>{editor}</div>}
          {showEditor && showTerminal && (termOpen ? (
            <ResizeHandle label="Resize the editor and terminal" orientation="horizontal" value={ed * 100} min={(mins.editorPx / colH) * 100} max={(1 - mins.terminalPx / colH) * 100}
              onDrag={(d) => onEditorShare(clampEd(ed + d / colH))} onStep={(d) => onEditorShare(clampEd(ed + d / colH))}
              onReset={onEditorReset} onDragging={setDragging} testId="handle-terminal" />
          ) : <div className="h-3 shrink-0" />)}
          {showTerminal && <div className={`flex min-h-0 flex-1 flex-col ${anim}`}>{terminal}</div>}
        </div>
      </div>
      {rightOpen && right && (
        <>
          <ResizeHandle label={`Resize the ${right.label}`} orientation="vertical" value={rightW} min={right.min} max={inner - leftW - mins.centre}
            onDrag={(d) => right.onWidth(clampRight(rightW - d, leftW))} onStep={(d) => right.onWidth(clampRight(rightW - d, leftW))}
            onReset={right.onReset} onDragging={setDragging} testId="handle-right" />
          <div style={{ width: rightW }} className={`flex min-h-0 shrink-0 flex-col ${anim}`}>{right.node}</div>
        </>
      )}
      {rightStrip && right && <div className="ml-3 flex w-9 shrink-0 flex-col">{right.collapsedNode}</div>}
    </div>
  );
}
