/**
 * ParticleSurface.tsx — particle rims, icons, status dots and the loader.
 *
 * The host element keeps its solid background and content; the canvas only
 * draws the edge or mark. Canvases are aria-hidden and never take pointer input.
 *
 *   <ParticleRim radius={14}>…solid content…</ParticleRim>
 *   <ParticleIcon name="eye" />
 *   <StatusDot tone="pass" />
 *   <ParticleLoader />
 */

import {
  forwardRef,
  useCallback,
  useEffect,
  useImperativeHandle,
  useRef,
  type HTMLAttributes,
  type ReactNode,
} from 'react';
import { createSurface, type SurfaceHost, type SurfaceShapeKind, type Tone, type SurfaceMode } from './surfaceEngine.ts';
import type { IconName, Polyline } from './surfaceShapes.ts';

export interface ParticleHandle {
  /** Burst outward (click feedback). */
  kick(strength?: number): void;
  /** Recolour the whole shape (focus uses 'signal'); null restores it. */
  tint(tone: Tone | null): void;
  setMode(mode: SurfaceMode): void;
  /** Scatter and re-form after `ms`. */
  scatter(ms?: number): void;
}

interface SurfaceProps extends Omit<HTMLAttributes<HTMLElement>, 'children'> {
  shape: SurfaceShapeKind;
  radius?: number;
  icon?: IconName;
  tone?: Tone;
  base?: 'bone' | 'ink';
  /** Icon: carries the single indigo particle. */
  active?: boolean;
  /** Cluster: brightness flickers (running). */
  flicker?: boolean;
  /** Lines: polylines in host px. */
  lines?: ReadonlyArray<Polyline>;
  /** Dims the particles to 50 % (disabled controls, lockout, waiting agents). */
  dim?: boolean;
  /** Scattered (a failed step) until set back to false, then re-forms. */
  scattered?: boolean;
  /** Alpha multiplier 0..1 for a softer surface (the window rim). */
  intensity?: number;
  as?: 'div' | 'span' | 'section';
  children?: ReactNode;
}

export const ParticleSurface = forwardRef<ParticleHandle, SurfaceProps>(function ParticleSurface(
  { shape, radius, icon, tone, base, active = false, flicker = false, lines, dim = false, scattered = false, intensity, as = 'div', className = '', children, ...rest },
  ref,
) {
  const hostRef = useRef<HTMLElement | null>(null);
  const cvRef = useRef<HTMLCanvasElement | null>(null);
  const engine = useRef<SurfaceHost | null>(null);
  // Latest tone/dim/flicker/scatter, read when the host is (re)created.
  const live = useRef({ tone, dim, flicker, scattered, lines });

  useEffect(() => {
    if (!hostRef.current || !cvRef.current) return;
    const l = live.current;
    const h = createSurface(hostRef.current, cvRef.current, { shape, radius, icon, base, active, intensity, tone: l.tone, flicker: l.flicker, lines: l.lines });
    engine.current = h;
    if (h && l.dim) h.setDim(true);
    if (h && l.scattered) h.setMode('scatter');
    return () => {
      h?.destroy();
      engine.current = null;
    };
  }, [shape, radius, icon, base, active, intensity]);

  // Tone and line changes regenerate in place, without recreating the host.
  useEffect(() => {
    if (live.current.tone === tone && live.current.lines === lines) return;
    live.current.tone = tone;
    live.current.lines = lines;
    engine.current?.setOptions({ shape, radius, icon, base, active, intensity, tone, flicker: live.current.flicker, lines });
  }, [tone, lines, shape, radius, icon, base, active, intensity]);

  useEffect(() => {
    if (live.current.flicker === flicker) return;
    live.current.flicker = flicker;
    engine.current?.setFlicker(flicker);
  }, [flicker]);

  useEffect(() => {
    if (live.current.scattered === scattered) return;
    live.current.scattered = scattered;
    engine.current?.setMode(scattered ? 'scatter' : 'form');
  }, [scattered]);

  useEffect(() => {
    if (live.current.dim === dim) return;
    live.current.dim = dim;
    engine.current?.setDim(dim);
  }, [dim]);

  useImperativeHandle(ref, () => ({
    kick: (s?: number) => engine.current?.kick(s),
    tint: (t: Tone | null) => engine.current?.tint(t),
    setMode: (m: SurfaceMode) => engine.current?.setMode(m),
    scatter: (ms?: number) => engine.current?.scatter(ms),
  }), []);

  const setHost = useCallback((el: HTMLElement | null) => { hostRef.current = el; }, []);

  const Tag = as as 'div';
  return (
    <Tag {...rest} ref={setHost} className={`p-host ${className}`}>
      <canvas ref={cvRef} className="p-canvas" aria-hidden="true" />
      {children}
    </Tag>
  );
});

type RimProps = Omit<SurfaceProps, 'shape' | 'icon' | 'tone'>;

/*
 * A rim marks importance, not structure (CLAUDE.md rule 1). In development the
 * Workspace warns when more than 4 rims are mounted at once.
 */
let mountedRims = 0;
const RIM_WARN_AT = 4;
function useRimCount() {
  useEffect(() => {
    mountedRims += 1;
    if (import.meta.env?.DEV && typeof window !== 'undefined' && window.location.pathname === '/' && mountedRims > RIM_WARN_AT) {
      console.warn(`Krevu: ${mountedRims} particle rims are mounted on the Workspace. The rule is at most 3 visible: the window, one card, one button.`);
    }
    return () => { mountedRims -= 1; };
  }, []);
}

export const ParticleRim = forwardRef<ParticleHandle, RimProps>(function ParticleRim({ radius = 14, ...rest }, ref) {
  useRimCount();
  return <ParticleSurface ref={ref} shape="rim" radius={radius} {...rest} style={{ borderRadius: radius, ...rest.style }} />;
});

export function ParticleIcon({ name, active = false, className = 'h-5 w-5' }: { name: IconName; active?: boolean; className?: string }) {
  return <ParticleSurface as="span" shape="icon" icon={name} active={active} aria-hidden="true" className={`inline-block shrink-0 ${className}`} />;
}

/** A 16 px cluster in a status colour. Always place the status word next to it. */
export function StatusDot({ tone, className = 'h-4 w-4' }: { tone: Tone; className?: string }) {
  return <ParticleSurface as="span" shape="dot" tone={tone} aria-hidden="true" className={`inline-block shrink-0 ${className}`} />;
}

/** Orbiting arc with a bright indigo head. Pair it with a word such as "Signing in…". */
export function ParticleLoader({ base = 'bone', className = 'h-[18px] w-[18px]' }: { base?: 'bone' | 'ink'; className?: string }) {
  return <ParticleSurface as="span" shape="spin" base={base} aria-hidden="true" className={`inline-block shrink-0 ${className}`} />;
}
