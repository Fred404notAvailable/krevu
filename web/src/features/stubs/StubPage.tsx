import { useState } from 'react';
import { Link, useLocation, useParams } from 'react-router';
import { ParticleRim, StatusDot } from '../../particles/ParticleSurface';
import { useApi, useSettings } from '../../api';
import { Button } from '../../components/Button';
import { toast } from '../../components/toast';
import { TopBarContent } from '../shell/TopBar';
import { navFor } from '../shell/nav';

/** Screens that arrive in later milestones: a title, one sentence of purpose, a quiet empty state. */
export function StubPage({ empty, action }: { empty: string; action?: { to: string; label: string } }) {
  const { pathname } = useLocation();
  const nav = navFor(pathname);
  return (
    <section aria-labelledby="page-title" className="h-full overflow-y-auto p-4 min-[900px]:p-6">
      <TopBarContent><span className="truncate font-mono text-[13px] text-mute">{nav?.label}</span></TopBarContent>
      <h1 id="page-title" className="m-0 text-xl">{nav?.label}</h1>
      <p className="mt-2 max-w-xl text-mute">{nav?.purpose}</p>
      <ParticleRim radius={14} className="mt-6 max-w-xl bg-ink p-6">
        <p className="m-0 text-sm text-mute">{empty}</p>
        {action && (
          <Link to={action.to} className="mt-3 inline-block rounded text-sm text-bone underline underline-offset-4">{action.label}</Link>
        )}
        <p className="m-0 mt-4 font-mono text-[11px] uppercase text-mute">Arrives in a later milestone</p>
      </ParticleRim>
    </section>
  );
}

export function RunsStub() {
  return <StubPage empty="No run history yet. Runs you start in the Workspace will be listed here with their status, cost and duration." action={{ to: '/', label: 'Go to the Workspace' }} />;
}

export function RunDetailStub() {
  const { id } = useParams();
  return <StubPage empty={`Step-by-step replay of run ${id ?? ''} arrives in a later milestone. Open its chat from Chats to see its history now.`} action={{ to: '/chats', label: 'Open Chats' }} />;
}

export function CrewsStub() {
  return <StubPage empty="No custom crews yet. The default crew (Prompt optimizer, Architect, Developer, QA, Security, Review, DevOps) runs every chat." />;
}

export function VaultStub() {
  return <StubPage empty="No skills saved yet. Skills you save from a run will appear here." />;
}

export function SandboxStub() {
  const s = useSettings();
  const api = useApi();
  const [checking, setChecking] = useState(false);
  const retry = async () => {
    setChecking(true);
    const r = await api.settings.checkDocker();
    setChecking(false);
    toast(r.running ? { tone: 'pass', text: 'Docker is running.' } : { tone: 'caution', text: "Docker isn't running.", detail: 'Start Docker Desktop, then retry.' });
  };
  return (
    <>
      {s.dev.dockerDown && (
        <div role="alert" className="mx-4 mt-4 flex flex-wrap items-center gap-3 rounded-[10px] bg-graphite px-3.5 py-3 text-sm text-bone min-[900px]:mx-6">
          <StatusDot tone="caution" />
          <span className="flex-1">Docker isn't running. Runs are blocked; the editor still works.</span>
          <Button size="sm" disabled={checking} onClick={() => void retry()}>{checking ? 'Checking…' : 'Retry'}</Button>
          <a className="text-bone underline underline-offset-4" href="https://docs.docker.com/desktop/" target="_blank" rel="noreferrer">Fix guide</a>
        </div>
      )}
      <StubPage empty="No containers running. Each run starts its own container here." />
    </>
  );
}

export function NotFound() {
  return (
    <section aria-labelledby="page-title" className="h-full overflow-y-auto p-4 min-[900px]:p-6">
      <h1 id="page-title" className="m-0 text-xl">Page not found</h1>
      <p className="mt-2 max-w-xl text-mute">There's no screen at this address.</p>
      <Link to="/" className="mt-3 inline-block rounded text-sm text-bone underline underline-offset-4">Go to the Workspace</Link>
    </section>
  );
}
