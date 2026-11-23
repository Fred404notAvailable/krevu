/**
 * Scene.tsx — the full-bleed intro and idle backdrop.
 *
 * During the intro the canvas covers the viewport. From the Ring beat on, the
 * scene glides into its host element (right column on desktop, top band on
 * mobile) and is clipped to it. Once the intro is over (`docked`), the canvas
 * moves inside the host, so it scrolls with the page and never sits behind the
 * form or the header.
 */

import { forwardRef, useEffect, useImperativeHandle, useLayoutEffect, useRef, type ReactNode } from 'react';
import { SceneEngine, type Beat, type SceneState, type Rect } from './sceneEngine.ts';
import { onSurfaceBudgetChange, surfaceParticleTotal } from './surfaceEngine.ts';

export type { Beat, SceneState };

export interface SceneHandle {
  setState(s: SceneState): void;
  /** Jump to the Ring and finish the intro now. */
  skip(): void;
}

interface SceneProps {
  /** 'intro' plays the story, 'idle' forms the Ring at once, 'still' draws it once (reduced motion). */
  start: 'intro' | 'idle' | 'still';
  /** Canvas lives inside the host (after the intro). */
  docked: boolean;
  /** Target particle count for the scene. */
  count: number;
  /** Cap on live particles on screen, scene plus every ParticleSurface. */
  budget: number;
  onBeat?: (b: Beat) => void;
  onIntroDone?: () => void;
  className?: string;
  children?: ReactNode;
}

export const Scene = forwardRef<SceneHandle, SceneProps>(function Scene(
  { start, docked, count, budget, onBeat, onIntroDone, className = '', children },
  ref,
) {
  const hostRef = useRef<HTMLDivElement | null>(null);
  const cvRef = useRef<HTMLCanvasElement | null>(null);
  const engineRef = useRef<SceneEngine | null>(null);
  const cbs = useRef({ onBeat, onIntroDone });
  const dockedRef = useRef(docked);
  const initial = useRef({ start, count });

  useEffect(() => {
    cbs.current = { onBeat, onIntroDone };
  }, [onBeat, onIntroDone]);

  const measure = () => {
    const eng = engineRef.current, host = hostRef.current, cv = cvRef.current;
    if (!eng || !host || !cv) return;
    if (dockedRef.current) {
      const W = host.clientWidth, H = host.clientHeight;
      eng.setLayout(W, H, { x: 0, y: 0, w: W, h: H });
    } else {
      const c = cv.getBoundingClientRect(), h = host.getBoundingClientRect();
      const rect: Rect = { x: h.left - c.left, y: h.top - c.top, w: h.width, h: h.height };
      eng.setLayout(c.width, c.height, rect);
    }
  };

  // Engine lifetime.
  useEffect(() => {
    const cv = cvRef.current, host = hostRef.current;
    if (!cv || !host) return;
    let ctx: CanvasRenderingContext2D | null = null;
    try { ctx = cv.getContext('2d'); } catch { ctx = null; }
    if (!ctx) {
      cbs.current.onIntroDone?.();
      return;
    }
    const { start: mode, count: n } = initial.current;
    const eng = new SceneEngine(cv, ctx, n, mode === 'still', {
      onBeat: (b) => cbs.current.onBeat?.(b),
      onIntroDone: () => cbs.current.onIntroDone?.(),
    });
    engineRef.current = eng;
    measure();
    if (mode === 'intro') eng.playIntro();
    else if (mode === 'idle') eng.skip();
    else eng.still();

    // Recompute on resize (debounced 150 ms) without restarting the story.
    let tmr = 0;
    const onResize = () => {
      clearTimeout(tmr);
      tmr = window.setTimeout(measure, 150);
    };
    window.addEventListener('resize', onResize);
    const ro = typeof ResizeObserver !== 'undefined' ? new ResizeObserver(onResize) : null;
    ro?.observe(host);

    // Off screen (e.g. the mobile band scrolled away) costs nothing once docked.
    const io = typeof IntersectionObserver !== 'undefined'
      ? new IntersectionObserver(([e]) => { eng.visible = !dockedRef.current || e.isIntersecting; })
      : null;
    io?.observe(host);

    return () => {
      clearTimeout(tmr);
      window.removeEventListener('resize', onResize);
      ro?.disconnect();
      io?.disconnect();
      eng.destroy();
      engineRef.current = null;
    };
  }, []);

  // Particle budget: the scene gives way so the screen total stays under the cap.
  useEffect(() => {
    const apply = () => engineRef.current?.setLive(Math.min(count, budget - surfaceParticleTotal()));
    apply();
    return onSurfaceBudgetChange(apply);
  }, [budget, count]);

  // Moving the canvas into the host must re-measure before paint.
  useLayoutEffect(() => {
    dockedRef.current = docked;
    measure();
    if (docked && engineRef.current) engineRef.current.visible = true;
  }, [docked]);

  useImperativeHandle(ref, () => ({
    setState: (s) => engineRef.current?.setState(s),
    skip: () => engineRef.current?.skip(),
  }), []);

  return (
    <div ref={hostRef} className={`relative ${className}`} style={{ touchAction: 'pan-y' }}>
      <canvas
        ref={cvRef}
        aria-hidden="true"
        className={docked ? 'absolute inset-0 block h-full w-full' : 'fixed inset-0 block h-dvh w-screen'}
        style={{ pointerEvents: 'none' }}
      />
      {children}
    </div>
  );
});
