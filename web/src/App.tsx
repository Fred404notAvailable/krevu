import { lazy, Suspense, useState, type ReactNode } from 'react';
import { BrowserRouter, Navigate, Outlet, Route, Routes, useLocation } from 'react-router';
import { useSession, useSettings } from './api';
import { Login } from './pages/Login';
import { AppShell } from './features/shell/AppShell';
import { Loading } from './components/Loading';
import { CrewsStub, NotFound, RunDetailStub, SandboxStub, VaultStub } from './features/stubs/StubPage';

const SetupPage = lazy(() => import('./features/setup/SetupPage').then((m) => ({ default: m.SetupPage })));
const WorkspacePage = lazy(() => import('./features/workspace/WorkspacePage').then((m) => ({ default: m.WorkspacePage })));
const IdePage = lazy(() => import('./features/ide/IdePage').then((m) => ({ default: m.IdePage })));
const CostsPage = lazy(() => import('./features/costs/CostsPage').then((m) => ({ default: m.CostsPage })));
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

export function App() {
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
          <Route path="crews" element={<CrewsStub />} />
          <Route path="vault" element={<VaultStub />} />
          <Route path="sandbox" element={<SandboxStub />} />
          <Route path="settings" element={<Lazy label="Loading settings"><SettingsPage /></Lazy>} />
          <Route path="*" element={<NotFound />} />
        </Route>
      </Routes>
    </BrowserRouter>
  );
}
