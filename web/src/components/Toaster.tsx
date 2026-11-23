import { StatusDot } from '../particles/ParticleSurface';
import { useToasts } from './toast';

/** Toasts sit bottom right on solid graphite. Each says its state in words. */
export function Toaster() {
  const toasts = useToasts((s) => s.toasts);
  const dismiss = useToasts((s) => s.dismiss);
  return (
    <div className="pointer-events-none fixed bottom-20 right-4 z-50 flex w-[min(360px,calc(100vw-32px))] flex-col gap-2 min-[900px]:bottom-6" role="status" aria-live="polite">
      {toasts.map((t) => (
        <div key={t.id} className="pointer-events-auto flex items-start gap-3 rounded-[12px] border border-line bg-graphite px-3.5 py-3 text-sm text-bone">
          <StatusDot tone={t.tone} className="mt-0.5 h-4 w-4" />
          <div className="min-w-0 flex-1">
            <p className="m-0">{t.text}</p>
            {t.detail && <p className="m-0 mt-0.5 text-[13px] text-mute">{t.detail}</p>}
          </div>
          {t.action && (
            <button type="button" className="shrink-0 rounded text-sm font-medium text-bone underline underline-offset-4" onClick={() => { t.action?.run(); dismiss(t.id); }}>
              {t.action.label}
            </button>
          )}
          <button type="button" aria-label="Dismiss" className="shrink-0 rounded px-1 text-mute hover:text-bone" onClick={() => dismiss(t.id)}>×</button>
        </div>
      ))}
    </div>
  );
}
