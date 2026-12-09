import { lazy, Suspense, useState, useSyncExternalStore, type ReactNode } from 'react';
import { BrowserRouter, Navigate, Outlet, Route, Routes, useLocation } from 'react-router';
import { useApi, useSession, useSettings } from './api';
import { Button } from './components/Button';
import { Login } from './pages/Login';
import { AppShell } from './features/shell/AppShell';
import { Loading } from './components/Loading';
import { NotFound, RunDetailStub } from './features/stubs/StubPage';

const SetupPage = lazy(() => import('./features/setup/SetupPage').then((m) => ({ default: m.SetupPage })));
const WorkspacePage = lazy(() => import('./features/workspace/WorkspacePage').then((m) => ({ default: m.WorkspacePage })));
const IdePage = lazy(() => import('./features/ide/IdePage').then((m) => ({ default: m.IdePage })));
const CostsPage = lazy(() => import('./features/costs/CostsPage').then((m) => ({ default: m.CostsPage })));
const CrewsPage = lazy(() => import('./features/crews/CrewsPage').then((m) => ({ default: m.CrewsPage })));
const VaultPage = lazy(() => import('./features/vault/VaultPage').then((m) => ({ default: m.VaultPage })));
const SandboxPage = lazy(() => import('./features/sandbox/SandboxPage').then((m) => ({ default: m.SandboxPage })));
const SettingsPage = lazy(() => import('./features/settings/SettingsPage').then((m) => ({ default: m.SettingsPage })));

/** Not signed in → /login. Signed in but setup not finished → /setup. */
function RequireAuth({ children }: { children: ReactNode }) {
  const session = useSession();
  const location = useLocation();
  if (!session) return <Navigate to="/login" replace state={{ from: location.pathname }} />;
  return children;
}

function RequireSetup({ children }: { children: ReactNode }) {
  const settings = useSettings();
  if (!settings.setupComplete) return <Navigate to="/setup" replace />;
  return children;
}

function LoginRoute() {
  const settings = useSettings();
  const session = useSession();
  // Only an existing session skips the sign-in page; a fresh sign-in plays its
  // 900 ms success handoff and then routes on its own.
  const [signedInOnArrival] = useState(() => session !== null);
  if (signedInOnArrival) return <Navigate to={settings.setupComplete ? '/' : '/setup'} replace />;
  return <Login />;
}

function SetupRoute() {
  const settings = useSettings();
  if (settings.setupComplete) return <Navigate to="/" replace />;
  return (
    <Suspense fallback={<Loading label="Loading setup" full />}>
      <SetupPage />
    </Suspense>
  );
}

function Lazy({ children, label }: { children: ReactNode; label: string }) {
  return <Suspense fallback={<Loading label={label} />}>{children}</Suspense>;
}

/** The Workspace stays mounted while the Chats drawer opens and closes over it. */
function WorkspaceRoute() {
  return (
    <Lazy label="Loading the Workspace">
      <WorkspacePage />
      <Outlet />
    </Lazy>
  );
}

function PasscodeLockScreen() {
  const { auth } = useApi();
  const [pass, setPass] = useState('');
  const [err, setErr] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  return (
    <main className="flex min-h-screen items-center justify-center bg-ink px-4">
      <form
        className="w-full max-w-sm rounded-[14px] border border-line bg-graphite p-6"
        data-testid="passcode-lock-screen"
        onSubmit={async (e) => {
          e.preventDefault();
          if (!auth.unlockPasscode || !pass) return;
          setBusy(true);
          const res = await auth.unlockPasscode(pass);
          setBusy(false);
          if (!res.ok) setErr(res.message ?? 'Incorrect passcode.');
          else { setPass(''); setErr(null); }
        }}
      >
        <h1 className="m-0 text-lg font-semibold text-bone">Unlock Krevu</h1>
        <p className="m-0 mt-1 text-[13px] text-mute">Enter your local passcode to continue.</p>
        <label htmlFor="unlock-passcode" className="sr-only">Local passcode</label>
        <input
          id="unlock-passcode"
          type="password"
          autoFocus
          value={pass}
          onChange={(e) => setPass(e.target.value)}
          className="mt-4 h-10 w-full rounded-[8px] border border-line bg-ink px-3 text-sm text-bone"
        />
        {err && <p role="alert" className="m-0 mt-2 text-[12px] text-fail">{err}</p>}
        <div className="mt-4 flex justify-end">
          <Button type="submit" variant="primary" disabled={busy || !pass}>{busy ? 'Checking…' : 'Unlock'}</Button>
        </div>
      </form>
    </main>
  );
}

export function App() {
  const { auth } = useApi();
  const locked = useSyncExternalStore(
    auth.subscribe,
    () => {
      const st = auth.passcodeStatus?.();
      return !!st?.enabled && !st.authenticated;
    },
    () => false,
  );
  if (locked) return <PasscodeLockScreen />;
  return (
    <BrowserRouter>
      <Routes>
        <Route path="/login" element={<LoginRoute />} />
        <Route path="/setup" element={<RequireAuth><SetupRoute /></RequireAuth>} />
        <Route element={<RequireAuth><RequireSetup><AppShell /></RequireSetup></RequireAuth>}>
          <Route element={<WorkspaceRoute />}>
            <Route index element={null} />
            <Route path="chats" element={null} />
          </Route>
          <Route path="ide" element={<Lazy label="Loading the IDE"><IdePage /></Lazy>} />
          <Route path="runs" element={<Lazy label="Loading runs and costs"><CostsPage /></Lazy>} />
          <Route path="costs" element={<Lazy label="Loading runs and costs"><CostsPage /></Lazy>} />
          <Route path="runs/:id" element={<RunDetailStub />} />
          <Route path="crews" element={<Lazy label="Loading crew builder"><CrewsPage /></Lazy>} />
          <Route path="vault" element={<Lazy label="Loading vault"><VaultPage /></Lazy>} />
          <Route path="sandbox" element={<Lazy label="Loading sandbox"><SandboxPage /></Lazy>} />
          <Route path="settings" element={<Lazy label="Loading settings"><SettingsPage /></Lazy>} />
          <Route path="*" element={<NotFound />} />
        </Route>
      </Routes>
    </BrowserRouter>
  );
}
