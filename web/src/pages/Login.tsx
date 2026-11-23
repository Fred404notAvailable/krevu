import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react';
import { Scene, type Beat, type SceneHandle } from '../particles/Scene';
import { ParticleRim, type ParticleHandle } from '../particles/ParticleSurface';
import { reformAllSurfaces } from '../particles/surfaceEngine';
import { prefersReducedMotion } from '../particles/loop';
import { SignInForm, type SignInStatus } from '../components/auth/SignInForm';
import { Wordmark } from '../components/Wordmark';
import { readIntroSeen, markIntroSeen } from '../lib/introSeen';
import { useNavigate } from 'react-router';
import {
  APP_ROUTE,
  DESKTOP_MIN_WIDTH,
  PANEL_FADE_MS,
  PARTICLE_BUDGET_DESKTOP,
  PARTICLE_BUDGET_MOBILE,
  SCENE_PARTICLES_DESKTOP,
  SCENE_PARTICLES_MOBILE,
  SUCCESS_ROUTE_DELAY_MS,
} from '../config';

/** The words for each beat of the intro. The state is always said, not only shown. */
const CAPTIONS: Record<Beat, string> = {
  drift: '// waiting',
  flow: '// one prompt, a whole crew',
  gather: '// the crew is working',
  handoff: '// your move',
  ring: '// krevu',
};

function useMedia(query: string): boolean {
  const [match, setMatch] = useState(() => window.matchMedia(query).matches);
  useEffect(() => {
    const m = window.matchMedia(query);
    const f = () => setMatch(m.matches);
    m.addEventListener('change', f);
    return () => m.removeEventListener('change', f);
  }, [query]);
  return match;
}

export function Login() {
  const navigate = useNavigate();
  // Decided once per page load.
  const start = useMemo<'intro' | 'idle' | 'still'>(
    () => (prefersReducedMotion() ? 'still' : readIntroSeen() ? 'idle' : 'intro'),
    [],
  );
  const desktop = useMedia(`(min-width: ${DESKTOP_MIN_WIDTH}px)`);
  const sceneCount = useMemo(
    () => (window.matchMedia(`(min-width: ${DESKTOP_MIN_WIDTH}px)`).matches ? SCENE_PARTICLES_DESKTOP : SCENE_PARTICLES_MOBILE),
    [],
  );

  const [revealed, setRevealed] = useState(start !== 'intro');
  const [docked, setDocked] = useState(start !== 'intro');
  const [caption, setCaption] = useState(start === 'intro' ? CAPTIONS.drift : '');
  const [status, setStatus] = useState<SignInStatus>('idle');

  const sceneRef = useRef<SceneHandle>(null);
  const panelRim = useRef<ParticleHandle>(null);
  const panelRef = useRef<HTMLDivElement>(null);
  const emailRef = useRef<HTMLInputElement>(null);
  const focusEmailOnReveal = useRef(false);
  const routeTimer = useRef(0);

  const onBeat = useCallback((b: Beat) => {
    if (start === 'intro') setCaption(CAPTIONS[b]);
    if (b === 'ring') setRevealed(true);
  }, [start]);

  const onIntroDone = useCallback(() => {
    setRevealed(true);
    setDocked(true);
  }, []);

  // When the form appears: remember the intro, re-form the rims, and put focus
  // just before the email field so the first Tab lands on it.
  useLayoutEffect(() => {
    if (!revealed) return;
    markIntroSeen();
    if (start === 'intro') reformAllSurfaces();
    if (focusEmailOnReveal.current) emailRef.current?.focus();
    else panelRef.current?.focus({ preventScroll: true });
  }, [revealed, start]);

  // Captions fade once the intro is over.
  useEffect(() => {
    if (!docked || start !== 'intro') return;
    const t = window.setTimeout(() => setCaption(''), 600);
    return () => clearTimeout(t);
  }, [docked, start]);

  // Any key or click skips the intro (Escape included). Tab also moves focus to the email field.
  useEffect(() => {
    if (revealed) return;
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Tab') {
        e.preventDefault();
        focusEmailOnReveal.current = true;
      }
      sceneRef.current?.skip();
    };
    const onPointer = () => sceneRef.current?.skip();
    window.addEventListener('keydown', onKey);
    window.addEventListener('pointerdown', onPointer);
    return () => {
      window.removeEventListener('keydown', onKey);
      window.removeEventListener('pointerdown', onPointer);
    };
  }, [revealed]);

  // No scrolling while the full-bleed intro plays.
  useEffect(() => {
    if (docked) return;
    const el = document.documentElement;
    el.style.overflow = 'hidden';
    return () => { el.style.overflow = ''; };
  }, [docked]);

  useEffect(() => () => clearTimeout(routeTimer.current), []);

  const onStatus = useCallback((s: SignInStatus) => {
    setStatus(s);
    const scene = sceneRef.current;
    if (s === 'submitting') scene?.setState('gather');
    else if (s === 'success') {
      scene?.setState('handoff');
      routeTimer.current = window.setTimeout(() => navigate(APP_ROUTE, { replace: true }), SUCCESS_ROUTE_DELAY_MS);
    } else if (s === 'wrong') {
      panelRim.current?.scatter();
      scene?.setState('heal');
    } else if (s === 'network') {
      panelRim.current?.scatter();
      scene?.setState('idle');
    } else {
      scene?.setState('idle');
    }
  }, [navigate]);

  const form = <SignInForm emailRef={emailRef} onStatus={onStatus} />;

  return (
    <div className="flex min-h-dvh flex-col bg-void text-bone lg:h-dvh lg:overflow-hidden">
      <header
        className="relative z-20 flex shrink-0 items-center justify-between bg-void"
        style={{
          paddingTop: 'env(safe-area-inset-top)',
          paddingLeft: 'max(16px, env(safe-area-inset-left))',
          paddingRight: 'max(16px, env(safe-area-inset-right))',
        }}
      >
        <div className="flex h-14 w-full items-center justify-between lg:h-16 lg:px-4">
          <Wordmark />
          <a href="#help" className="rounded-md px-1 text-sm text-mute hover:text-bone">Help</a>
        </div>
      </header>

      <main className="flex min-h-0 flex-1 flex-col lg:flex-row">
        <div
          inert={!revealed}
          aria-hidden={revealed ? undefined : true}
          className="fade-panel relative z-10 order-2 flex flex-col lg:order-1 lg:w-[480px] lg:shrink-0 lg:overflow-y-auto"
          style={{ opacity: revealed ? 1 : 0, transitionDuration: `${PANEL_FADE_MS}ms` }}
        >
          {desktop ? (
            <div className="flex flex-1 flex-col justify-center px-10 py-6">
              <div ref={panelRef} tabIndex={-1} className="outline-none" aria-labelledby="signin-title" role="region">
                <ParticleRim ref={panelRim} radius={20} dim={status === 'locked'} className="bg-ink p-8">
                  {form}
                </ParticleRim>
              </div>
              <footer className="mt-6 px-1 font-mono text-[11px] text-mute">© 2026 Krevu</footer>
            </div>
          ) : (
            <div
              ref={panelRef}
              tabIndex={-1}
              role="region"
              aria-labelledby="signin-title"
              className="flex flex-col bg-ink px-4 pt-8 outline-none"
              style={{ paddingBottom: 'max(24px, env(safe-area-inset-bottom))' }}
            >
              <div className="mx-auto w-full max-w-[400px]">
                {form}
                <footer className="mt-8 font-mono text-[11px] text-mute">© 2026 Krevu</footer>
              </div>
            </div>
          )}
        </div>

        <Scene
          ref={sceneRef}
          start={start}
          docked={docked}
          count={sceneCount}
          budget={desktop ? PARTICLE_BUDGET_DESKTOP : PARTICLE_BUDGET_MOBILE}
          onBeat={onBeat}
          onIntroDone={onIntroDone}
          className="order-1 h-[38vh] min-h-[220px] shrink-0 lg:order-2 lg:h-auto lg:min-h-0 lg:flex-1"
        >
          {/* Always mounted so screen readers hear each beat; on a solid chip so no particle sits behind the words. */}
          <p
            aria-live="polite"
            className={`absolute bottom-4 left-4 z-10 rounded bg-void px-2 py-1 font-mono text-[11px] leading-none text-mute lg:bottom-6 lg:left-6 ${caption ? '' : 'invisible'}`}
          >
            {caption}
          </p>
        </Scene>
      </main>
    </div>
  );
}
