import { ParticleLoader } from '../particles/ParticleSurface';

/** The loading state: the particle loader with words. */
export function Loading({ label, full = false }: { label: string; full?: boolean }) {
  return (
    <div role="status" className={`flex items-center justify-center gap-3 text-sm text-mute ${full ? 'h-dvh bg-void' : 'h-full min-h-32'}`}>
      <ParticleLoader />
      <span>{label}…</span>
    </div>
  );
}
