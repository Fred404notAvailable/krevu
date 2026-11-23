import { useEffect, useRef, type ReactNode } from 'react';
import { createPortal } from 'react-dom';
import { ParticleRim } from '../particles/ParticleSurface';

interface DialogProps {
  open: boolean;
  onClose: () => void;
  title: string;
  children: ReactNode;
  /** Panel width class. */
  width?: string;
  /** Element to focus first (defaults to the first focusable). */
  initialFocus?: string;
  align?: 'center' | 'top';
}

const FOCUSABLE = 'a[href],button:not([disabled]),input:not([disabled]),textarea:not([disabled]),select:not([disabled]),[tabindex]:not([tabindex="-1"])';

/** A modal on a solid panel with a particle rim. Escape closes; focus stays inside and returns on close. */
export function Dialog({ open, onClose, title, children, width = 'w-[min(480px,calc(100vw-32px))]', initialFocus, align = 'center' }: DialogProps) {
  const panel = useRef<HTMLDivElement>(null);
  const opener = useRef<HTMLElement | null>(null);
  // The latest onClose, so a new callback each render never re-runs the focus effect.
  const closeRef = useRef(onClose);
  useEffect(() => { closeRef.current = onClose; }, [onClose]);
  const focusRef = useRef(initialFocus);

  useEffect(() => {
    if (!open) return;
    opener.current = document.activeElement as HTMLElement | null;
    // Focus moves in at once, so the first key typed after opening lands in the dialog.
    const sel = focusRef.current;
    const el = (sel && panel.current?.querySelector<HTMLElement>(sel)) || panel.current?.querySelector<HTMLElement>(FOCUSABLE);
    el?.focus();
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') { e.stopPropagation(); closeRef.current(); }
      if (e.key === 'Tab' && panel.current) {
        const els = [...panel.current.querySelectorAll<HTMLElement>(FOCUSABLE)];
        if (!els.length) return;
        const first = els[0], last = els[els.length - 1];
        if (e.shiftKey && document.activeElement === first) { e.preventDefault(); last.focus(); }
        else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); first.focus(); }
      }
    };
    window.addEventListener('keydown', onKey, true);
    return () => {
      window.removeEventListener('keydown', onKey, true);
      opener.current?.focus?.();
    };
  }, [open]);

  if (!open) return null;
  return createPortal(
    <div className={`fixed inset-0 z-50 flex justify-center bg-void/80 px-4 ${align === 'top' ? 'items-start pt-[12vh]' : 'items-center'}`} onPointerDown={(e) => { if (e.target === e.currentTarget) closeRef.current(); }}>
      <ParticleRim radius={20} className={`bg-ink ${width}`}>
        <div ref={panel} role="dialog" aria-modal="true" aria-label={title} className="max-h-[80vh] overflow-y-auto p-5">
          {children}
        </div>
      </ParticleRim>
    </div>,
    document.body,
  );
}
