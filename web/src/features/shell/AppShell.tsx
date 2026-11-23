import { useEffect } from 'react';
import { Outlet, useLocation } from 'react-router';
import { ParticleRim } from '../../particles/ParticleSurface';
import { ErrorBoundary } from '../../components/ErrorBoundary';
import { Toaster } from '../../components/Toaster';
import { useMedia } from '../../lib/useMedia';
import { isMod } from '../../lib/keys';
import { CommandPalette } from '../palette/CommandPalette';
import { BottomBar, Rail } from './Rail';
import { TopBar, TopBarProvider } from './TopBar';
import { NARROW_QUERY, useShell } from './store';

/**
 * The window: a particle rim around everything, the rail (or the bottom bar
 * below 900 px), the top bar and the routed screen.
 */
export function AppShell() {
  const narrow = useMedia(NARROW_QUERY);
  const { pathname } = useLocation();
  const openPalette = useShell((s) => s.openPalette);

  // Ctrl or Cmd + K opens the command palette from anywhere, even in the editor.
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (isMod(e) && e.key.toLowerCase() === 'k') {
        e.preventDefault();
        openPalette();
      }
    };
    window.addEventListener('keydown', onKey, true);
    return () => window.removeEventListener('keydown', onKey, true);
  }, [openPalette]);

  return (
    <TopBarProvider>
      <a href="#main" className="sr-only z-50 rounded bg-bone px-3 py-2 text-ink focus:not-sr-only focus:fixed focus:left-3 focus:top-3">Skip to content</a>
      <div className="app-ui h-dvh bg-void p-2 text-bone min-[900px]:p-3">
        <ParticleRim radius={20} intensity={0.55} className="h-full bg-void">
          <div className="flex h-full overflow-hidden rounded-[20px]">
            {!narrow && <Rail />}
            <div className="flex min-w-0 flex-1 flex-col">
              <TopBar />
              <main id="main" tabIndex={-1} className="relative min-h-0 flex-1 outline-none">
                <ErrorBoundary resetKey={pathname}>
                  <Outlet />
                </ErrorBoundary>
              </main>
              {narrow && <BottomBar />}
            </div>
          </div>
        </ParticleRim>
      </div>
      <CommandPalette />
      <Toaster />
    </TopBarProvider>
  );
}
